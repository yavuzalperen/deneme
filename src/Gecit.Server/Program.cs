using System.Text.Json.Serialization;
using Gecit.Core;
using Gecit.Core.Data;
using Gecit.Core.Domain;
using Gecit.Core.Migration;
using Gecit.Core.Security;
using Gecit.Core.Services;
using Gecit.Core.Storage;
using Gecit.Core.Workflow;
using Gecit.Server;
using Gecit.Server.Api;
using Gecit.Server.Outbound;
using Gecit.Server.Sftp;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o => o.IncludeScopes = false);

var gecit = builder.Configuration.GetSection("Gecit");
builder.Services.Configure<GecitOptions>(gecit);
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<GecitOptions>>().Value);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDbContextFactory<GecitDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("Gecit"), sql => sql.EnableRetryOnFailure(3)));

builder.Services.AddSingleton<AuditService>();
builder.Services.AddSingleton<PasswordPolicyService>();
builder.Services.AddSingleton<CutoverSignal>();
builder.Services.AddSingleton<CutoverService>();
builder.Services.AddSingleton<INotificationSender, DevOutboxNotificationSender>();
builder.Services.AddSingleton<AuthService>();
builder.Services.AddSingleton<VirtualFileSystem>();
builder.Services.AddSingleton<PermissionService>();
builder.Services.AddSingleton<TransferService>();
builder.Services.AddSingleton<WorkflowSignal>();
builder.Services.AddSingleton<WorkflowActions>();
builder.Services.AddSingleton<WorkflowEngine>();
builder.Services.AddSingleton<MigrationService>();
builder.Services.AddSingleton<OutboundSftpClient>();
builder.Services.AddHttpClient<LegacyCloserClient>(c => c.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddHttpClient<ISandboxScanner, HttpSandboxScanner>(c => c.Timeout = Timeout.InfiniteTimeSpan);

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(gecit["DataRoot"] ?? "data", "keys", "dataprotection")))
    .SetApplicationName("Gecit");

builder.Services.AddAuthentication()
    .AddCookie(AdminApi.Scheme, o =>
    {
        o.Cookie.Name = "gecit.admin"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Strict;
        o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
    })
    .AddCookie(PortalApi.Scheme, o =>
    {
        o.Cookie.Name = "gecit.portal"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Strict;
        o.ExpireTimeSpan = TimeSpan.FromMinutes(30);
        o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    });
builder.Services.AddAuthorization();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddSingleton<SftpHost>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SftpHost>());
builder.Services.AddHostedService<CutoverWorker>();
builder.Services.AddHostedService<WorkflowWorker>();

var app = builder.Build();
if (!app.Environment.IsDevelopment()) app.Services.GetRequiredService<GecitOptions>().Testing.CrashAfterDeliveryWrite = null; // test hook: Development only

await InitializeDatabaseAsync(app);

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
// CSRF: state-changing API calls must carry a custom header (cannot be sent cross-site without CORS preflight).
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/portal/api"))
        if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method) && ctx.Request.Headers["X-Gecit-Csrf"] != "1")
        { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsync("missing X-Gecit-Csrf header"); return; }
    await next();
});

app.MapGet("/health", () => Results.Ok(new { status = "ok", hostKey = SftpHost.HostKeyFingerprint }));
app.MapAdminApi();
app.MapPortalApi();
app.Run();

static async Task InitializeDatabaseAsync(WebApplication app)
{
    var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
    var dbf = app.Services.GetRequiredService<IDbContextFactory<GecitDbContext>>();
    for (int attempt = 1; ; attempt++)
    {
        try
        {
            await using var db = await dbf.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();
            break;
        }
        catch (Exception ex) when (attempt < 30)
        {
            log.LogWarning("Database not ready ({Attempt}): {Msg}", attempt, ex.Message);
            await Task.Delay(2000);
        }
    }
    await using var ctx = await dbf.CreateDbContextAsync();
    if (!await ctx.PasswordPolicies.AnyAsync())
        ctx.PasswordPolicies.Add(PasswordPolicyService.SampleProfile());
    var seed = app.Configuration.GetSection("Gecit:Seed");
    foreach (var admin in seed.GetSection("Admins").GetChildren())
    {
        var name = admin["Username"]!;
        if (await ctx.AdminUsers.AnyAsync(a => a.Username == name)) continue;
        var pw = admin["Password"];
        if (string.IsNullOrEmpty(pw)) continue;
        ctx.AdminUsers.Add(new AdminUser { Username = name, PasswordHash = PasswordHasher.Hash(pw), Roles = admin["Roles"] ?? "" });
    }
    await ctx.SaveChangesAsync();
    var opt = app.Services.GetRequiredService<GecitOptions>();
    Directory.CreateDirectory(opt.StorageRoot);
    Directory.CreateDirectory(opt.StagingRoot);
    // Leases held by a previous (dead) process of this node are released at once, so crashed runs/cutovers resume immediately.
    var prefix = Environment.MachineName + "-";
    await ctx.WorkflowRuns.Where(r => r.LeaseOwner != null && r.LeaseOwner.StartsWith(prefix) && r.LeaseOwner != opt.NodeId)
        .ExecuteUpdateAsync(s => s.SetProperty(r => r.LeaseUntil, (DateTime?)null).SetProperty(r => r.LeaseOwner, (string?)null));
    await ctx.Cutovers.Where(r => r.LeaseOwner != null && r.LeaseOwner.StartsWith(prefix) && r.LeaseOwner != opt.NodeId)
        .ExecuteUpdateAsync(s => s.SetProperty(r => r.LeaseUntil, (DateTime?)null).SetProperty(r => r.LeaseOwner, (string?)null));
    // Leftover staging files from a crash are never committed.
    foreach (var f in Directory.GetFiles(opt.StagingRoot, "*.gecit-part")) File.Delete(f);
    await ctx.Transfers.Where(t => t.Result == TransferResult.InProgress && t.Channel != "sftp-client")
        .ExecuteUpdateAsync(s => s.SetProperty(t => t.Result, TransferResult.Incomplete).SetProperty(t => t.Error, "Sunucu yeniden başladı; transfer tamamlanmadı"));
}

public partial class Program;
