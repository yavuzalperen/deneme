using System.IO.Enumeration;
using System.Text.Json;
using Gecit.Core.Data;
using Gecit.Core.Domain;
using Gecit.Core.Services;
using Gecit.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Gecit.Core.Workflow;

public class WorkflowSignal
{
    private readonly SemaphoreSlim _sem = new(0);
    public void Notify() { if (_sem.CurrentCount == 0) _sem.Release(); }
    public Task WaitAsync(TimeSpan t, CancellationToken ct) => _sem.WaitAsync(t, ct);
}

public class WorkflowEngine(
    IDbContextFactory<GecitDbContext> dbf, VirtualFileSystem vfs, WorkflowActions actions, AuditService audit,
    WorkflowSignal signal, IOptions<GecitOptions> opt, ILogger<WorkflowEngine> log)
{
    public static bool Matches(WorkflowDefinition d, string virtualPath)
    {
        var folder = VirtualFileSystem.Normalize(Path.GetDirectoryName(virtualPath)?.Replace('\\', '/') ?? "/");
        return VirtualFileSystem.Normalize(d.TriggerFolder) == folder &&
               FileSystemName.MatchesSimpleExpression(d.FilePattern, Path.GetFileName(virtualPath), ignoreCase: true);
    }

    /// <summary>Creates at most one run per (definition, path, content hash). Returns the created run ids.</summary>
    public async Task<List<Guid>> OnUploadCompletedAsync(Guid orgId, string virtualPath, string sha256, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var defs = await db.Workflows.Include(w => w.Steps).Where(w => w.OrganizationId == orgId && w.Enabled).ToListAsync(ct);
        var created = new List<Guid>();
        foreach (var d in defs.Where(d => Matches(d, virtualPath)))
        {
            var snapshot = d.Steps.OrderBy(s => s.Order).Select(s => new StepSnapshot(s.Order, s.Action, s.ConfigJson)).ToList();
            var run = new WorkflowRun
            {
                DefinitionId = d.Id, DefinitionVersion = d.Version, OrganizationId = orgId, SourcePath = virtualPath, SourceSha256 = sha256,
                CurrentPath = virtualPath, IdempotencyKey = $"{d.Id:N}|{sha256}|{virtualPath}", State = RunState.Pending,
                StepsSnapshotJson = JsonSerializer.Serialize(snapshot)
            };
            run.StepRuns = snapshot.Select(s => new WorkflowStepRun { RunId = run.Id, Order = s.Order, Action = s.Action, State = StepState.Pending }).ToList();
            await using var db2 = await dbf.CreateDbContextAsync(ct);
            db2.WorkflowRuns.Add(run);
            try { await db2.SaveChangesAsync(ct); created.Add(run.Id); }
            catch (DbUpdateException ex) when (GecitDbContext.IsUniqueViolation(ex))
            {
                log.LogInformation("Workflow run for {Def} {Path} {Sha} already exists", d.Name, virtualPath, sha256);
            }
        }
        if (created.Count > 0) signal.Notify();
        return created;
    }

    public async Task<int> ProcessDueAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        List<Guid> due;
        await using (var db = await dbf.CreateDbContextAsync(ct))
            due = await db.WorkflowRuns.AsNoTracking()
                .Where(r => (r.State == RunState.Pending || r.State == RunState.Running) && (r.LeaseUntil == null || r.LeaseUntil < now))
                .OrderBy(r => r.CreatedAt).Select(r => r.Id).Take(10).ToListAsync(ct);
        int n = 0;
        foreach (var id in due)
        {
            if (!await TryLeaseAsync(id, ct)) continue;
            try { await ExecuteRunAsync(id, ct); n++; }
            catch (Exception ex) { log.LogError(ex, "Workflow run {Id} crashed", id); }
            finally { await ReleaseAsync(id); }
        }
        return n;
    }

    private async Task<bool> TryLeaseAsync(Guid id, CancellationToken ct)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var now = DateTime.UtcNow;
        var me = opt.Value.NodeId;
        return await db.WorkflowRuns.Where(r => r.Id == id && (r.LeaseUntil == null || r.LeaseUntil < now))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LeaseOwner, me).SetProperty(r => r.LeaseUntil, now.AddMinutes(5)), ct) == 1;
    }

    private async Task ReleaseAsync(Guid id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var me = opt.Value.NodeId;
        await db.WorkflowRuns.Where(r => r.Id == id && r.LeaseOwner == me)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LeaseOwner, (string?)null).SetProperty(r => r.LeaseUntil, (DateTime?)null));
    }

    public async Task ExecuteRunAsync(Guid runId, CancellationToken ct)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var run = await db.WorkflowRuns.Include(r => r.StepRuns).FirstAsync(r => r.Id == runId, ct);
        var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == run.OrganizationId, ct);
        var steps = JsonSerializer.Deserialize<List<StepSnapshot>>(run.StepsSnapshotJson)!;
        run.State = RunState.Running;
        run.Attempts++;
        run.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        foreach (var step in steps.OrderBy(s => s.Order))
        {
            var sr = run.StepRuns.First(x => x.Order == step.Order);
            if (sr.State is StepState.Succeeded or StepState.Skipped or StepState.AlreadyDelivered) continue;
            sr.State = StepState.Running;
            sr.StartedAt = DateTime.UtcNow;
            sr.EndedAt = null;
            sr.InputPath = run.CurrentPath;
            sr.Message = null;
            await db.SaveChangesAsync(ct);

            var existing = await db.Deliveries.AsNoTracking().FirstOrDefaultAsync(d => d.RunId == run.Id && d.StepOrder == step.Order, ct);
            StepOutcome outcome;
            try
            {
                using var cfg = JsonDocument.Parse(string.IsNullOrWhiteSpace(step.ConfigJson) ? "{}" : step.ConfigJson);
                outcome = await actions.ExecuteAsync(new StepContext
                {
                    Run = run, Step = step, Org = org, Vfs = vfs, Config = cfg.RootElement.Clone(), ExistingDelivery = existing
                }, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                outcome = new StepOutcome(StepState.Failed, ex.GetType().Name + ": " + ex.Message);
            }

            sr.State = outcome.State;
            sr.EndedAt = DateTime.UtcNow;
            sr.OutputPath = outcome.OutputVirtual;
            sr.Sha256 = outcome.Sha256;
            sr.Message = outcome.Message is { Length: > 2000 } m ? m[..2000] : outcome.Message;
            if (outcome.ChangesCurrent) run.CurrentPath = outcome.NewCurrentVirtual;
            if (outcome.NewDelivery != null) db.Deliveries.Add(outcome.NewDelivery); // same transaction as the step result
            run.UpdatedAt = DateTime.UtcNow;
            if (outcome.State is StepState.Failed or StepState.Blocked)
                run.State = outcome.State == StepState.Blocked ? RunState.Blocked : RunState.Failed;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(AuditTypes.WorkflowStep, org.Id, Channel: "workflow",
                Detail: new { runId = run.Id, step.Order, step.Action, state = outcome.State.ToString(), outcome.OutputVirtual, outcome.Message }), ct);
            if (run.State is RunState.Failed or RunState.Blocked) return;
        }
        run.State = RunState.Completed;
        run.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Operator retry: resumes from the first step that did not complete. Completed steps (and deliveries) are never repeated.</summary>
    public async Task<bool> RetryAsync(Guid runId, CancellationToken ct)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var run = await db.WorkflowRuns.Include(r => r.StepRuns).FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run == null) return false;
        foreach (var s in run.StepRuns.Where(s => s.State is StepState.Failed or StepState.Blocked or StepState.Running))
            s.State = StepState.Pending;
        run.State = RunState.Pending;
        run.LeaseUntil = null;
        await db.SaveChangesAsync(ct);
        signal.Notify();
        return true;
    }
}
