using System.Security.Claims;
using System.Security.Cryptography;
using Gecit.Core.Data;
using Gecit.Core.Domain;
using Gecit.Core.Services;
using Gecit.Core.Storage;
using Gecit.Core.Workflow;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace Gecit.Server.Api;

/// <summary>Web channel for partner users: login (triggers cutover), forced password change, gated file access.</summary>
public static class PortalApi
{
    public const string Scheme = "portal";
    public record LoginReq(string Username, string Password);
    public record ChangeReq(string? CurrentPassword, string NewPassword);

    private static Guid UserId(ClaimsPrincipal p) => Guid.Parse(p.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public static void MapPortalApi(this WebApplication app)
    {
        app.MapPost("/portal/api/login", async (LoginReq r, HttpContext ctx, AuthService auth) =>
        {
            var res = await auth.AuthenticatePasswordAsync(r.Username, r.Password, "web", ctx.Connection.RemoteIpAddress?.ToString());
            if (!res.Success) return Results.Json(new { error = res.Failure == AuthFailure.Locked ? "Hesap geçici olarak kilitli" : "Kimlik doğrulanamadı" }, statusCode: 401);
            var claims = new[] { new Claim(ClaimTypes.Name, res.User!.Username), new Claim(ClaimTypes.NameIdentifier, res.User.Id.ToString()) };
            await ctx.SignInAsync(Scheme, new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme)));
            return Results.Ok(new { username = res.User.Username, mustChangePassword = res.User.MustChangePassword });
        });
        app.MapPost("/portal/api/logout", async (HttpContext ctx) => { await ctx.SignOutAsync(Scheme); return Results.Ok(); });

        var g = app.MapGroup("/portal/api").RequireAuthorization(p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser());

