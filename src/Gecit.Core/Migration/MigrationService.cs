using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gecit.Core.Data;
using Gecit.Core.Domain;
using Gecit.Core.Security;
using Gecit.Core.Storage;
using Gecit.Core.Workflow;
using Microsoft.EntityFrameworkCore;

namespace Gecit.Core.Migration;

public class MigrationMapping
{
    [JsonPropertyName("organizations")] public Dictionary<string, OrgMap> Organizations { get; set; } = new();
    [JsonPropertyName("users")] public Dictionary<string, string> Users { get; set; } = new();
    /// <summary>Legacy path prefix → new virtual path prefix (per organization root).</summary>
    [JsonPropertyName("paths")] public Dictionary<string, string> Paths { get; set; } = new();
    [JsonPropertyName("fileMode")] public string FileMode { get; set; } = "copy";
    [JsonPropertyName("prependSandboxScan")] public bool PrependSandboxScan { get; set; }

    public class OrgMap
    {
        [JsonPropertyName("code")] public string Code { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("rootFolder")] public string RootFolder { get; set; } = "";
        [JsonPropertyName("cutoverMode")] public CutoverMode CutoverMode { get; set; } = CutoverMode.PerUser;
    }

    public string MapPath(string legacyPath)
    {
        var p = legacyPath.Replace('\\', '/');
        foreach (var kv in Paths.OrderByDescending(k => k.Key.Length))
            if (p == kv.Key || p.StartsWith(kv.Key.TrimEnd('/') + "/", StringComparison.Ordinal))
                return VirtualFileSystem.Normalize(kv.Value.TrimEnd('/') + p[kv.Key.TrimEnd('/').Length..]);
        throw new KeyNotFoundException($"Yol eşlemesi yok: {legacyPath}");
    }
}

public enum PlanAction { Create, Update, Unchanged, Error }

public record PlanItem(string Kind, string LegacyKey, PlanAction Action, string Description, string? ErrorCode = null, string? SourceFile = null, int? Line = null);

public record MigrationReport(List<PlanItem> Items)
{
    public int Count(PlanAction a) => Items.Count(i => i.Action == a);
    public string Summary() => string.Join(", ", Items.GroupBy(i => i.Kind).OrderBy(g => g.Key).Select(g =>
        $"{g.Key}: create={g.Count(i => i.Action == PlanAction.Create)} update={g.Count(i => i.Action == PlanAction.Update)} " +
        $"unchanged={g.Count(i => i.Action == PlanAction.Unchanged)} error={g.Count(i => i.Action == PlanAction.Error)}"));
}

/// <summary>
/// Reads a legacy SFTP export (accounts.csv, keys.csv, permissions.csv, jobs.csv, files/) and imports it idempotently.
/// Natural keys are recorded in MigrationItem(Kind, LegacyKey) with a content hash, so a second run changes nothing.
/// </summary>
public class MigrationService(IDbContextFactory<GecitDbContext> dbf, VirtualFileSystem vfs)
{
    /// <summary>File copy primitive (replaceable in tests to simulate a corrupted target).</summary>
    public Func<string, string, Task> FileCopier { get; set; } = (src, dst) => { File.Copy(src, dst, true); return Task.CompletedTask; };

    private record Row(int Line, Dictionary<string, string> F, string Hash);

