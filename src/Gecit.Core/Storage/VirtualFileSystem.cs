using Gecit.Core.Data;
using Gecit.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Gecit.Core.Storage;

public class PathEscapeException(string msg) : Exception(msg);

/// <summary>
/// Maps organization-relative virtual paths ("/inbox/a.csv") to physical paths under the organization root.
/// The organization root is the only reachable tree: ".." cannot leave it and reparse points are refused.
/// </summary>
public class VirtualFileSystem(IOptions<GecitOptions> opt)
{
    public string StorageRoot => Path.GetFullPath(opt.Value.StorageRoot);
    public string StagingRoot => Path.GetFullPath(opt.Value.StagingRoot);

    public string OrgRoot(Organization org)
    {
        var root = Path.GetFullPath(Path.Combine(StorageRoot, org.RootFolder));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>Normalizes a client path into an absolute virtual path ("/a/b"). Relative paths are resolved against "/".</summary>
    public static string Normalize(string? virtualPath, string cwd = "/")
    {
        var p = string.IsNullOrEmpty(virtualPath) || virtualPath == "." ? cwd : virtualPath;
        if (!p.StartsWith('/')) p = cwd.TrimEnd('/') + "/" + p;
        var stack = new List<string>();
        foreach (var seg in p.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".") continue;
            if (seg == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); continue; }
            if (seg.Contains('\\') || seg.Contains('\0')) throw new PathEscapeException("Geçersiz karakter");
            stack.Add(seg);
        }
        return "/" + string.Join('/', stack);
    }

    public string ToPhysical(Organization org, string virtualPath)
    {
        var root = OrgRoot(org);
        var v = Normalize(virtualPath);
        var full = Path.GetFullPath(Path.Combine(root, v.TrimStart('/')));
        if (full != root && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new PathEscapeException("Yol kurum kökü dışına çıkamaz");
        // refuse symlinks anywhere between root and target
        var probe = full;
        while (probe.Length > root.Length)
        {
            if ((File.Exists(probe) || Directory.Exists(probe)) && new FileInfo(probe).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new PathEscapeException("Sembolik bağlantılar izlenmez");
            probe = Path.GetDirectoryName(probe)!;
        }
        return full;
    }

    public string ToVirtual(Organization org, string physical)
    {
        var root = OrgRoot(org);
        var full = Path.GetFullPath(physical);
        if (full == root) return "/";
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new PathEscapeException("Kök dışında");
        return "/" + full[(root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');
    }

    public string NewStagingFile(Guid transferId)
    {
        Directory.CreateDirectory(StagingRoot);
        return Path.Combine(StagingRoot, transferId.ToString("N") + ".gecit-part");
    }
}

/// <summary>Folder permission resolution: longest matching path prefix wins; a user-specific rule beats an org-wide rule at equal length.</summary>
public class PermissionService(IDbContextFactory<GecitDbContext> dbf)
{
    public async Task<FolderPerms> GetAsync(UserAccount user, string virtualPath, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var rules = await db.FolderPermissions.AsNoTracking()
            .Where(p => p.OrganizationId == user.OrganizationId && (p.UserId == null || p.UserId == user.Id)).ToListAsync(ct);
        return Resolve(rules, user.Id, VirtualFileSystem.Normalize(virtualPath));
    }

    public static FolderPerms Resolve(IEnumerable<FolderPermission> rules, Guid userId, string path)
    {
        FolderPermission? best = null;
        int bestLen = -1;
        foreach (var r in rules)
        {
            var rp = VirtualFileSystem.Normalize(r.Path);
            var matches = rp == "/" || path == rp || path.StartsWith(rp + "/", StringComparison.Ordinal);
            if (!matches) continue;
            var len = rp == "/" ? 0 : rp.Length;
            if (len > bestLen || (len == bestLen && r.UserId == userId && best?.UserId == null)) { best = r; bestLen = len; }
        }
        return best?.Perms ?? FolderPerms.None;
    }
}
