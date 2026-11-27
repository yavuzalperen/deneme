using System.Text.Json;
using Gecit.Core.Data;
using Gecit.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Gecit.Core.Services;

/// <summary>Wakes the cutover worker immediately after a record is created.</summary>
public class CutoverSignal
{
    private readonly SemaphoreSlim _sem = new(0);
    public void Notify() { if (_sem.CurrentCount == 0) _sem.Release(); }
    public Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _sem.WaitAsync(timeout, ct);
}

public enum GateDecision { Allowed, PasswordChangeRequired, CutoverPending, Disabled }

public record CutoverScope(string Type, string Key);

public class CutoverService(
    IDbContextFactory<GecitDbContext> dbf, AuditService audit, CutoverSignal signal,
    IOptions<GecitOptions> opt, TimeProvider clock, ILogger<CutoverService> log)
{
    private static readonly TimeSpan[] Backoff =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8),
         TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    /// <summary>Returns the cutover scope for a user, or null if this user's access does not depend on a cutover.</summary>
    public static async Task<CutoverScope?> ResolveScopeAsync(GecitDbContext db, UserAccount user, Organization org, CancellationToken ct)
    {
        switch (org.CutoverMode)
        {
            case CutoverMode.PerUser:
                return await db.LegacyIdentities.AnyAsync(l => l.UserId == user.Id, ct) ? new CutoverScope("user", user.Id.ToString()) : null;
            case CutoverMode.PerOrganization:
                return await db.LegacyIdentities.AnyAsync(l => l.OrganizationId == org.Id, ct) ? new CutoverScope("org", org.Id.ToString()) : null;
            default:
                return null;
        }
    }

    public async Task OnAuthenticatedAsync(UserAccount user, string channel, string? ip, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == user.OrganizationId, ct);
        var scope = await ResolveScopeAsync(db, user, org, ct);
        if (scope == null) return;
        if (await db.Cutovers.AnyAsync(c => c.ScopeType == scope.Type && c.ScopeKey == scope.Key, ct)) return;

        var subjects = scope.Type == "user"
            ? await db.LegacyIdentities.Where(l => l.UserId == user.Id).OrderBy(l => l.LegacyUsername).ToListAsync(ct)
            : await db.LegacyIdentities.Where(l => l.OrganizationId == org.Id).OrderBy(l => l.LegacyUsername).ToListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var rec = new CutoverRecord
        {
            ScopeType = scope.Type, ScopeKey = scope.Key, OrganizationId = org.Id, TriggerUserId = user.Id,
            TriggerUsername = user.Username, Channel = channel, SourceIp = ip, TriggeredAt = now,
            State = CutoverState.Triggered, NextAttemptAt = now,
            SubjectsJson = JsonSerializer.Serialize(subjects.Select(s => new ClosureSubject(s.LegacyUsername, s.Kind == UserKind.Service ? "service" : "human")).ToList(), LegacyCloserClient.Json)
        };
        db.Cutovers.Add(rec);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (GecitDbContext.IsUniqueViolation(ex))
        {
            // Concurrent first logins: another session created the record first. Exactly one record per scope exists.
            log.LogInformation("Cutover record for {Scope}:{Key} already created concurrently", scope.Type, scope.Key);
            return;
        }
        await audit.WriteAsync(new AuditEntry(AuditTypes.CutoverTriggered, org.Id, user.Id, user.Username, channel, ip,
            Detail: new { cutoverId = rec.Id, closureId = rec.ClosureId, scope = scope.Type, subjects = subjects.Select(s => s.LegacyUsername) }), ct);
        signal.Notify();
    }

    /// <summary>File access gate (spec §8.5). Waits up to GateWaitSeconds for a pending cutover.</summary>
    public async Task<GateDecision> CheckFileAccessAsync(Guid userId, CancellationToken ct = default)
    {
        var deadline = clock.GetUtcNow().UtcDateTime.AddSeconds(opt.Value.GateWaitSeconds);
        while (true)
        {
            await using (var db = await dbf.CreateDbContextAsync(ct))
            {
                var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct);
                if (user.Status == UserStatus.Disabled) return GateDecision.Disabled;
                if (user.MustChangePassword) return GateDecision.PasswordChangeRequired;
                var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == user.OrganizationId, ct);
                var scope = await ResolveScopeAsync(db, user, org, ct);
                if (scope == null) return GateDecision.Allowed;
                var state = await db.Cutovers.AsNoTracking().Where(c => c.ScopeType == scope.Type && c.ScopeKey == scope.Key)
                    .Select(c => (CutoverState?)c.State).FirstOrDefaultAsync(ct);
                if (state == CutoverState.Completed) return GateDecision.Allowed;
            }
            if (clock.GetUtcNow().UtcDateTime >= deadline) return GateDecision.CutoverPending;
            await Task.Delay(250, ct);
        }
    }

    // ---------------- worker side ----------------

    public async Task<int> ProcessDueAsync(LegacyCloserClient closer, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        List<Guid> due;
        await using (var db = await dbf.CreateDbContextAsync(ct))
        {
            due = await db.Cutovers.AsNoTracking()
                .Where(c => (c.State == CutoverState.Triggered || c.State == CutoverState.ClosureRequested) && c.NextAttemptAt <= now
                            && (c.LeaseUntil == null || c.LeaseUntil < now))
                .OrderBy(c => c.NextAttemptAt).Select(c => c.Id).Take(20).ToListAsync(ct);
        }
        int processed = 0;
        foreach (var id in due)
        {
            if (!await TryLeaseAsync(id, ct)) continue;
            try { await ProcessOneAsync(id, closer, ct); processed++; }
            finally { await ReleaseAsync(id, ct); }
        }
        return processed;
    }

    private async Task<bool> TryLeaseAsync(Guid id, CancellationToken ct)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var me = opt.Value.NodeId;
        var n = await db.Cutovers.Where(c => c.Id == id && (c.LeaseUntil == null || c.LeaseUntil < now))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.LeaseOwner, me).SetProperty(c => c.LeaseUntil, now.AddSeconds(30)), ct);
        return n == 1;
    }

    private async Task ReleaseAsync(Guid id, CancellationToken ct)
    {
        await using var db = await dbf.CreateDbContextAsync(CancellationToken.None);
        var me = opt.Value.NodeId;
        await db.Cutovers.Where(c => c.Id == id && c.LeaseOwner == me)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.LeaseOwner, (string?)null).SetProperty(c => c.LeaseUntil, (DateTime?)null), CancellationToken.None);
    }

    private async Task ProcessOneAsync(Guid id, LegacyCloserClient closer, CancellationToken ct)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var rec = await db.Cutovers.FirstAsync(c => c.Id == id, ct);
        var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == rec.OrganizationId, ct);
        var subjects = JsonSerializer.Deserialize<List<ClosureSubject>>(rec.SubjectsJson ?? "[]", LegacyCloserClient.Json)!;
        var now = clock.GetUtcNow().UtcDateTime;
        rec.Attempts++;
        rec.LastAttemptAt = now;
        try
        {
            ClosureResponse? resp = null;
            if (rec.State == CutoverState.ClosureRequested || rec.Attempts > 1)
                resp = await closer.GetAsync(rec.ClosureId, ct); // a previous POST may have been applied even though its response was lost
            resp ??= await closer.PostAsync(new ClosureRequest(rec.ClosureId, rec.Id,
                new ClosureScope(rec.ScopeType == "org" ? "organization" : "user", org.Code), subjects,
                new ClosureTrigger(rec.Channel, rec.TriggerUsername, rec.TriggeredAt), now), ct);

            if (resp.IsVerifiedComplete(subjects))
            {
                rec.State = CutoverState.Completed;
                rec.CompletedAt = clock.GetUtcNow().UtcDateTime;
                rec.VerificationJson = JsonSerializer.Serialize(resp, LegacyCloserClient.Json);
                rec.LastError = null;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(AuditTypes.CutoverCompleted, rec.OrganizationId, rec.TriggerUserId, rec.TriggerUsername, rec.Channel,
                    Detail: new { cutoverId = rec.Id, closureId = rec.ClosureId, attempts = rec.Attempts, verification = resp.Subjects }), ct);
                return;
            }
            if (resp.Status == "failed")
            {
                rec.State = CutoverState.Failed;
                rec.LastError = resp.Error ?? "closer reported failure";
            }
            else
            {
                rec.State = CutoverState.ClosureRequested;
                rec.NextAttemptAt = now.AddSeconds(1); // pending or completed-but-unverified: poll
                rec.LastError = resp.Status == "completed" ? "completed without full verification" : null;
            }
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            // Timeout / lost response / closer unavailable: stay pending, never grant access.
            rec.State = CutoverState.ClosureRequested;
            rec.LastError = ex.GetType().Name + ": " + ex.Message;
            rec.NextAttemptAt = now + Backoff[Math.Min(rec.Attempts - 1, Backoff.Length - 1)];
            await db.SaveChangesAsync(CancellationToken.None);
            await audit.WriteAsync(new AuditEntry(AuditTypes.CutoverAttemptFailed, rec.OrganizationId, rec.TriggerUserId, rec.TriggerUsername,
                Detail: new { cutoverId = rec.Id, attempt = rec.Attempts, error = rec.LastError, nextAttemptAt = rec.NextAttemptAt }), CancellationToken.None);
            if (rec.Attempts == opt.Value.LegacyCloser.StallAlertAttempts)
                await audit.WriteAsync(new AuditEntry(AuditTypes.CutoverStalled, rec.OrganizationId, rec.TriggerUserId, rec.TriggerUsername,
                    Detail: new { cutoverId = rec.Id, attempts = rec.Attempts }), CancellationToken.None);
        }
    }

    public async Task<bool> RetryFailedAsync(Guid id, CancellationToken ct)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var n = await db.Cutovers.Where(c => c.Id == id && c.State == CutoverState.Failed)
            // A failed closure is final on the closer side (idempotent by closureId), so an operator retry uses a new closureId.
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.State, CutoverState.Triggered).SetProperty(c => c.ClosureId, Guid.NewGuid())
                .SetProperty(c => c.Attempts, 0).SetProperty(c => c.NextAttemptAt, clock.GetUtcNow().UtcDateTime), ct);
        signal.Notify();
        return n == 1;
    }
}
