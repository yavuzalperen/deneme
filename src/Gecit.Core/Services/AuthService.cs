using System.Security.Cryptography;
using Gecit.Core.Data;
using Gecit.Core.Domain;
using Gecit.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Gecit.Core.Services;

public enum AuthFailure { None, UnknownUser, BadCredentials, Locked, Disabled, NotActivated, KeyNotRegistered }

public record AuthResult(bool Success, UserAccount? User, AuthFailure Failure = AuthFailure.None, bool UsedTemporaryPassword = false)
{
    public bool MustChangePassword => User?.MustChangePassword ?? false;
}

public record ChangePasswordResult(bool Success, List<string> Errors);

/// <summary>
/// Single authority for every channel (SFTP password, SFTP keyboard-interactive, SFTP public key, web).
/// Failed-attempt counters are shared across channels. Successful authentication is the only
/// event that reaches <see cref="CutoverService.OnAuthenticatedAsync"/>.
/// </summary>
public class AuthService(
    IDbContextFactory<GecitDbContext> dbf, PasswordPolicyService policies, AuditService audit,
    INotificationSender notifier, CutoverService cutover, TimeProvider clock)
{
    private static readonly string DummyHash = PasswordHasher.Hash(Guid.NewGuid().ToString());

    public async Task<AuthResult> AuthenticatePasswordAsync(string username, string password, string channel, string? ip, Guid? sessionId = null, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username == username, ct);
        if (user == null || user.Kind == UserKind.Service)
        {
            PasswordHasher.Verify(password, DummyHash); // keep timing similar
            await audit.WriteAsync(new AuditEntry(AuditTypes.LoginFailure, Username: username, Channel: channel, SourceIp: ip, SessionId: sessionId,
                Detail: new { reason = user == null ? "unknown-user" : "service-account-password-not-allowed" }), ct);
            return new AuthResult(false, null, AuthFailure.UnknownUser);
        }
        if (user.Status == UserStatus.Disabled) return await FailAsync(db, user, AuthFailure.Disabled, channel, ip, sessionId, false, ct);
        if (user.LockoutUntil is { } until && until > now) return await FailAsync(db, user, AuthFailure.Locked, channel, ip, sessionId, false, ct);

        var policy = await policies.GetActiveAsync(ct);
        bool ok = false, usedTemp = false;
        if (user.Status is UserStatus.Active or UserStatus.Locked && PasswordHasher.Verify(password, user.PasswordHash))
        {
            ok = true;
            if (PasswordPolicyService.IsExpired(policy, user, now)) user.MustChangePassword = true;
        }
        else
        {
            var temps = await db.TemporaryCredentials
                .Where(t => t.UserId == user.Id && t.UsedAt == null && t.RevokedAt == null && t.ExpiresAt > now).ToListAsync(ct);
            if (temps.Any(t => PasswordHasher.Verify(password, t.Hash)))
            {
                ok = true; usedTemp = true; user.MustChangePassword = true;
            }
        }
        if (!ok) return await FailAsync(db, user, AuthFailure.BadCredentials, channel, ip, sessionId, true, ct);

        await SucceedAsync(db, user, channel, ip, sessionId, usedTemp ? "temporary-password" : "password", ct);
        return new AuthResult(true, user, UsedTemporaryPassword: usedTemp);
    }

    public async Task<AuthResult> AuthenticatePublicKeyAsync(string username, string keyBase64, bool signatureVerified, string channel, string? ip, Guid? sessionId = null, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username == username, ct);
        if (user == null) return new AuthResult(false, null, AuthFailure.UnknownUser);
        var fp = SshKeyUtil.Fingerprint(Convert.FromBase64String(keyBase64));
        var key = await db.SshKeys.FirstOrDefaultAsync(k => k.UserId == user.Id && k.Fingerprint == fp && k.IsActive, ct);
        if (key == null) return new AuthResult(false, user, AuthFailure.KeyNotRegistered);
        if (!signatureVerified) return new AuthResult(true, user); // public key query: key is acceptable
        var now = clock.GetUtcNow().UtcDateTime;
        if (user.Status == UserStatus.Disabled) return await FailAsync(db, user, AuthFailure.Disabled, channel, ip, sessionId, false, ct);
        if (user.Status == UserStatus.PendingActivation) return await FailAsync(db, user, AuthFailure.NotActivated, channel, ip, sessionId, false, ct);
        if (user.LockoutUntil is { } until && until > now) return await FailAsync(db, user, AuthFailure.Locked, channel, ip, sessionId, false, ct);
        key.LastUsedAt = now;
        await SucceedAsync(db, user, channel, ip, sessionId, "publickey:" + fp, ct);
        return new AuthResult(true, user);
    }

    private async Task<AuthResult> FailAsync(GecitDbContext db, UserAccount user, AuthFailure f, string channel, string? ip, Guid? sessionId, bool countAttempt, CancellationToken ct)
    {
        var policy = await policies.GetActiveAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        bool lockedNow = false;
        if (countAttempt)
        {
            user.FailedAttempts++;
            if (policy.MaxFailedAttempts > 0 && user.FailedAttempts >= policy.MaxFailedAttempts)
            {
                user.LockoutUntil = now.AddMinutes(policy.LockoutMinutes);
                user.FailedAttempts = 0;
                lockedNow = true;
            }
            await db.SaveChangesAsync(ct);
        }
        await audit.WriteAsync(new AuditEntry(AuditTypes.LoginFailure, user.OrganizationId, user.Id, user.Username, channel, ip, sessionId,
            new { reason = f.ToString() }), ct);
        if (lockedNow)
            await audit.WriteAsync(new AuditEntry(AuditTypes.AccountLocked, user.OrganizationId, user.Id, user.Username, channel, ip, sessionId,
                new { until = user.LockoutUntil }), ct);
        return new AuthResult(false, user, f);
    }

    private async Task SucceedAsync(GecitDbContext db, UserAccount user, string channel, string? ip, Guid? sessionId, string method, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        user.FailedAttempts = 0;
        user.LockoutUntil = null;
        user.LastLoginAt = now;
        if (user.FirstLoginAt == null) { user.FirstLoginAt = now; user.FirstLoginChannel = channel; }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AuditTypes.LoginSuccess, user.OrganizationId, user.Id, user.Username, channel, ip, sessionId,
            new { method, mustChangePassword = user.MustChangePassword }), ct);
        // Requirement R-CUT-01: cutover starts at the first successful authentication, not at the first file operation.
        await cutover.OnAuthenticatedAsync(user, channel, ip, ct);
    }

    /// <summary>
    /// Sets a new password. <paramref name="currentSecret"/> may be the current password or a valid temporary password.
    /// If <paramref name="alreadyAuthenticated"/> is true (an authenticated web session flagged MustChangePassword), the
    /// current secret is not re-checked.
    /// </summary>
    public async Task<ChangePasswordResult> ChangePasswordAsync(Guid userId, string? currentSecret, string newPassword, string channel, bool alreadyAuthenticated, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var user = await db.Users.FirstAsync(u => u.Id == userId, ct);
        var temps = await db.TemporaryCredentials
            .Where(t => t.UserId == user.Id && t.UsedAt == null && t.RevokedAt == null && t.ExpiresAt > now).ToListAsync(ct);
        if (!alreadyAuthenticated)
        {
            var ok = currentSecret != null && (PasswordHasher.Verify(currentSecret, user.PasswordHash) || temps.Any(t => PasswordHasher.Verify(currentSecret, t.Hash)));
            if (!ok) return new ChangePasswordResult(false, ["Mevcut veya geçici parola hatalı."]);
        }
        var policy = await policies.GetActiveAsync(ct);
        var errors = PasswordPolicyService.ValidateComposition(policy, user.Username, newPassword);
        var history = await db.PasswordHistory.Where(h => h.UserId == user.Id).ToListAsync(ct);
        if (PasswordPolicyService.IsInHistory(policy, newPassword, user.PasswordHash, history))
            errors.Add($"Parola son {policy.HistoryCount} parolanızdan biri olamaz.");
        if (temps.Any(t => PasswordHasher.Verify(newPassword, t.Hash)))
            errors.Add("Yeni parola geçici parola ile aynı olamaz.");
        if (errors.Count > 0) return new ChangePasswordResult(false, errors);

        if (user.PasswordHash != null) db.PasswordHistory.Add(new PasswordHistory { UserId = user.Id, Hash = user.PasswordHash, CreatedAt = now });
        user.PasswordHash = PasswordHasher.Hash(newPassword);
        user.PasswordChangedAt = now;
        user.MustChangePassword = false;
        if (user.Status == UserStatus.PendingActivation) { user.Status = UserStatus.Active; user.ActivatedAt = now; }
        foreach (var t in temps) t.UsedAt = now; // single use: a temporary password can set a password exactly once
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AuditTypes.PasswordChanged, user.OrganizationId, user.Id, user.Username, channel), ct);
        return new ChangePasswordResult(true, []);
    }

    /// <summary>
    /// SFTP activation (keyboard-interactive / exec passwd): verifies the temporary or current password (failures count toward
    /// lockout), applies the policy and sets the new password. Does NOT record a login; the caller authenticates with the new
    /// password afterwards so that a successful login (and the cutover trigger) happens only once activation succeeded.
    /// </summary>
    public async Task<ChangePasswordResult> ActivateAsync(string username, string currentSecret, string newPassword, string confirm, string channel, string? ip, Guid? sessionId, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username == username, ct);
        if (user == null || user.Kind == UserKind.Service || user.Status == UserStatus.Disabled)
            return new ChangePasswordResult(false, ["Kimlik doğrulanamadı."]);
        if (user.LockoutUntil is { } until && until > now)
        {
            await FailAsync(db, user, AuthFailure.Locked, channel, ip, sessionId, false, ct);
            return new ChangePasswordResult(false, ["Hesap geçici olarak kilitli."]);
        }
        var temps = await db.TemporaryCredentials.Where(t => t.UserId == user.Id && t.UsedAt == null && t.RevokedAt == null && t.ExpiresAt > now).ToListAsync(ct);
        var currentOk = (user.Status == UserStatus.Active && PasswordHasher.Verify(currentSecret, user.PasswordHash)) || temps.Any(t => PasswordHasher.Verify(currentSecret, t.Hash));
        if (!currentOk)
        {
            await FailAsync(db, user, AuthFailure.BadCredentials, channel, ip, sessionId, true, ct);
            return new ChangePasswordResult(false, ["Geçici veya mevcut parola hatalı."]);
        }
        if (newPassword != confirm) return new ChangePasswordResult(false, ["Yeni parolalar eşleşmiyor."]);
        return await ChangePasswordAsync(user.Id, currentSecret, newPassword, channel, alreadyAuthenticated: true, ct);
    }

    public async Task<(DateTime ExpiresAt, string Channel)> IssueTemporaryPasswordAsync(Guid userId, string channel, string issuedBy, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var user = await db.Users.FirstAsync(u => u.Id == userId, ct);
        if (user.Kind == UserKind.Service) throw new InvalidOperationException("Servis hesapları parola kullanmaz; SSH anahtarı ile aktive edilir.");
        var recipient = channel == "sms" ? user.Phone : user.Email;
        if (string.IsNullOrWhiteSpace(recipient)) throw new InvalidOperationException($"Kullanıcının {channel} adresi yok.");
        var policy = await policies.GetActiveAsync(ct);
        foreach (var old in await db.TemporaryCredentials.Where(t => t.UserId == userId && t.UsedAt == null && t.RevokedAt == null).ToListAsync(ct))
            old.RevokedAt = now;
        var temp = PasswordHasher.GenerateTemporaryPassword();
        var cred = new TemporaryCredential
        {
            UserId = userId, Hash = PasswordHasher.Hash(temp), ExpiresAt = now.AddMinutes(policy.TempPasswordValidityMinutes),
            Channel = channel, IssuedBy = issuedBy
        };
        db.TemporaryCredentials.Add(cred);
        user.MustChangePassword = true;
        await db.SaveChangesAsync(ct);
        await notifier.SendAsync(new Notification(channel, recipient!, "Geçit MFT geçici parola",
            $"Kullanıcı adı: {user.Username}\nGeçici parola: {temp}\nGeçerlilik: {cred.ExpiresAt:yyyy-MM-dd HH:mm} UTC\n" +
            "İlk girişte yeni parola belirlemeniz gerekir. SFTP: sftp -P 2222 " + user.Username + "@<sunucu> (geçici parola ve yeni parola sorulur) " +
            "veya ssh -p 2222 " + user.Username + "@<sunucu> passwd"), ct);
        await audit.WriteAsync(new AuditEntry(AuditTypes.TempPasswordIssued, user.OrganizationId, user.Id, user.Username, channel,
            Detail: new { expiresAt = cred.ExpiresAt, issuedBy }), ct);
        return (cred.ExpiresAt, channel);
    }

    /// <summary>True if the user currently has an unexpired, unused temporary password (drives the keyboard-interactive dialog).</summary>
    public async Task<bool> HasPendingTemporaryPasswordAsync(string username, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Username == username, ct);
        if (user == null) return false;
        return user.MustChangePassword || await db.TemporaryCredentials.AnyAsync(t => t.UserId == user.Id && t.UsedAt == null && t.RevokedAt == null && t.ExpiresAt > now, ct);
    }

    public static string NewOpaqueToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}