    private static List<Row> ReadCsv(string path)
    {
        var rows = new List<Row>();
        if (!File.Exists(path)) return rows;
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        if (lines.Length == 0) return rows;
        var header = SplitCsv(lines[0]).Select(h => h.Trim().ToLowerInvariant()).ToArray();
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]) || lines[i].TrimStart().StartsWith('#')) continue;
            var vals = SplitCsv(lines[i]);
            var f = new Dictionary<string, string>();
            for (int c = 0; c < header.Length; c++) f[header[c]] = c < vals.Count ? vals[c].Trim() : "";
            rows.Add(new Row(i + 1, f, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lines[i].Trim()))).ToLowerInvariant()[..32]));
        }
        return rows;
    }

    private static List<string> SplitCsv(string line)
    {
        var res = new List<string>();
        var sb = new StringBuilder();
        bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (q) { if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else if (ch == '"') q = false; else sb.Append(ch); }
            else if (ch == '"') q = true;
            else if (ch == ',') { res.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        res.Add(sb.ToString());
        return res;
    }

    public static MigrationMapping LoadMapping(string path) =>
        JsonSerializer.Deserialize<MigrationMapping>(File.ReadAllText(path), new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } })!;

    public Task<MigrationReport> PreviewAsync(string exportDir, MigrationMapping map, bool includeFiles, CancellationToken ct) =>
        RunAsync(exportDir, map, apply: false, includeFiles, ct);

    public Task<MigrationReport> ImportAsync(string exportDir, MigrationMapping map, bool includeFiles, CancellationToken ct) =>
        RunAsync(exportDir, map, apply: true, includeFiles, ct);

    private async Task<PlanAction> TrackAsync(GecitDbContext db, string kind, string key, string hash, bool apply, string? targetId, CancellationToken ct)
    {
        var item = await db.MigrationItems.FirstOrDefaultAsync(m => m.Kind == kind && m.LegacyKey == key, ct);
        var action = item == null ? PlanAction.Create : item.ContentHash == hash ? PlanAction.Unchanged : PlanAction.Update;
        if (apply && action != PlanAction.Unchanged)
        {
            item ??= db.MigrationItems.Add(new MigrationItem { Kind = kind, LegacyKey = key }).Entity;
            item.ContentHash = hash; item.TargetId = targetId; item.Status = "imported"; item.UpdatedAt = DateTime.UtcNow;
        }
        return action;
    }

    private async Task<MigrationReport> RunAsync(string dir, MigrationMapping map, bool apply, bool includeFiles, CancellationToken ct)
    {
        var items = new List<PlanItem>();
        await using var db = await dbf.CreateDbContextAsync(ct);
        await using var tx = apply ? await db.Database.BeginTransactionAsync(ct) : null;

        // ---- organizations (from mapping) ----
        var orgs = new Dictionary<string, Organization>();
        foreach (var (legacyOrg, m) in map.Organizations)
        {
            var hash = $"{m.Code}|{m.Name}|{m.RootFolder}|{m.CutoverMode}";
            var org = await db.Organizations.FirstOrDefaultAsync(o => o.LegacyId == legacyOrg || o.Code == m.Code, ct);
            var action = await TrackAsync(db, "organization", legacyOrg, hash, apply, null, ct);
            if (apply && action != PlanAction.Unchanged)
            {
                org ??= db.Organizations.Add(new Organization()).Entity;
                org.LegacyId = legacyOrg; org.Code = m.Code; org.Name = m.Name; org.RootFolder = m.RootFolder; org.CutoverMode = m.CutoverMode;
            }
            if (org != null) orgs[legacyOrg] = org;
            items.Add(new PlanItem("organization", legacyOrg, action, $"{legacyOrg} → {m.Code} ({m.CutoverMode})"));
        }
        if (apply) await db.SaveChangesAsync(ct);

        // ---- accounts ----
        var users = new Dictionary<string, UserAccount>();
        foreach (var r in ReadCsv(Path.Combine(dir, "accounts.csv")))
        {
            var legacyUser = r.F.GetValueOrDefault("legacy_username", "");
            PlanItem Err(string code, string msg) => new("account", legacyUser, PlanAction.Error, msg, code, "accounts.csv", r.Line);
            if (legacyUser == "") { items.Add(Err("MissingField", "legacy_username boş")); continue; }
            var legacyOrg = r.F.GetValueOrDefault("org", "");
            if (!map.Organizations.ContainsKey(legacyOrg)) { items.Add(Err("UnmappedOrganization", $"Kurum eşlemesi yok: {legacyOrg}")); continue; }
            var kindStr = r.F.GetValueOrDefault("kind", "human");
            if (kindStr is not ("human" or "service")) { items.Add(Err("InvalidKind", $"kind={kindStr}")); continue; }
            var email = r.F.GetValueOrDefault("email", "");
            if (kindStr == "human" && email == "" && r.F.GetValueOrDefault("phone", "") == "") { items.Add(Err("NoContactChannel", "İnsan kullanıcı için e-posta veya telefon gerekli (geçici parola iletimi)")); continue; }
            var newName = map.Users.GetValueOrDefault(legacyUser, legacyUser);
            var dupe = items.Any(i => i.Kind == "account" && i.Action != PlanAction.Error && i.Description.StartsWith(newName + " "));
            if (dupe) { items.Add(Err("DuplicateTarget", $"Hedef kullanıcı adı tekrar ediyor: {newName}")); continue; }

            var action = await TrackAsync(db, "account", legacyUser, r.Hash, apply, null, ct);
            var user = await db.Users.FirstOrDefaultAsync(u => u.LegacyId == legacyUser || u.Username == newName, ct);
            if (apply && action != PlanAction.Unchanged && orgs.TryGetValue(legacyOrg, out var org))
            {
                if (user == null)
                {
                    user = db.Users.Add(new UserAccount
                    {
                        Username = newName, OrganizationId = org.Id, Status = UserStatus.PendingActivation,
                        MustChangePassword = kindStr == "human", CreatedBy = "migration"
                    }).Entity;
                }
                user.LegacyId = legacyUser; user.Kind = kindStr == "service" ? UserKind.Service : UserKind.Human;
                user.Email = email == "" ? null : email; user.Phone = r.F.GetValueOrDefault("phone") is { Length: > 0 } ph ? ph : null;
                var li = await db.LegacyIdentities.FirstOrDefaultAsync(l => l.LegacyUsername == legacyUser, ct)
                         ?? db.LegacyIdentities.Add(new LegacyIdentity { LegacyUsername = legacyUser }).Entity;
                li.OrganizationId = org.Id; li.UserId = user.Id; li.Kind = user.Kind;
            }
            if (user != null) users[legacyUser] = user;
            items.Add(new PlanItem("account", legacyUser, action, $"{newName} ({kindStr}, {map.Organizations[legacyOrg].Code})", SourceFile: "accounts.csv", Line: r.Line));
        }
        if (apply) await db.SaveChangesAsync(ct);

        // ---- SSH public keys ----
        foreach (var r in ReadCsv(Path.Combine(dir, "keys.csv")))
        {
            var legacyUser = r.F.GetValueOrDefault("legacy_username", "");
            var key = $"{legacyUser}|{r.Hash}";
            PlanItem Err(string code, string msg) => new("ssh-key", key, PlanAction.Error, msg, code, "keys.csv", r.Line);
            if (!users.ContainsKey(legacyUser) && !items.Any(i => i.Kind == "account" && i.LegacyKey == legacyUser && i.Action != PlanAction.Error))
            { items.Add(Err("UnknownAccount", $"Hesap bulunamadı: {legacyUser}")); continue; }
            ParsedPublicKey parsed;
            try { parsed = SshKeyUtil.Parse(r.F.GetValueOrDefault("public_key", "")); }
            catch (Exception ex) when (ex is FormatException or NotSupportedException)
            {
                items.Add(Err(ex.Message.StartsWith("UnsupportedKeyType") ? "UnsupportedKeyType" : "InvalidKey", ex.Message)); continue;
            }
            var action = await TrackAsync(db, "ssh-key", $"{legacyUser}|{parsed.Fingerprint}", r.Hash, apply, null, ct);
            if (apply && action != PlanAction.Unchanged && users.TryGetValue(legacyUser, out var u))
            {
                if (!await db.SshKeys.AnyAsync(k => k.UserId == u.Id && k.Fingerprint == parsed.Fingerprint, ct))
                    db.SshKeys.Add(new SshPublicKey { UserId = u.Id, Algorithm = parsed.Algorithm, KeyBase64 = Convert.ToBase64String(parsed.Blob), Fingerprint = parsed.Fingerprint, Comment = parsed.Comment, LegacyId = legacyUser });
            }
            items.Add(new PlanItem("ssh-key", $"{legacyUser}|{parsed.Fingerprint}", action, $"{parsed.Algorithm} {parsed.Fingerprint}", SourceFile: "keys.csv", Line: r.Line));
        }
        if (apply) await db.SaveChangesAsync(ct);

        // ---- folder permissions ----
        foreach (var r in ReadCsv(Path.Combine(dir, "permissions.csv")))
        {
            var subject = r.F.GetValueOrDefault("legacy_username", "");
            var legacyPath = r.F.GetValueOrDefault("path", "");
            var key = $"{subject}|{legacyPath}";
            PlanItem Err(string code, string msg) => new("permission", key, PlanAction.Error, msg, code, "permissions.csv", r.Line);
            string vpath;
            try { vpath = map.MapPath(legacyPath); } catch (KeyNotFoundException ex) { items.Add(Err("UnmappedPath", ex.Message)); continue; }
            FolderPerms perms = FolderPerms.None;
            bool bad = false;
            foreach (var p in r.F.GetValueOrDefault("perms", "").Split(new[] { ';', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (Enum.TryParse<FolderPerms>(p, true, out var fp)) perms |= fp; else { items.Add(Err("InvalidPermission", $"Bilinmeyen izin: {p}")); bad = true; break; }
            }
            if (bad) continue;
            Guid orgId; Guid? userId = null;
            if (subject.StartsWith("org:"))
            {
                var lo = subject[4..];
                if (!orgs.TryGetValue(lo, out var o)) { if (!map.Organizations.ContainsKey(lo)) { items.Add(Err("UnmappedOrganization", lo)); continue; } orgId = Guid.Empty; }
                else orgId = o.Id;
            }
            else if (users.TryGetValue(subject, out var u)) { orgId = u.OrganizationId; userId = u.Id; }
            else if (items.Any(i => i.Kind == "account" && i.LegacyKey == subject && i.Action != PlanAction.Error)) { orgId = Guid.Empty; }
            else { items.Add(Err("UnknownAccount", subject)); continue; }
            var action = await TrackAsync(db, "permission", key, r.Hash, apply, null, ct);
            if (apply && action != PlanAction.Unchanged && orgId != Guid.Empty)
            {
                var fp = await db.FolderPermissions.FirstOrDefaultAsync(x => x.OrganizationId == orgId && x.UserId == userId && x.Path == vpath, ct)
                         ?? db.FolderPermissions.Add(new FolderPermission { OrganizationId = orgId, UserId = userId, Path = vpath }).Entity;
                fp.Perms = perms; fp.LegacyId = key;
            }
            items.Add(new PlanItem("permission", key, action, $"{vpath} = {perms}", SourceFile: "permissions.csv", Line: r.Line));
        }
        if (apply) await db.SaveChangesAsync(ct);

        // ---- jobs → workflow definitions with generated Copy/Move steps ----
        // Jobs that watch the same (organization, source folder, pattern) become ONE workflow, so a Move can never race a Copy:
        // all Copy steps run first (in job order), the single Move step last. More than one Move per group is an error.
        var validJobs = new List<(Row Row, string JobId, string LegacyOrg, string Act, string Src, string Dst, string Pattern)>();
        foreach (var r in ReadCsv(Path.Combine(dir, "jobs.csv")))
        {
            var jobId = r.F.GetValueOrDefault("job_id", "");
            PlanItem Err(string code, string msg) => new("workflow-job", jobId, PlanAction.Error, msg, code, "jobs.csv", r.Line);
            var legacyOrg = r.F.GetValueOrDefault("org", "");
            if (!map.Organizations.ContainsKey(legacyOrg)) { items.Add(Err("UnmappedOrganization", legacyOrg)); continue; }
            var act = r.F.GetValueOrDefault("action", "").ToLowerInvariant();
            if (act is not ("copy" or "move")) { items.Add(Err("UnsupportedAction", $"Desteklenmeyen iş türü: {act}")); continue; }
            string src, dst;
            try { src = map.MapPath(r.F["source_folder"]); dst = map.MapPath(r.F["target_folder"]); }
            catch (KeyNotFoundException ex) { items.Add(Err("UnmappedPath", ex.Message)); continue; }
            var pattern = r.F.GetValueOrDefault("file_pattern", "*") is { Length: > 0 } fpat ? fpat : "*";
            validJobs.Add((r, jobId, legacyOrg, act, src, dst, pattern));
        }
        foreach (var g in validJobs.GroupBy(j => (j.LegacyOrg, j.Src, j.Pattern)))
        {
            var jobs = g.ToList();
            var groupKey = $"{g.Key.LegacyOrg}|{g.Key.Src}|{g.Key.Pattern}";
            var moves = jobs.Count(j => j.Act == "move");
            if (moves > 1)
            {
                foreach (var j in jobs)
                    items.Add(new PlanItem("workflow-job", j.JobId, PlanAction.Error,
                        $"Aynı kaynak/desen için birden fazla Move ({string.Join(",", jobs.Where(x => x.Act == "move").Select(x => x.JobId))})", "ConflictingMoves", "jobs.csv", j.Row.Line));
                continue;
            }
            var ordered = jobs.Where(j => j.Act == "copy").Concat(jobs.Where(j => j.Act == "move")).ToList();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                string.Join("+", ordered.Select(j => j.Row.Hash)) + (map.PrependSandboxScan ? "+scan" : "")))).ToLowerInvariant();
            var legacyId = "grp:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(groupKey)))[..24].ToLowerInvariant();
            var action = await TrackAsync(db, "workflow", legacyId, hash, apply, null, ct);
            if (apply && action != PlanAction.Unchanged && orgs.TryGetValue(g.Key.LegacyOrg, out var org))
            {
                var def = await db.Workflows.Include(w => w.Steps).FirstOrDefaultAsync(w => w.LegacyId == legacyId, ct);
                if (def == null) def = db.Workflows.Add(new WorkflowDefinition { LegacyId = legacyId }).Entity;
                else { db.WorkflowSteps.RemoveRange(def.Steps); def.Steps.Clear(); def.Version++; await db.SaveChangesAsync(ct); }
                def.Name = $"migrated:{string.Join("+", ordered.Select(j => j.JobId))}"; if (def.Name.Length > 250) def.Name = def.Name[..250];
                def.OrganizationId = org.Id; def.TriggerFolder = g.Key.Src; def.FilePattern = g.Key.Pattern; def.Enabled = true; def.UpdatedAt = DateTime.UtcNow;
                int order = 1;
                if (map.PrependSandboxScan) def.Steps.Add(new WorkflowStep { DefinitionId = def.Id, Order = order++, Action = WorkflowActionNames.SandboxScan, ConfigJson = "{\"timeoutSeconds\":60}" });
                foreach (var j in ordered)
                    def.Steps.Add(new WorkflowStep
                    {
                        DefinitionId = def.Id, Order = order++, Action = j.Act == "copy" ? WorkflowActionNames.Copy : WorkflowActionNames.Move,
                        ConfigJson = JsonSerializer.Serialize(new { targetFolder = j.Dst, onConflict = "fail", legacyJob = j.JobId })
                    });
            }
            items.Add(new PlanItem("workflow", legacyId, action,
                $"{g.Key.Src}/{g.Key.Pattern}: {(map.PrependSandboxScan ? "SandboxScan > " : "")}{string.Join(" > ", ordered.Select(j => (j.Act == "copy" ? "Copy " : "Move ") + j.Dst))}",
                SourceFile: "jobs.csv", Line: jobs[0].Row.Line));
            foreach (var j in ordered) items.Add(new PlanItem("workflow-job", j.JobId, action, $"→ {legacyId}", SourceFile: "jobs.csv", Line: j.Row.Line));
        }
        if (apply) await db.SaveChangesAsync(ct);

        // ---- files ----
        if (includeFiles) await FilesAsync(db, dir, map, apply, items, ct);
        if (apply) { await db.SaveChangesAsync(ct); await tx!.CommitAsync(ct); }
        return new MigrationReport(items);
    }

    /// <summary>files/&lt;legacy_org&gt;/&lt;legacy path...&gt; → organization root via path mapping. Move deletes the source only after target hash verification.</summary>
    private async Task FilesAsync(GecitDbContext db, string dir, MigrationMapping map, bool apply, List<PlanItem> items, CancellationToken ct)
    {
        var filesRoot = Path.Combine(dir, "files");
        if (!Directory.Exists(filesRoot)) return;
        foreach (var orgDir in Directory.GetDirectories(filesRoot))
        {
            var legacyOrg = Path.GetFileName(orgDir);
            if (!map.Organizations.TryGetValue(legacyOrg, out var om))
            { items.Add(new PlanItem("file", legacyOrg, PlanAction.Error, "Kurum eşlemesi yok", "UnmappedOrganization")); continue; }
            var org = await db.Organizations.FirstOrDefaultAsync(o => o.Code == om.Code, ct);
            foreach (var f in Directory.EnumerateFiles(orgDir, "*", SearchOption.AllDirectories).OrderBy(x => x))
            {
                var legacyPath = "/" + Path.GetRelativePath(orgDir, f).Replace('\\', '/');
                var key = $"{legacyOrg}:{legacyPath}";
                string vpath;
                try { vpath = map.MapPath(legacyPath); }
                catch (KeyNotFoundException ex) { items.Add(new PlanItem("file", key, PlanAction.Error, ex.Message, "UnmappedPath")); continue; }
                var sha = await FileHash.Sha256Async(f, ct);
                var action = await TrackAsync(db, "file", key, sha, false, null, ct);
                if (apply && org != null && action != PlanAction.Unchanged)
                {
                    var dst = vfs.ToPhysical(org, vpath);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    if (!File.Exists(dst) || await FileHash.Sha256Async(dst, ct) != sha)
                    {
                        var tmp = dst + ".gecit-migrate-tmp";
                        await FileCopier(f, tmp);
                        if (await FileHash.Sha256Async(tmp, ct) != sha)
                        {
                            File.Delete(tmp);
                            items.Add(new PlanItem("file", key, PlanAction.Error, "Hedef hash doğrulanamadı; kaynak korunuyor", "IntegrityMismatch"));
                            continue;
                        }
                        File.Move(tmp, dst, true);
                    }
                    await TrackAsync(db, "file", key, sha, true, vpath, ct);
                    if (map.FileMode == "move" && await FileHash.Sha256Async(dst, ct) == sha) File.Delete(f);
                }
                items.Add(new PlanItem("file", key, action, $"{vpath} sha256={sha[..12]}…"));
            }
        }
    }

    public record ReconcileLine(string Kind, string Key, string Status, string Detail);

    /// <summary>Source (export) vs target (DB + storage) comparison.</summary>
    public async Task<List<ReconcileLine>> ReconcileAsync(string dir, MigrationMapping map, CancellationToken ct)
    {
        var res = new List<ReconcileLine>();
        // Records the importer rejected (and reported in the error report) are reconciled as SOURCE-REJECTED, not MISSING.
        var preview = await PreviewAsync(dir, map, false, ct);
        var rejected = preview.Items.Where(i => i.Action == PlanAction.Error).Select(i => (i.Kind, i.LegacyKey)).ToHashSet();
        var rejectedAccounts = rejected.Where(x => x.Kind == "account").Select(x => x.LegacyKey).ToHashSet();
        await using var db = await dbf.CreateDbContextAsync(ct);
        var accountNames = ReadCsv(Path.Combine(dir, "accounts.csv")).Select(r => r.F.GetValueOrDefault("legacy_username", "")).ToHashSet();
        foreach (var r in ReadCsv(Path.Combine(dir, "accounts.csv")))
        {
            var lu = r.F.GetValueOrDefault("legacy_username", "");
            if (rejectedAccounts.Contains(lu)) { res.Add(new ReconcileLine("account", lu, "SOURCE-REJECTED", "hata raporunda")); continue; }
            var u = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.LegacyId == lu, ct);
            var li = await db.LegacyIdentities.AsNoTracking().FirstOrDefaultAsync(x => x.LegacyUsername == lu, ct);
            res.Add(new ReconcileLine("account", lu, u != null && li?.UserId == u.Id ? "OK" : "MISSING", u?.Username ?? "-"));
        }
        foreach (var r in ReadCsv(Path.Combine(dir, "keys.csv")))
        {
            var lu = r.F.GetValueOrDefault("legacy_username", "");
            string fp;
            try { fp = SshKeyUtil.Parse(r.F.GetValueOrDefault("public_key", "")).Fingerprint; }
            catch { res.Add(new ReconcileLine("ssh-key", lu, "SOURCE-REJECTED", "kaynak anahtar desteklenmiyor/geçersiz")); continue; }
            if (!accountNames.Contains(lu) || rejectedAccounts.Contains(lu)) { res.Add(new ReconcileLine("ssh-key", $"{lu}|{fp}", "SOURCE-REJECTED", "hesap yok/reddedildi")); continue; }
            var ok = await db.SshKeys.AsNoTracking().AnyAsync(k => k.Fingerprint == fp && db.Users.Any(u => u.Id == k.UserId && u.LegacyId == lu), ct);
            res.Add(new ReconcileLine("ssh-key", $"{lu}|{fp}", ok ? "OK" : "MISSING", ""));
        }
        var defs = await db.Workflows.AsNoTracking().Include(w => w.Steps).Where(w => w.LegacyId != null).ToListAsync(ct);
        foreach (var r in ReadCsv(Path.Combine(dir, "jobs.csv")))
        {
            var j = r.F.GetValueOrDefault("job_id", "");
            if (rejected.Contains(("workflow-job", j))) { res.Add(new ReconcileLine("workflow-job", j, "SOURCE-REJECTED", "hata raporunda")); continue; }
            var step = defs.SelectMany(d => d.Steps.Select(s => (d, s))).FirstOrDefault(x => x.s.ConfigJson.Contains($"\"legacyJob\":\"{j}\""));
            res.Add(new ReconcileLine("workflow-job", j, step.s != null ? "OK" : "MISSING",
                step.s == null ? "" : $"{step.d.TriggerFolder}/{step.d.FilePattern} step {step.s.Order} {step.s.Action}"));
        }
        var filesRoot = Path.Combine(dir, "files");
        if (Directory.Exists(filesRoot))
            foreach (var orgDir in Directory.GetDirectories(filesRoot))
            {
                var lo = Path.GetFileName(orgDir);
                if (!map.Organizations.TryGetValue(lo, out var om)) continue;
                var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Code == om.Code, ct);
                foreach (var f in Directory.EnumerateFiles(orgDir, "*", SearchOption.AllDirectories))
                {
                    var lp = "/" + Path.GetRelativePath(orgDir, f).Replace('\\', '/');
                    string vpath;
                    try { vpath = map.MapPath(lp); } catch { res.Add(new ReconcileLine("file", lp, "UNMAPPED", "")); continue; }
                    var dst = org == null ? null : vfs.ToPhysical(org, vpath);
                    var srcSha = await FileHash.Sha256Async(f, ct);
                    var status = dst == null || !File.Exists(dst) ? "MISSING" : await FileHash.Sha256Async(dst, ct) == srcSha ? "OK" : "HASH-MISMATCH";
                    res.Add(new ReconcileLine("file", $"{lo}:{lp}", status, vpath));
                }
            }
        // files that were moved (source deleted) are reconciled from the migration ledger
        foreach (var m in await db.MigrationItems.AsNoTracking().Where(m => m.Kind == "file").ToListAsync(ct))
        {
            if (res.Any(x => x.Kind == "file" && x.Key == m.LegacyKey)) continue;
            var lo = m.LegacyKey.Split(':')[0];
            if (!map.Organizations.TryGetValue(lo, out var om)) continue;
            var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Code == om.Code, ct);
            var dst = org == null || m.TargetId == null ? null : vfs.ToPhysical(org, m.TargetId);
            var status = dst == null || !File.Exists(dst) ? "MISSING" : await FileHash.Sha256Async(dst, ct) == m.ContentHash ? "OK (kaynak taşındı)" : "HASH-MISMATCH";
            res.Add(new ReconcileLine("file", m.LegacyKey, status, m.TargetId ?? ""));
        }
        return res;
    }
}
