using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Gecit.Core.Data;
using Gecit.Core.Domain;
using Gecit.Core.Security;
using Gecit.Core.Services;
using Gecit.Core.Storage;
using Gecit.Core.Workflow;
using Gecit.Server.Outbound;
using Gecit.Server.Sftp;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Gecit.Server.Api;

public static class AdminApi
{
    public const string Scheme = "admin";

    public record LoginReq(string Username, string Password);
    public record OrgReq(string Code, string Name, string RootFolder, CutoverMode CutoverMode);
    public record OrgUpdateReq(string? Name, CutoverMode? CutoverMode, bool? IsActive);
    public record UserReq(Guid OrganizationId, string Username, UserKind Kind, string? Email, string? Phone);
    public record TempPwReq(string Channel);
    public record KeyReq(string PublicKey);
    public record ApproveReq(string Fingerprint);
    public record LegacyReq(string LegacyUsername);
    public record PermReq(Guid OrganizationId, Guid? UserId, string Path, string[] Perms);
    public record StepReq(string Action, JsonElement? Config);
    public record WorkflowReq(string Name, Guid OrganizationId, string TriggerFolder, string FilePattern, bool Enabled, List<StepReq> Steps);
    public record EndpointReq(Guid OrganizationId, string Name, string Host, int Port, string Username, string? Password, string? PrivateKeyPath,
        string? HostKeySha256, string RemoteDirectory, bool VerifyByReadBack = true);
    public record PinReq(string HostKeySha256);
    public record PushReq(string LocalPath, string? RemoteName);
    public record PullReq(string RemoteName, string LocalFolder);

    private static string Actor(ClaimsPrincipal p) => p.Identity?.Name ?? "?";