        g.MapGet("/me", async (ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, CutoverService cs) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var user = await db.Users.AsNoTracking().Include(x => x.Organization).FirstAsync(x => x.Id == UserId(u));
            var cut = await db.Cutovers.AsNoTracking().Where(c => (c.ScopeType == "user" && c.ScopeKey == user.Id.ToString()) || (c.ScopeType == "org" && c.ScopeKey == user.OrganizationId.ToString()))
                .Select(c => new { c.State, c.TriggeredAt, c.CompletedAt }).FirstOrDefaultAsync();
            return new { user.Username, organization = user.Organization!.Code, user.MustChangePassword, cutover = cut };
        });

        // While MustChangePassword is set the session is already authenticated, so the current secret is not asked again.
        g.MapPost("/change-password", async (ChangeReq r, ClaimsPrincipal u, AuthService auth, IDbContextFactory<GecitDbContext> dbf) =>
        {
            await using var db = await dbf.CreateDbContextAsync();
            var user = await db.Users.AsNoTracking().FirstAsync(x => x.Id == UserId(u));
            var res = await auth.ChangePasswordAsync(user.Id, r.CurrentPassword, r.NewPassword, "web", alreadyAuthenticated: user.MustChangePassword);
            return res.Success ? Results.Ok() : Results.BadRequest(new { errors = res.Errors });
        });

        async Task<(IResult? deny, UserAccount user, Organization org)> Gate(ClaimsPrincipal u, string path, FolderPerms need,
            IDbContextFactory<GecitDbContext> dbf, CutoverService cs, PermissionService ps)
        {
            await using var db = await dbf.CreateDbContextAsync();
            var user = await db.Users.AsNoTracking().FirstAsync(x => x.Id == UserId(u));
            var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == user.OrganizationId);
            var d = await cs.CheckFileAccessAsync(user.Id);
            if (d == GateDecision.PasswordChangeRequired) return (Results.Json(new { error = "Parola değişimi gerekli" }, statusCode: 403), user, org);
            if (d == GateDecision.CutoverPending) return (Results.Json(new { error = "Eski sistem erişimi kapatılıyor; dosya erişimi henüz açılmadı" }, statusCode: 423), user, org);
            if (d != GateDecision.Allowed) return (Results.StatusCode(403), user, org);
            var p = await ps.GetAsync(user, path);
            if ((p & need) != need) return (Results.Json(new { error = "Yetki yok" }, statusCode: 403), user, org);
            return (null, user, org);
        }

        g.MapGet("/files", async (string? path, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, CutoverService cs, PermissionService ps, VirtualFileSystem vfs) =>
        {
            var v = VirtualFileSystem.Normalize(path);
            var (deny, _, org) = await Gate(u, v, FolderPerms.List, dbf, cs, ps);
            if (deny != null) return deny;
            var phys = vfs.ToPhysical(org, v);
            if (!Directory.Exists(phys)) return Results.NotFound();
            return Results.Ok(new DirectoryInfo(phys).EnumerateFileSystemInfos().Where(e => !e.Name.StartsWith(".gecit-")).OrderBy(e => e.Name)
                .Select(e => new { name = e.Name, isDir = e is DirectoryInfo, size = (e as FileInfo)?.Length ?? 0, modified = e.LastWriteTimeUtc }));
        });

        g.MapGet("/download", async (string path, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, CutoverService cs, PermissionService ps, VirtualFileSystem vfs, TransferService ts) =>
        {
            var v = VirtualFileSystem.Normalize(path);
            var (deny, user, org) = await Gate(u, v, FolderPerms.Read, dbf, cs, ps);
            if (deny != null) return deny;
            var phys = vfs.ToPhysical(org, v);
            if (!File.Exists(phys)) return Results.NotFound();
            var t = await ts.StartAsync(new Transfer { OrganizationId = org.Id, OrganizationCode = org.Code, UserId = user.Id, Username = user.Username,
                Direction = TransferDirection.Outbound, Operation = TransferOperation.Download, Channel = "web", Path = v });
            var sha = await FileHash.Sha256Async(phys, default);
            await ts.FinishAsync(t.Id, TransferResult.Success, new FileInfo(phys).Length, sha);
            return Results.File(File.OpenRead(phys), "application/octet-stream", Path.GetFileName(phys));
        });

        g.MapPost("/upload", async (HttpRequest req, string folder, ClaimsPrincipal u, IDbContextFactory<GecitDbContext> dbf, CutoverService cs,
            PermissionService ps, VirtualFileSystem vfs, TransferService ts, WorkflowEngine wf) =>
        {
            var form = await req.ReadFormAsync();
            var file = form.Files.FirstOrDefault();
            if (file == null) return Results.BadRequest("Dosya yok");
            var v = VirtualFileSystem.Normalize(folder.TrimEnd('/') + "/" + Path.GetFileName(file.FileName));
            var (deny, user, org) = await Gate(u, v, FolderPerms.Write, dbf, cs, ps);
            if (deny != null) return deny;
            var phys = vfs.ToPhysical(org, v);
            if (!Directory.Exists(Path.GetDirectoryName(phys))) return Results.NotFound("Hedef klasör yok");
            var t = await ts.StartAsync(new Transfer { OrganizationId = org.Id, OrganizationCode = org.Code, UserId = user.Id, Username = user.Username,
                Direction = TransferDirection.Inbound, Operation = TransferOperation.Upload, Channel = "web", Path = v, SourceIp = req.HttpContext.Connection.RemoteIpAddress?.ToString() });
            var staging = vfs.NewStagingFile(t.Id);
            string sha;
            try
            {
                await using (var o = File.Create(staging))
                await using (var i = file.OpenReadStream())
                {
                    using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buf = new byte[81920];
                    int n;
                    while ((n = await i.ReadAsync(buf)) > 0) { h.AppendData(buf, 0, n); await o.WriteAsync(buf.AsMemory(0, n)); }
                    o.Flush(true);
                    sha = Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
                }
                File.Move(staging, phys, true);
            }
            catch (Exception ex)
            {
                if (File.Exists(staging)) File.Delete(staging);
                await ts.FinishAsync(t.Id, TransferResult.Incomplete, 0, null, ex.Message);
                throw;
            }
            await ts.FinishAsync(t.Id, TransferResult.Success, file.Length, sha);
            await wf.OnUploadCompletedAsync(org.Id, v, sha, default);
            return Results.Ok(new { path = v, sha256 = sha });
        }).DisableAntiforgery();
    }
}
