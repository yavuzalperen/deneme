using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Gecit.Core.Domain;
using Gecit.Core.Storage;

namespace Gecit.Core.Workflow;

public static class WorkflowActionNames
{
    public const string SandboxScan = "SandboxScan", Copy = "Copy", Move = "Move", Delete = "Delete", CreateFolder = "CreateFolder",
        Encrypt = "Encrypt", Decrypt = "Decrypt", Compress = "Compress", Extract = "Extract";
    public static readonly string[] All = [SandboxScan, Copy, Move, Delete, CreateFolder, Encrypt, Decrypt, Compress, Extract];
}

public record StepSnapshot(int Order, string Action, string ConfigJson);

public class StepContext
{
    public required WorkflowRun Run { get; init; }
    public required StepSnapshot Step { get; init; }
    public required Organization Org { get; init; }
    public required VirtualFileSystem Vfs { get; init; }
    public required JsonElement Config { get; init; }
    /// <summary>Delivery already recorded for this (run, step) in the ledger.</summary>
    public Delivery? ExistingDelivery { get; init; }
    public string? CurrentVirtual => Run.CurrentPath;

    public string? Str(string name, string? def = null) =>
        Config.ValueKind == JsonValueKind.Object && Config.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : def;
    public int Int(string name, int def) =>
        Config.ValueKind == JsonValueKind.Object && Config.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : def;
    public long Long(string name, long def) =>
        Config.ValueKind == JsonValueKind.Object && Config.TryGetProperty(name, out var v) && v.TryGetInt64(out var i) ? i : def;
    public bool Bool(string name, bool def) =>
        Config.ValueKind == JsonValueKind.Object && Config.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : def;

    public string Template(string s) => s
        .Replace("{yyyy}", Run.CreatedAt.ToString("yyyy")).Replace("{MM}", Run.CreatedAt.ToString("MM"))
        .Replace("{dd}", Run.CreatedAt.ToString("dd")).Replace("{runId}", Run.Id.ToString("N"));
}

public record StepOutcome(StepState State, string? Message = null, string? OutputVirtual = null, string? Sha256 = null,
    bool ChangesCurrent = false, string? NewCurrentVirtual = null, Delivery? NewDelivery = null);

public static class FileHash
{
    public static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
    }
}

public class WorkflowActions(ISandboxScanner scanner, GecitOptions options)
{
    public async Task<StepOutcome> ExecuteAsync(StepContext c, CancellationToken ct)
    {
        return c.Step.Action switch
        {
            WorkflowActionNames.SandboxScan => await ScanAsync(c, ct),
            WorkflowActionNames.Copy => await CopyOrMoveAsync(c, move: false, ct),
            WorkflowActionNames.Move => await CopyOrMoveAsync(c, move: true, ct),
            WorkflowActionNames.Delete => Delete(c),
            WorkflowActionNames.CreateFolder => CreateFolder(c),
            WorkflowActionNames.Encrypt => await EncryptAsync(c, ct),
            WorkflowActionNames.Decrypt => await DecryptAsync(c, ct),
            WorkflowActionNames.Compress => await CompressAsync(c, ct),
            WorkflowActionNames.Extract => await ExtractAsync(c, ct),
            _ => new StepOutcome(StepState.Failed, $"Unknown action {c.Step.Action}")
        };
    }

    private static string RequireCurrent(StepContext c, out string physical)
    {
        if (c.CurrentVirtual == null) throw new InvalidOperationException("No current file (deleted by an earlier step)");
        physical = c.Vfs.ToPhysical(c.Org, c.CurrentVirtual);
        return c.CurrentVirtual;
    }

