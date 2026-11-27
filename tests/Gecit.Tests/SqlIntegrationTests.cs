using Gecit.Core;
using Gecit.Core.Data;
using Gecit.Core.Domain;
using Gecit.Core.Migration;
using Gecit.Core.Services;
using Gecit.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Gecit.Tests;

/// <summary>Runs against a real SQL Server (GECIT_TEST_SQL). Each fixture uses its own throw-away database.</summary>
public sealed class SqlFixture : IAsyncLifetime
{
    public IDbContextFactory<GecitDbContext> Db { get; private set; } = null!;
    public bool Available { get; private set; }
    private string? _cs;

    private sealed class Factory(DbContextOptions<GecitDbContext> o) : IDbContextFactory<GecitDbContext>
    {
        public GecitDbContext CreateDbContext() => new(o);
    }

    public async Task InitializeAsync()
    {
        var baseCs = Environment.GetEnvironmentVariable("GECIT_TEST_SQL");
        if (string.IsNullOrEmpty(baseCs)) return;
        var b = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(baseCs) { InitialCatalog = "GecitTest_" + Guid.NewGuid().ToString("N")[..12] };
        _cs = b.ConnectionString;
        Db = new Factory(new DbContextOptionsBuilder<GecitDbContext>().UseSqlServer(_cs).Options);
        await using var db = Db.CreateDbContext();
        await db.Database.EnsureCreatedAsync();
        Available = true;
    }

    public async Task DisposeAsync()
    {
        if (!Available) return;
        await using var db = Db.CreateDbContext();
        await db.Database.EnsureDeletedAsync();
    }
}

public class SqlIntegrationTests(SqlFixture fx) : IClassFixture<SqlFixture>
{
    private sealed class CapturingSender : INotificationSender
    {
        public List<Notification> Sent { get; } = new();
        public Task SendAsync(Notification n, CancellationToken ct = default) { lock (Sent) Sent.Add(n); return Task.CompletedTask; }
    }

    private (AuthService auth, CutoverService cut, CapturingSender sender, FakeTimeProvider clock) Services()
    {
        var opt = Options.Create(new GecitOptions { DataRoot = Directory.CreateTempSubdirectory().FullName, Syslog = { JsonFile = null } });
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var audit = new AuditService(fx.Db, opt, NullLogger<AuditService>.Instance);
        var cut = new CutoverService(fx.Db, audit, new CutoverSignal(), opt, clock, NullLogger<CutoverService>.Instance);
        var sender = new CapturingSender();
        var auth = new AuthService(fx.Db, new PasswordPolicyService(fx.Db), audit, sender, cut, clock);
        return (auth, cut, sender, clock);
    }

    private async Task<(Organization org, UserAccount user)> Seed(CutoverMode mode, string legacy)
    {
        await using var db = fx.Db.CreateDbContext();
        var code = "T" + Guid.NewGuid().ToString("N")[..8];
        var org = new Organization { Code = code, Name = code, RootFolder = code.ToLowerInvariant(), CutoverMode = mode };
        var user = new UserAccount { OrganizationId = org.Id, Username = code.ToLowerInvariant() + ".u", Kind = UserKind.Human, Email = "u@x.example", MustChangePassword = true };
        db.AddRange(org, user, new LegacyIdentity { OrganizationId = org.Id, UserId = user.Id, LegacyUsername = legacy + code.ToLowerInvariant() });
        await db.SaveChangesAsync();
        return (org, user);
    }

    private static string TempFrom(CapturingSender s) =>
        s.Sent.Last().Body.Split('\n').First(l => l.StartsWith("Geçici parola:"))["Geçici parola: ".Length..];

    [Fact] // R-CUT-06: concurrent first logins → exactly one record
    public async Task ConcurrentFirstLoginsCreateOneRecord()
    {
        if (!fx.Available) return;
        var (_, cut, _, _) = Services();
        var (org, user) = await Seed(CutoverMode.PerUser, "leg_");
        await Task.WhenAll(Enumerable.Range(0, 25).Select(_ => Task.Run(() => cut.OnAuthenticatedAsync(user, "sftp", "127.0.0.1"))));
        await using var db = fx.Db.CreateDbContext();
        Assert.Equal(1, await db.Cutovers.CountAsync(c => c.OrganizationId == org.Id));
    }

