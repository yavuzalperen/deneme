using Gecit.Core.Data;
using Gecit.Core.Domain;
using Gecit.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Gecit.Core.Services;

public class PasswordPolicyService(IDbContextFactory<GecitDbContext> dbf)
{
    public const string SampleProfileName = "TEST-PROFILI (ORNEK - BANKA DEGERI DEGIL)";

    public static PasswordPolicy SampleProfile() => new()
    {
        Name = SampleProfileName, IsSample = true, IsActive = true,
        MinLength = 12, RequireUpper = true, RequireLower = true, RequireDigit = true, RequireSpecial = true,
        DisallowUsername = true, HistoryCount = 5, MaxAgeDays = 90, MaxFailedAttempts = 5, LockoutMinutes = 15,
        TempPasswordValidityMinutes = 1440, UpdatedBy = "seed"
    };

    public async Task<PasswordPolicy> GetActiveAsync(CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        return await db.PasswordPolicies.AsNoTracking().FirstOrDefaultAsync(p => p.IsActive, ct) ?? SampleProfile();
    }

    /// <summary>Validates composition rules only (no history).</summary>
    public static List<string> ValidateComposition(PasswordPolicy p, string username, string password)
    {
        var errors = new List<string>();
        if (password.Length < p.MinLength) errors.Add($"Parola en az {p.MinLength} karakter olmalı.");
        if (p.RequireUpper && !password.Any(char.IsUpper)) errors.Add("En az bir büyük harf gerekli.");
        if (p.RequireLower && !password.Any(char.IsLower)) errors.Add("En az bir küçük harf gerekli.");
        if (p.RequireDigit && !password.Any(char.IsDigit)) errors.Add("En az bir rakam gerekli.");
        if (p.RequireSpecial && password.All(char.IsLetterOrDigit)) errors.Add("En az bir özel karakter gerekli.");
        if (p.DisallowUsername && username.Length >= 3 && password.Contains(username, StringComparison.OrdinalIgnoreCase))
            errors.Add("Parola kullanıcı adını içeremez.");
        return errors;
    }

    public static bool IsInHistory(PasswordPolicy p, string password, string? currentHash, IEnumerable<PasswordHistory> history)
    {
        if (PasswordHasher.Verify(password, currentHash)) return true;
        if (p.HistoryCount <= 0) return false;
        return history.OrderByDescending(h => h.CreatedAt).Take(p.HistoryCount).Any(h => PasswordHasher.Verify(password, h.Hash));
    }

    public static bool IsExpired(PasswordPolicy p, UserAccount u, DateTime now) =>
        p.MaxAgeDays > 0 && u.PasswordChangedAt is { } changed && changed.AddDays(p.MaxAgeDays) < now;
}