    public static void MapAdminApi(this WebApplication app)
    {
        app.MapPost("/api/auth/login", async (LoginReq r, HttpContext ctx, IDbContextFactory<GecitDbContext> dbf, AuditService audit) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var a = await db.AdminUsers.AsNoTracking().FirstOrDefaultAsync(x => x.Username == r.Username);
            if (a == null || !PasswordHasher.Verify(r.Password, a.PasswordHash))
            {
                await audit.WriteAsync(new AuditEntry(AuditTypes.LoginFailure, Username: r.Username, Channel: "admin", SourceIp: ctx.Connection.RemoteIpAddress?.ToString()));
                return Results.Unauthorized();
            }
            var claims = new List<Claim> { new(ClaimTypes.Name, a.Username) };
            claims.AddRange(a.Roles.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(r => new Claim(ClaimTypes.Role, r.Trim())));
            await ctx.SignInAsync(Scheme, new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme)));
            await audit.WriteAsync(new AuditEntry(AuditTypes.LoginSuccess, Username: a.Username, Channel: "admin", SourceIp: ctx.Connection.RemoteIpAddress?.ToString()));
            return Results.Ok(new { a.Username, roles = a.Roles.Split(',') });
        });
        app.MapPost("/api/auth/logout", async (HttpContext ctx) => { await ctx.SignOutAsync(Scheme); return Results.Ok(); });

        var api = app.MapGroup("/api").RequireAuthorization(p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser());
        var admin = new[] { "Admin" };
        RouteHandlerBuilder Role(RouteHandlerBuilder b, params string[] roles) => b.RequireAuthorization(p => p.AddAuthenticationSchemes(Scheme).RequireRole(roles));

        api.MapGet("/me", (ClaimsPrincipal u) => new { name = u.Identity!.Name, roles = u.FindAll(ClaimTypes.Role).Select(c => c.Value) });
        api.MapGet("/system/host-key", () => new { fingerprint = SftpHost.HostKeyFingerprint, publicKey = SftpHost.HostPublicKey });
        api.MapGet("/system/stats", (SftpHost h) => new { activeSshSessions = h.ActiveSessions });

        // ---------- organizations ----------
        api.MapGet("/organizations", async (IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            return await db.Organizations.AsNoTracking().OrderBy(o => o.Code).ToListAsync();
        });
        Role(api.MapPost("/organizations", async (OrgReq r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService audit) =>
        {
            if (string.IsNullOrWhiteSpace(r.RootFolder) || r.RootFolder.Contains('/') || r.RootFolder.Contains("..")) return Results.BadRequest("rootFolder geçersiz");
            await using var db = await dbf.CreateDbContextAsync();
            var o = new Organization { Code = r.Code, Name = r.Name, RootFolder = r.RootFolder, CutoverMode = r.CutoverMode };
            db.Organizations.Add(o);
            try { await db.SaveChangesAsync(); } catch (DbUpdateException ex) when (GecitDbContext.IsUniqueViolation(ex)) { return Results.Conflict("Kod veya kök klasör kullanımda"); }
            await audit.WriteAsync(new AuditEntry(AuditTypes.AdminChange, o.Id, Username: Actor(u), Channel: "admin", Detail: new { op = "org.create", r }));
            return Results.Ok(o);
        }), "Admin");
        Role(api.MapPut("/organizations/{id:guid}", async (Guid id, OrgUpdateReq r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService audit) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var o = await db.Organizations.FirstOrDefaultAsync(x => x.Id == id);
            if (o == null) return Results.NotFound();
            if (r.CutoverMode is { } m && !u.IsInRole("SecurityAdmin")) return Results.Forbid();
            if (r.Name != null) o.Name = r.Name;
            if (r.CutoverMode is { } mode) o.CutoverMode = mode;
            if (r.IsActive is { } act) o.IsActive = act;
            await db.SaveChangesAsync();
            await audit.WriteAsync(new AuditEntry(AuditTypes.AdminChange, o.Id, Username: Actor(u), Channel: "admin", Detail: new { op = "org.update", r }));
            return Results.Ok(o);
        }), "Admin", "SecurityAdmin");

        // ---------- users ----------
        api.MapGet("/users", async (Guid? org, string? q, IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var qry = db.Users.AsNoTracking().AsQueryable();
            if (org != null) qry = qry.Where(x => x.OrganizationId == org);
            if (!string.IsNullOrEmpty(q)) qry = qry.Where(x => x.Username.Contains(q));
            var users = await qry.OrderBy(x => x.Username).Take(500).ToListAsync();
            var ids = users.Select(x => x.Id).ToList();
            var keys = await db.SshKeys.AsNoTracking().Where(k => ids.Contains(k.UserId)).ToListAsync();
            var legacy = await db.LegacyIdentities.AsNoTracking().Where(l => l.UserId != null && ids.Contains(l.UserId.Value)).ToListAsync();
            return users.Select(x => new
            {
                x.Id, x.OrganizationId, x.Username, x.Kind, x.Status, x.Email, x.Phone, x.MustChangePassword, x.FailedAttempts, x.LockoutUntil,
                x.FirstLoginAt, x.FirstLoginChannel, x.LastLoginAt, x.ActivatedAt, x.ActivationApprovedBy, x.CreatedBy,
                keys = keys.Where(k => k.UserId == x.Id).Select(k => new { k.Id, k.Algorithm, k.Fingerprint, k.Comment, k.IsActive, k.LastUsedAt }),
                legacyIdentities = legacy.Where(l => l.UserId == x.Id).Select(l => l.LegacyUsername)
            });
        });
        Role(api.MapPost("/users", async (UserReq r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService audit) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            if (!await db.Organizations.AnyAsync(o => o.Id == r.OrganizationId)) return Results.BadRequest("Kurum yok");
            var user = new UserAccount
            {
                OrganizationId = r.OrganizationId, Username = r.Username, Kind = r.Kind, Email = r.Email, Phone = r.Phone,
                Status = UserStatus.PendingActivation, MustChangePassword = r.Kind == UserKind.Human, CreatedBy = Actor(u)
            };
            db.Users.Add(user);
            try { await db.SaveChangesAsync(); } catch (DbUpdateException ex) when (GecitDbContext.IsUniqueViolation(ex)) { return Results.Conflict("Kullanıcı adı kullanımda"); }
            await audit.WriteAsync(new AuditEntry(AuditTypes.AdminChange, user.OrganizationId, user.Id, Actor(u), "admin", Detail: new { op = "user.create", r.Username, r.Kind }));
            return Results.Ok(new { user.Id, user.Username, user.Status });
        }), "Admin");
        Role(api.MapPost("/users/{id:guid}/temporary-password", async (Guid id, TempPwReq r, ClaimsPrincipal u, AuthService auth) =>
        {
            try
            {
                var (exp, ch) = await auth.IssueTemporaryPasswordAsync(id, r.Channel is "sms" ? "sms" : "email", Actor(u));
                return Results.Ok(new { sentVia = ch, expiresAt = exp }); // the password itself is never returned
            }
            catch (InvalidOperationException ex) { return Results.BadRequest(ex.Message); }
        }), "Admin");
        Role(api.MapPost("/users/{id:guid}/keys", async (Guid id, KeyReq r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService audit) =>
        {
            ParsedPublicKey k;
            try { k = SshKeyUtil.Parse(r.PublicKey); }
            catch (Exception ex) when (ex is FormatException or NotSupportedException) { return Results.BadRequest(ex.Message); }
            await using var db = await dbf.CreateDbContextAsync();
            var user = await db.Users.FirstOrDefaultAsync(x => x.Id == id);
            if (user == null) return Results.NotFound();
            db.SshKeys.Add(new SshPublicKey { UserId = id, Algorithm = k.Algorithm, KeyBase64 = Convert.ToBase64String(k.Blob), Fingerprint = k.Fingerprint, Comment = k.Comment });
            try { await db.SaveChangesAsync(); } catch (DbUpdateException ex) when (GecitDbContext.IsUniqueViolation(ex)) { return Results.Conflict("Anahtar zaten kayıtlı"); }
            await audit.WriteAsync(new AuditEntry(AuditTypes.AdminChange, user.OrganizationId, id, Actor(u), "admin", Detail: new { op = "key.add", k.Fingerprint }));
            return Results.Ok(new { k.Algorithm, k.Fingerprint });
        }), "Admin");
        // Four-eyes activation of SSH-key service accounts: approver must differ from creator and confirm the fingerprint.
        Role(api.MapPost("/users/{id:guid}/approve-activation", async (Guid id, ApproveReq r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService audit) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var user = await db.Users.FirstOrDefaultAsync(x => x.Id == id);
            if (user == null) return Results.NotFound();
            if (user.Kind != UserKind.Service) return Results.BadRequest("Yalnızca servis hesapları onayla aktive edilir; insan kullanıcılar geçici parola ile aktive olur.");
            if (user.CreatedBy == Actor(u)) return Results.BadRequest("Dört göz: hesabı oluşturan kişi onaylayamaz.");
            if (!await db.SshKeys.AnyAsync(k => k.UserId == id && k.IsActive && k.Fingerprint == r.Fingerprint))
                return Results.BadRequest("Parmak izi kayıtlı aktif anahtarla eşleşmiyor.");
            user.Status = UserStatus.Active; user.ActivatedAt = DateTime.UtcNow; user.ActivationApprovedBy = Actor(u);
            await db.SaveChangesAsync();
            await audit.WriteAsync(new AuditEntry(AuditTypes.ServiceAccountActivated, user.OrganizationId, id, user.Username, "admin", Detail: new { approver = Actor(u), r.Fingerprint }));
            return Results.Ok(new { user.Status });
        }), "Approver");
        Role(api.MapPost("/users/{id:guid}/unlock", async (Guid id, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService audit) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var n = await db.Users.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LockoutUntil, (DateTime?)null).SetProperty(x => x.FailedAttempts, 0));
            await audit.WriteAsync(new AuditEntry(AuditTypes.AdminChange, UserId: id, Username: Actor(u), Channel: "admin", Detail: new { op = "user.unlock" }));
            return n == 1 ? Results.Ok() : Results.NotFound();
        }), "Admin");
        Role(api.MapPost("/users/{id:guid}/legacy-identities", async (Guid id, LegacyReq r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService audit) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var user = await db.Users.FirstOrDefaultAsync(x => x.Id == id);
            if (user == null) return Results.NotFound();
            db.LegacyIdentities.Add(new LegacyIdentity { OrganizationId = user.OrganizationId, UserId = id, LegacyUsername = r.LegacyUsername, Kind = user.Kind });
            try { await db.SaveChangesAsync(); } catch (DbUpdateException ex) when (GecitDbContext.IsUniqueViolation(ex)) { return Results.Conflict("Eski kimlik başka kullanıcıya eşli"); }
            await audit.WriteAsync(new AuditEntry(AuditTypes.AdminChange, user.OrganizationId, id, Actor(u), "admin", Detail: new { op = "legacy.map", r.LegacyUsername }));
            return Results.Ok();
        }), "Admin");

        // ---------- permissions ----------
        api.MapGet("/permissions", async (Guid org, IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            return await db.FolderPermissions.AsNoTracking().Where(p => p.OrganizationId == org).OrderBy(p => p.Path).ToListAsync();
        });
        Role(api.MapPost("/permissions", async (PermReq r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService audit) =>
        {
            var perms = FolderPerms.None;
            foreach (var p in r.Perms) if (Enum.TryParse<FolderPerms>(p, true, out var f)) perms |= f; else return Results.BadRequest($"Bilinmeyen izin {p}");
            var path = VirtualFileSystem.Normalize(r.Path);
            await using var db = await dbf.CreateDbContextAsync();
            var e = await db.FolderPermissions.FirstOrDefaultAsync(x => x.OrganizationId == r.OrganizationId && x.UserId == r.UserId && x.Path == path)
                    ?? db.FolderPermissions.Add(new FolderPermission { OrganizationId = r.OrganizationId, UserId = r.UserId, Path = path }).Entity;
            e.Perms = perms;
            await db.SaveChangesAsync();
            await audit.WriteAsync(new AuditEntry(AuditTypes.AdminChange, r.OrganizationId, r.UserId, Actor(u), "admin", Detail: new { op = "perm.set", path, perms = perms.ToString() }));
            return Results.Ok(e);
        }), "Admin");
        Role(api.MapDelete("/permissions/{id:guid}", async (Guid id, IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            return await db.FolderPermissions.Where(p => p.Id == id).ExecuteDeleteAsync() == 1 ? Results.Ok() : Results.NotFound();
        }), "Admin");

        // ---------- transfers ----------
        api.MapGet("/transfers", async (Guid? org, string? user, string? file, TransferDirection? direction, TransferResult? result,
            DateTime? from, DateTime? to, int? take, IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var q = db.Transfers.AsNoTracking().AsQueryable();
            if (org != null) q = q.Where(t => t.OrganizationId == org);
            if (!string.IsNullOrEmpty(user)) q = q.Where(t => t.Username == user);
            if (!string.IsNullOrEmpty(file)) q = q.Where(t => t.FileName.Contains(file) || t.Path.Contains(file));
            if (direction != null) q = q.Where(t => t.Direction == direction);
            if (result != null) q = q.Where(t => t.Result == result);
            if (from != null) q = q.Where(t => t.StartedAt >= from);
            if (to != null) q = q.Where(t => t.StartedAt <= to);
            return await q.OrderByDescending(t => t.StartedAt).Take(Math.Clamp(take ?? 200, 1, 2000)).ToListAsync();
        });

        // ---------- workflows ----------
        api.MapGet("/workflows", async (Guid? org, IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var q = db.Workflows.AsNoTracking().Include(w => w.Steps).AsQueryable();
            if (org != null) q = q.Where(w => w.OrganizationId == org);
            var list = await q.OrderBy(w => w.Name).ToListAsync();
            foreach (var w in list) w.Steps = w.Steps.OrderBy(s => s.Order).ToList();
            return list;
        });
        api.MapGet("/workflow-actions", () => WorkflowActionNames.All);
        async Task<IResult> SaveWorkflow(Guid? id, WorkflowReq r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService audit)
        {
            foreach (var s in r.Steps) if (!WorkflowActionNames.All.Contains(s.Action)) return Results.BadRequest($"Bilinmeyen aksiyon {s.Action}");
            await using var db = await dbf.CreateDbContextAsync();
            WorkflowDefinition def;
            if (id == null) def = db.Workflows.Add(new WorkflowDefinition()).Entity;
            else
            {
                def = await db.Workflows.Include(w => w.Steps).FirstOrDefaultAsync(w => w.Id == id) ?? throw new KeyNotFoundException();
                db.WorkflowSteps.RemoveRange(def.Steps);
                def.Steps.Clear();
                def.Version++;
                await db.SaveChangesAsync();
            }
            def.Name = r.Name; def.OrganizationId = r.OrganizationId; def.TriggerFolder = VirtualFileSystem.Normalize(r.TriggerFolder);
            def.FilePattern = r.FilePattern; def.Enabled = r.Enabled; def.UpdatedAt = DateTime.UtcNow;
            int order = 1;
            foreach (var s in r.Steps)
                def.Steps.Add(new WorkflowStep { DefinitionId = def.Id, Order = order++, Action = s.Action, ConfigJson = s.Config?.GetRawText() ?? "{}" });
            await db.SaveChangesAsync();
            await audit.WriteAsync(new AuditEntry(AuditTypes.AdminChange, r.OrganizationId, Username: Actor(u), Channel: "admin",
                Detail: new { op = id == null ? "workflow.create" : "workflow.update", def.Id, def.Version, steps = r.Steps.Select(s => s.Action) }));
            return Results.Ok(new { def.Id, def.Version });
        }
        Role(api.MapPost("/workflows", (WorkflowReq r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService a) => SaveWorkflow(null, r, u, dbf, a)), "Admin");
        Role(api.MapPut("/workflows/{id:guid}", (Guid id, WorkflowReq r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService a) => SaveWorkflow(id, r, u, dbf, a)), "Admin");
        api.MapGet("/workflow-runs", async (Guid? definition, RunState? state, int? take, IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var q = db.WorkflowRuns.AsNoTracking().Include(r => r.StepRuns).AsQueryable();
            if (definition != null) q = q.Where(r => r.DefinitionId == definition);
            if (state != null) q = q.Where(r => r.State == state);
            var runs = await q.OrderByDescending(r => r.CreatedAt).Take(Math.Clamp(take ?? 100, 1, 1000)).ToListAsync();
            foreach (var r in runs) r.StepRuns = r.StepRuns.OrderBy(s => s.Order).ToList();
            return runs;
        });
        api.MapGet("/workflow-runs/{id:guid}", async (Guid id, IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var r = await db.WorkflowRuns.AsNoTracking().Include(x => x.StepRuns).FirstOrDefaultAsync(x => x.Id == id);
            if (r == null) return Results.NotFound();
            r.StepRuns = r.StepRuns.OrderBy(s => s.Order).ToList();
            var deliveries = await db.Deliveries.AsNoTracking().Where(d => d.RunId == id).OrderBy(d => d.StepOrder).ToListAsync();
            return Results.Ok(new { run = r, deliveries });
        });
        Role(api.MapPost("/workflow-runs/{id:guid}/retry", async (Guid id, WorkflowEngine wf) => await wf.RetryAsync(id, default) ? Results.Ok() : Results.NotFound()), "Admin", "Operator");

        // ---------- cutover ----------
        api.MapGet("/cutovers", async (IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            return await db.Cutovers.AsNoTracking().OrderByDescending(c => c.TriggeredAt).Take(500).ToListAsync();
        });
        Role(api.MapPost("/cutovers/{id:guid}/retry", async (Guid id, CutoverService cs) => await cs.RetryFailedAsync(id, default) ? Results.Ok() : Results.BadRequest("Yalnızca Failed kayıtlar yeniden tetiklenir")), "SecurityAdmin");

        // ---------- password policy ----------
        api.MapGet("/password-policy", (PasswordPolicyService p) => p.GetActiveAsync());
        Role(api.MapPut("/password-policy", async (PasswordPolicy r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService audit) =>
        {
            if (r.MinLength < 8 || r.MaxFailedAttempts < 0 || r.LockoutMinutes < 0 || r.HistoryCount < 0 || r.TempPasswordValidityMinutes < 5)
                return Results.BadRequest("Değerler geçersiz (MinLength>=8, TempPasswordValidityMinutes>=5)");
            await using var db = await dbf.CreateDbContextAsync();
            var p = await db.PasswordPolicies.FirstOrDefaultAsync(x => x.IsActive) ?? db.PasswordPolicies.Add(new PasswordPolicy { IsActive = true }).Entity;
            p.Name = r.Name; p.IsSample = r.IsSample; p.MinLength = r.MinLength; p.RequireUpper = r.RequireUpper; p.RequireLower = r.RequireLower;
            p.RequireDigit = r.RequireDigit; p.RequireSpecial = r.RequireSpecial; p.DisallowUsername = r.DisallowUsername; p.HistoryCount = r.HistoryCount;
            p.MaxAgeDays = r.MaxAgeDays; p.MaxFailedAttempts = r.MaxFailedAttempts; p.LockoutMinutes = r.LockoutMinutes;
            p.TempPasswordValidityMinutes = r.TempPasswordValidityMinutes; p.UpdatedAt = DateTime.UtcNow; p.UpdatedBy = Actor(u);
            await db.SaveChangesAsync();
            await audit.WriteAsync(new AuditEntry(AuditTypes.AdminChange, Username: Actor(u), Channel: "admin", Detail: new { op = "policy.update", policy = p }));
            return Results.Ok(p);
        }), "SecurityAdmin");

        // ---------- partner endpoints (outbound SFTP client) ----------
        api.MapGet("/endpoints", async (IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            return (await db.Endpoints.AsNoTracking().ToListAsync()).Select(e => new
            {
                e.Id, e.OrganizationId, e.Name, e.Host, e.Port, e.Username, hasPassword = e.ProtectedPassword != null, e.PrivateKeyPath,
                e.HostKeySha256, e.RemoteDirectory, e.VerifyByReadBack
            });
        });
        Role(api.MapPost("/endpoints", async (EndpointReq r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, IDataProtectionProvider dp, AuditService audit) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var e = new PartnerEndpoint
            {
                OrganizationId = r.OrganizationId, Name = r.Name, Host = r.Host, Port = r.Port, Username = r.Username,
                ProtectedPassword = string.IsNullOrEmpty(r.Password) ? null : dp.CreateProtector(OutboundSftpClient.ProtectorPurpose).Protect(r.Password),
                PrivateKeyPath = r.PrivateKeyPath, HostKeySha256 = r.HostKeySha256, RemoteDirectory = r.RemoteDirectory, VerifyByReadBack = r.VerifyByReadBack
            };
            db.Endpoints.Add(e);
            await db.SaveChangesAsync();
            await audit.WriteAsync(new AuditEntry(AuditTypes.AdminChange, r.OrganizationId, Username: Actor(u), Channel: "admin", Detail: new { op = "endpoint.create", e.Id, r.Host, r.Port, r.HostKeySha256 }));
            return Results.Ok(new { e.Id });
        }), "Admin");
        Role(api.MapPost("/endpoints/{id:guid}/scan-hostkey", async (Guid id, IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var e = await db.Endpoints.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (e == null) return Results.NotFound();
            var fp = await OutboundSftpClient.ScanHostKeyAsync(e.Host, e.Port);
            return Results.Ok(new { observed = fp, pinned = e.HostKeySha256, note = "Parmak izini partnerle bant dışı doğrulayıp PUT /pin ile sabitleyin." });
        }), "Admin");
        Role(api.MapPut("/endpoints/{id:guid}/pin", async (Guid id, PinReq r, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, AuditService audit) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var n = await db.Endpoints.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.HostKeySha256, r.HostKeySha256));
            await audit.WriteAsync(new AuditEntry(AuditTypes.AdminChange, Username: Actor(u), Channel: "admin", Detail: new { op = "endpoint.pin", id, r.HostKeySha256 }));
            return n == 1 ? Results.Ok() : Results.NotFound();
        }), "Admin");
        Role(api.MapPost("/endpoints/{id:guid}/push", async (Guid id, PushReq r, ClaimsPrincipal u, OutboundSftpClient c) =>
            Results.Ok(await c.PushAsync(id, r.LocalPath, r.RemoteName, Actor(u), default))), "Admin", "Operator");
        Role(api.MapPost("/endpoints/{id:guid}/pull", async (Guid id, PullReq r, ClaimsPrincipal u, OutboundSftpClient c) =>
            Results.Ok(await c.PullAsync(id, r.RemoteName, r.LocalFolder, Actor(u), default))), "Admin", "Operator");

        // ---------- audit & reports ----------
        api.MapGet("/audit", async (string? type, string? user, int? take, IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var q = db.AuditEvents.AsNoTracking().AsQueryable();
            if (!string.IsNullOrEmpty(type)) q = q.Where(a => a.Type == type);
            if (!string.IsNullOrEmpty(user)) q = q.Where(a => a.Username == user);
            return await q.OrderByDescending(a => a.Id).Take(Math.Clamp(take ?? 200, 1, 5000)).ToListAsync();
        });
        api.MapGet("/reports/first-logins", async (DateTime? date, IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var q = db.Users.AsNoTracking().Include(x => x.Organization).Where(x => x.FirstLoginAt != null);
            if (date != null) { var d = date.Value.Date; q = q.Where(x => x.FirstLoginAt >= d && x.FirstLoginAt < d.AddDays(1)); }
            var sb = new StringBuilder("organization,username,kind,first_login_at_utc,channel\n");
            foreach (var x in await q.OrderBy(x => x.FirstLoginAt).ToListAsync())
                sb.Append($"{x.Organization!.Code},{x.Username},{x.Kind},{x.FirstLoginAt:O},{x.FirstLoginChannel}\n");
            return Results.Text(sb.ToString(), "text/csv");
        });
    }
}