    [Fact] // R-CUT-04 + R-CUT-05: gate denies until Completed
    public async Task GateDeniesUntilCompleted()
    {
        if (!fx.Available) return;
        var (_, cut, _, _) = Services();
        var (_, user) = await Seed(CutoverMode.PerUser, "gate_");
        await using (var db = fx.Db.CreateDbContext())
            await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.MustChangePassword, false));
        await cut.OnAuthenticatedAsync(user, "sftp", null);
        var opt = new GecitOptions { GateWaitSeconds = 0 };
        var cut0 = new CutoverService(fx.Db, new AuditService(fx.Db, Options.Create(new GecitOptions { Syslog = { JsonFile = null } }), NullLogger<AuditService>.Instance),
            new CutoverSignal(), Options.Create(opt), TimeProvider.System, NullLogger<CutoverService>.Instance);
        Assert.Equal(GateDecision.CutoverPending, await cut0.CheckFileAccessAsync(user.Id));
        await using (var db = fx.Db.CreateDbContext())
            await db.Cutovers.Where(c => c.TriggerUserId == user.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.State, CutoverState.Completed));
        Assert.Equal(GateDecision.Allowed, await cut0.CheckFileAccessAsync(user.Id));
    }

    [Fact] // R-CUT-02: failed authentication never creates a cutover record
    public async Task FailedLoginDoesNotTrigger()
    {
        if (!fx.Available) return;
        var (auth, _, sender, _) = Services();
        var (org, user) = await Seed(CutoverMode.PerUser, "fail_");
        await auth.IssueTemporaryPasswordAsync(user.Id, "email", "test");
        var r = await auth.AuthenticatePasswordAsync(user.Username, "yanlis", "sftp", null);
        Assert.False(r.Success);
        await using var db = fx.Db.CreateDbContext();
        Assert.Equal(0, await db.Cutovers.CountAsync(c => c.OrganizationId == org.Id));
        Assert.True((await auth.AuthenticatePasswordAsync(user.Username, TempFrom(sender), "sftp", null)).Success);
        Assert.Equal(1, await db.Cutovers.CountAsync(c => c.OrganizationId == org.Id));
    }

    [Fact] // UT-PWD-TEMP: temporary password expires and is single-use
    public async Task TemporaryPasswordExpiresAndIsSingleUse()
    {
        if (!fx.Available) return;
        var (auth, _, sender, clock) = Services();
        var (_, user) = await Seed(CutoverMode.None, "temp_");
        await auth.IssueTemporaryPasswordAsync(user.Id, "email", "test");
        var temp = TempFrom(sender);
        clock.Advance(TimeSpan.FromMinutes(1441)); // sample profile: 1440 minutes
        Assert.False((await auth.AuthenticatePasswordAsync(user.Username, temp, "sftp", null)).Success);

        await auth.IssueTemporaryPasswordAsync(user.Id, "email", "test");
        var temp2 = TempFrom(sender);
        Assert.NotEqual(temp, temp2);
        var login = await auth.AuthenticatePasswordAsync(user.Username, temp2, "sftp", null);
        Assert.True(login.Success && login.MustChangePassword && login.UsedTemporaryPassword);
        Assert.True((await auth.ActivateAsync(user.Username, temp2, "Yeni-Parola-2026!t", "Yeni-Parola-2026!t", "sftp", null, null)).Success);
        Assert.False((await auth.AuthenticatePasswordAsync(user.Username, temp2, "sftp", null)).Success); // used
        Assert.True((await auth.AuthenticatePasswordAsync(user.Username, "Yeni-Parola-2026!t", "sftp", null)).Success);
        Assert.False((await auth.ChangePasswordAsync(user.Id, "Yeni-Parola-2026!t", "Yeni-Parola-2026!t", "web", false)).Success); // history
    }

    [Fact] // R-PWD-05: lockout after MaxFailedAttempts, also blocks the correct password
    public async Task Lockout()
    {
        if (!fx.Available) return;
        var (auth, _, sender, clock) = Services();
        var (_, user) = await Seed(CutoverMode.None, "lock_");
        await auth.IssueTemporaryPasswordAsync(user.Id, "email", "test");
        var temp = TempFrom(sender);
        for (int i = 0; i < 5; i++) await auth.AuthenticatePasswordAsync(user.Username, "yanlis" + i, i % 2 == 0 ? "sftp" : "web", null);
        var r = await auth.AuthenticatePasswordAsync(user.Username, temp, "sftp", null);
        Assert.Equal(AuthFailure.Locked, r.Failure);
        clock.Advance(TimeSpan.FromMinutes(16));
        Assert.True((await auth.AuthenticatePasswordAsync(user.Username, temp, "sftp", null)).Success);
    }

    [Fact] // UT-MIG-MOVE: corrupted target copy → source kept, error reported
    public async Task MigrationMoveKeepsSourceOnIntegrityFailure()
    {
        if (!fx.Available) return;
        var dir = Directory.CreateTempSubdirectory().FullName;
        var code = "M" + Guid.NewGuid().ToString("N")[..6];
        Directory.CreateDirectory(Path.Combine(dir, "files", "LEG", "home", "x"));
        var src = Path.Combine(dir, "files", "LEG", "home", "x", "a.csv");
        await File.WriteAllTextAsync(src, "orijinal");
        var map = new MigrationMapping
        {
            Organizations = { ["LEG"] = new MigrationMapping.OrgMap { Code = code, Name = code, RootFolder = code.ToLowerInvariant() } },
            Paths = { ["/home/x"] = "/in" }, FileMode = "move"
        };
        var svc = new MigrationService(fx.Db, new VirtualFileSystem(Options.Create(new GecitOptions { DataRoot = Directory.CreateTempSubdirectory().FullName })))
        {
            FileCopier = async (s, d) => await File.WriteAllTextAsync(d, "bozuk") // simulated corruption
        };
        var rep = await svc.ImportAsync(dir, map, includeFiles: true, default);
        Assert.Contains(rep.Items, i => i.ErrorCode == "IntegrityMismatch");
        Assert.True(File.Exists(src));
        Assert.Equal("orijinal", await File.ReadAllTextAsync(src));
    }
}