    private async Task<StepOutcome> ScanAsync(StepContext c, CancellationToken ct)
    {
        var v = RequireCurrent(c, out var phys);
        if (!File.Exists(phys)) return new StepOutcome(StepState.Failed, "Current file not found");
        var sha = await FileHash.Sha256Async(phys, ct);
        var r = await scanner.ScanAsync(phys, Path.GetFileName(phys), sha, $"{c.Run.Id}:{c.Step.Order}",
            TimeSpan.FromSeconds(c.Int("timeoutSeconds", 60)), TimeSpan.FromMilliseconds(c.Int("pollIntervalMs", 1000)), ct);
        switch (r.Verdict)
        {
            case ScanVerdict.Clean:
                return new StepOutcome(StepState.Succeeded, r.Message, v, sha);
            case ScanVerdict.Malicious:
                var q = c.Str("quarantineFolder");
                if (q != null)
                {
                    var qv = VirtualFileSystem.Normalize(c.Template(q).TrimEnd('/') + "/" + c.Run.Id.ToString("N") + "-" + Path.GetFileName(phys));
                    var qp = c.Vfs.ToPhysical(c.Org, qv);
                    Directory.CreateDirectory(Path.GetDirectoryName(qp)!);
                    File.Move(phys, qp);
                    return new StepOutcome(StepState.Failed, r.Message + $" (karantina: {qv})", qv, sha, true, qv);
                }
                return new StepOutcome(StepState.Failed, r.Message, v, sha);
            default:
                // Fail-closed: no verdict means no delivery.
                return new StepOutcome(StepState.Blocked, r.Message, v, sha);
        }
    }

    private async Task<StepOutcome> CopyOrMoveAsync(StepContext c, bool move, CancellationToken ct)
    {
        var target = c.Str("targetFolder") ?? throw new InvalidOperationException("targetFolder is required");
        var onConflict = c.Str("onConflict", "fail")!;
        var srcVirtual = c.CurrentVirtual ?? throw new InvalidOperationException("No current file");
        var srcPhys = c.Vfs.ToPhysical(c.Org, srcVirtual);
        var dstVirtual = VirtualFileSystem.Normalize(c.Template(target).TrimEnd('/') + "/" + Path.GetFileName(srcVirtual));
        var dstPhys = c.Vfs.ToPhysical(c.Org, dstVirtual);
        if (dstPhys == srcPhys) return new StepOutcome(StepState.Failed, "Source and target are the same file");

        // 1) Ledger says delivered → never deliver twice.
        if (c.ExistingDelivery != null)
        {
            if (move && File.Exists(srcPhys) && File.Exists(dstPhys) && await FileHash.Sha256Async(dstPhys, ct) == c.ExistingDelivery.Sha256)
                File.Delete(srcPhys); // crash between delivery record and source removal
            return new StepOutcome(StepState.AlreadyDelivered, "Teslimat defterinde kayıtlı; ikinci teslimat yapılmadı", dstVirtual,
                c.ExistingDelivery.Sha256, move, move ? dstVirtual : null);
        }

        bool srcExists = File.Exists(srcPhys);
        string? srcSha = srcExists ? await FileHash.Sha256Async(srcPhys, ct) : null;
        if (File.Exists(dstPhys))
        {
            var dstSha = await FileHash.Sha256Async(dstPhys, ct);
            // 2) Target already holds exactly this content (crash after write, before ledger) → record, do not write again.
            if (srcSha == null || dstSha == srcSha)
            {
                if (move && srcExists) File.Delete(srcPhys);
                return new StepOutcome(StepState.AlreadyDelivered, "Hedefte aynı içerik mevcut; ikinci teslimat yapılmadı", dstVirtual, dstSha,
                    move, move ? dstVirtual : null, new Delivery { RunId = c.Run.Id, StepOrder = c.Step.Order, TargetPath = dstVirtual, Sha256 = dstSha });
            }
            if (onConflict == "fail") return new StepOutcome(StepState.Failed, $"Hedefte farklı içerikli dosya var: {dstVirtual}");
            if (onConflict == "skip-if-same") return new StepOutcome(StepState.Failed, $"Hedefte farklı içerikli dosya var: {dstVirtual}");
        }
        if (!srcExists) return new StepOutcome(StepState.Failed, "Kaynak dosya yok: " + srcVirtual);

        Directory.CreateDirectory(Path.GetDirectoryName(dstPhys)!);
        var tmp = Path.Combine(Path.GetDirectoryName(dstPhys)!, $".gecit-tmp-{c.Run.Id:N}-{c.Step.Order}");
        await using (var input = new FileStream(srcPhys, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
        await using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        {
            await input.CopyToAsync(output, 1 << 16, ct);
            await output.FlushAsync(ct);
            output.Flush(true);
        }
        var written = await FileHash.Sha256Async(tmp, ct);
        if (written != srcSha)
        {
            File.Delete(tmp);
            return new StepOutcome(StepState.Failed, "Hedef bütünlük doğrulaması başarısız; kaynak korunuyor");
        }
        File.Move(tmp, dstPhys, overwrite: onConflict == "overwrite");
        if (options.Testing.CrashAfterDeliveryWrite == c.Step.Action)
        {
            options.Testing.CrashAfterDeliveryWrite = null;
            Environment.FailFast($"TEST: crash after {c.Step.Action} wrote {dstVirtual} before the ledger was updated");
        }
        // Move: the source is removed only after the target hash has been verified above.
        if (move) File.Delete(srcPhys);
        return new StepOutcome(StepState.Succeeded, move ? "Taşındı (hedef doğrulandı, kaynak silindi)" : "Kopyalandı (kaynak korunuyor)",
            dstVirtual, written, move, move ? dstVirtual : null,
            new Delivery { RunId = c.Run.Id, StepOrder = c.Step.Order, TargetPath = dstVirtual, Sha256 = written });
    }

    private static StepOutcome Delete(StepContext c)
    {
        var path = c.Str("path");
        var v = path != null ? VirtualFileSystem.Normalize(c.Template(path)) : c.CurrentVirtual ?? throw new InvalidOperationException("No current file");
        var p = c.Vfs.ToPhysical(c.Org, v);
        if (p == c.Vfs.OrgRoot(c.Org)) return new StepOutcome(StepState.Failed, "Kurum kökü silinemez");
        if (File.Exists(p)) File.Delete(p);
        else if (Directory.Exists(p)) Directory.Delete(p, recursive: true);
        var clearsCurrent = v == c.CurrentVirtual;
        return new StepOutcome(StepState.Succeeded, "Silindi", v, null, clearsCurrent, null);
    }

    private static StepOutcome CreateFolder(StepContext c)
    {
        var v = VirtualFileSystem.Normalize(c.Template(c.Str("path") ?? throw new InvalidOperationException("path is required")));
        Directory.CreateDirectory(c.Vfs.ToPhysical(c.Org, v));
        return new StepOutcome(StepState.Succeeded, "Klasör hazır", v);
    }

    private byte[] Key(string keyId) =>
        options.EncryptionKeys.TryGetValue(keyId, out var b64) ? Convert.FromBase64String(b64) : throw new InvalidOperationException($"Unknown keyId {keyId}");

    private async Task<StepOutcome> EncryptAsync(StepContext c, CancellationToken ct)
    {
        var v = RequireCurrent(c, out var phys);
        var keyId = c.Str("keyId", "default")!;
        var outV = v + ".genc";
        var outP = c.Vfs.ToPhysical(c.Org, outV);
        var tmp = outP + ".gecit-tmp";
        await using (var i = File.OpenRead(phys))
        await using (var o = File.Create(tmp))
            await FileCrypto.EncryptAsync(i, o, keyId, Key(keyId), ct);
        File.Move(tmp, outP, true);
        if (c.Bool("deleteInput", true)) File.Delete(phys);
        return new StepOutcome(StepState.Succeeded, $"AES-256-GCM ({keyId})", outV, await FileHash.Sha256Async(outP, ct), true, outV);
    }

    private async Task<StepOutcome> DecryptAsync(StepContext c, CancellationToken ct)
    {
        var v = RequireCurrent(c, out var phys);
        var outV = v.EndsWith(".genc") ? v[..^5] : v + ".dec";
        var outP = c.Vfs.ToPhysical(c.Org, outV);
        var tmp = outP + ".gecit-tmp";
        try
        {
            await using (var i = File.OpenRead(phys))
            {
                var keyId = await FileCrypto.ReadKeyIdAsync(i, ct);
                if (c.Str("keyId") is { } expected && expected != keyId) return new StepOutcome(StepState.Failed, $"Beklenmeyen anahtar {keyId}");
                await using var o = File.Create(tmp);
                await FileCrypto.DecryptAsync(i, o, Key(keyId), ct);
            }
        }
        catch (CryptographicException ex)
        {
            File.Delete(tmp);
            return new StepOutcome(StepState.Failed, "Şifre çözme/bütünlük hatası: " + ex.Message);
        }
        File.Move(tmp, outP, true);
        if (c.Bool("deleteInput", true)) File.Delete(phys);
        return new StepOutcome(StepState.Succeeded, "Çözüldü", outV, await FileHash.Sha256Async(outP, ct), true, outV);
    }

    private async Task<StepOutcome> CompressAsync(StepContext c, CancellationToken ct)
    {
        var v = RequireCurrent(c, out var phys);
        var outV = v + ".zip";
        var outP = c.Vfs.ToPhysical(c.Org, outV);
        var tmp = outP + ".gecit-tmp";
        await using (var o = File.Create(tmp))
        using (var zip = new ZipArchive(o, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry(Path.GetFileName(phys), CompressionLevel.Optimal);
            await using var es = entry.Open();
            await using var i = File.OpenRead(phys);
            await i.CopyToAsync(es, ct);
        }
        File.Move(tmp, outP, true);
        if (c.Bool("deleteInput", true)) File.Delete(phys);
        return new StepOutcome(StepState.Succeeded, "ZIP", outV, await FileHash.Sha256Async(outP, ct), true, outV);
    }

    private async Task<StepOutcome> ExtractAsync(StepContext c, CancellationToken ct)
    {
        var v = RequireCurrent(c, out var phys);
        var targetV = VirtualFileSystem.Normalize(c.Template(c.Str("targetFolder") ?? (v.EndsWith(".zip") ? v[..^4] : v + ".d")));
        var targetP = c.Vfs.ToPhysical(c.Org, targetV);
        var maxEntries = c.Int("maxEntries", 1000);
        var maxTotal = c.Long("maxTotalBytes", 10L * 1024 * 1024 * 1024);
        using var zip = ZipFile.OpenRead(phys);
        if (zip.Entries.Count > maxEntries) return new StepOutcome(StepState.Failed, $"Arşivde {zip.Entries.Count} giriş var (sınır {maxEntries})");
        long total = 0;
        foreach (var e in zip.Entries) total += e.Length;
        if (total > maxTotal) return new StepOutcome(StepState.Failed, "Açılmış boyut sınırı aşıldı");
        Directory.CreateDirectory(targetP);
        foreach (var e in zip.Entries)
        {
            var dest = Path.GetFullPath(Path.Combine(targetP, e.FullName));
            if (!dest.StartsWith(targetP + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return new StepOutcome(StepState.Failed, $"Zip-slip girişimi reddedildi: {e.FullName}");
            if (e.FullName.EndsWith('/')) { Directory.CreateDirectory(dest); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            await using var es = e.Open();
            await using var o = File.Create(dest);
            await es.CopyToAsync(o, ct);
        }
        return new StepOutcome(StepState.Succeeded, $"{zip.Entries.Count} giriş açıldı", targetV, null, true, targetV);
    }
}
