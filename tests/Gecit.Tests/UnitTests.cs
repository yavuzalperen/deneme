using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gecit.Core;
using Gecit.Core.Domain;
using Gecit.Core.Security;
using Gecit.Core.Services;
using Gecit.Core.Storage;
using Gecit.Core.Workflow;
using Microsoft.Extensions.Options;

namespace Gecit.Tests;

public class PasswordPolicyTests
{
    private static readonly PasswordPolicy P = PasswordPolicyService.SampleProfile();

    [Fact] // UT-PWD
    public void SampleProfileIsMarkedAsSample() =>
        Assert.True(P.IsSample && P.Name.Contains("ORNEK"));

    [Theory] // UT-PWD
    [InlineData("kisa", 4)]
    [InlineData("uzunamasadecekucuk", 3)]
    [InlineData("Uzun-Ama-Rakamsiz!", 1)]
    [InlineData("Gecerli-Parola-2026!", 0)]
    public void Composition(string pw, int expectedErrors) =>
        Assert.Equal(expectedErrors, PasswordPolicyService.ValidateComposition(P, "ali.veli", pw).Count);

    [Fact] // UT-PWD
    public void UsernameIsRejected() =>
        Assert.Contains(PasswordPolicyService.ValidateComposition(P, "ali.veli", "Xx-ali.veli-2026!"), e => e.Contains("kullanıcı adını"));

    [Fact] // UT-PWD history
    public void HistoryBlocksReuse()
    {
        var old = Enumerable.Range(0, 6).Select(i => new PasswordHistory { Hash = PasswordHasher.Hash($"Eski-Parola-{i}!X"), CreatedAt = DateTime.UtcNow.AddDays(-i) }).ToList();
        Assert.True(PasswordPolicyService.IsInHistory(P, "Eski-Parola-0!X", null, old));
        Assert.True(PasswordPolicyService.IsInHistory(P, "Eski-Parola-4!X", null, old));
        Assert.False(PasswordPolicyService.IsInHistory(P, "Eski-Parola-5!X", null, old)); // older than HistoryCount=5
        Assert.True(PasswordPolicyService.IsInHistory(P, "Simdiki-1!X", PasswordHasher.Hash("Simdiki-1!X"), old));
    }

    [Fact] // UT-PWD expiry
    public void Expiry()
    {
        var u = new UserAccount { PasswordChangedAt = DateTime.UtcNow.AddDays(-91) };
        Assert.True(PasswordPolicyService.IsExpired(P, u, DateTime.UtcNow));
        u.PasswordChangedAt = DateTime.UtcNow.AddDays(-10);
        Assert.False(PasswordPolicyService.IsExpired(P, u, DateTime.UtcNow));
    }

    [Fact]
    public void HasherRoundTripAndTempPasswordPassesPolicy()
    {
        var h = PasswordHasher.Hash("Bir-Parola-1!");
        Assert.True(PasswordHasher.Verify("Bir-Parola-1!", h));
        Assert.False(PasswordHasher.Verify("bir-parola-1!", h));
        Assert.DoesNotContain("Bir-Parola", h);
        for (int i = 0; i < 50; i++)
            Assert.Empty(PasswordPolicyService.ValidateComposition(P, "x", PasswordHasher.GenerateTemporaryPassword()));
    }
}

public class SshKeyTests
{
    [Fact]
    public void RejectsEd25519AndBrokenKeys()
    {
        var ed = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIDXwTJ8xH5a4bqz2C6sZ3O2Q4fW0kGQbq4uR+2VZcxkP test";
        Assert.Contains("UnsupportedKeyType", Assert.Throws<NotSupportedException>(() => SshKeyUtil.Parse(ed)).Message);
        Assert.Throws<FormatException>(() => SshKeyUtil.Parse("ssh-rsa bm90LWEta2V5 broken"));
        Assert.Throws<FormatException>(() => SshKeyUtil.Parse("only-one-field"));
    }

    [Fact]
    public void FingerprintMatchesOpenSshFormat()
    {
        // blob = string "ecdsa-sha2-nistp256" ... fingerprint must be SHA256:<base64 no padding>
        var fp = SshKeyUtil.Fingerprint(Encoding.ASCII.GetBytes("abc"));
        Assert.StartsWith("SHA256:", fp);
        Assert.DoesNotContain("=", fp);
        Assert.Equal("SHA256:" + Convert.ToBase64String(SHA256.HashData("abc"u8.ToArray())).TrimEnd('='), fp);
    }
}

public class VfsTests
{
    [Theory] // UT-ACL / isolation
    [InlineData("../../etc/passwd", "/etc/passwd")]
    [InlineData("/a/../../b", "/b")]
    [InlineData("a/./b/", "/a/b")]
    [InlineData("", "/")]
    public void NormalizeNeverEscapesRoot(string input, string expected) => Assert.Equal(expected, VirtualFileSystem.Normalize(input));

    [Fact]
    public void PhysicalPathStaysUnderOrgRoot()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        var vfs = new VirtualFileSystem(Options.Create(new GecitOptions { DataRoot = root }));
        var org = new Organization { RootFolder = "acme" };
        var p = vfs.ToPhysical(org, "/../../beta/secret.txt");
        Assert.StartsWith(Path.Combine(root, "storage", "acme") + Path.DirectorySeparatorChar, p);
        Directory.CreateDirectory(Path.Combine(root, "storage", "beta"));
        File.CreateSymbolicLink(Path.Combine(root, "storage", "acme", "link"), Path.Combine(root, "storage", "beta"));
        Assert.Throws<PathEscapeException>(() => vfs.ToPhysical(org, "/link/x"));
    }

    [Fact] // UT-ACL
    public void LongestPrefixAndUserOverride()
    {
        var u = Guid.NewGuid();
        var rules = new[]
        {
            new FolderPermission { Path = "/", Perms = FolderPerms.List },
            new FolderPermission { Path = "/inbox", Perms = FolderPerms.List | FolderPerms.Write },
            new FolderPermission { Path = "/inbox", UserId = u, Perms = FolderPerms.List | FolderPerms.Read },
        };
        Assert.Equal(FolderPerms.List, PermissionService.Resolve(rules, Guid.NewGuid(), "/other"));
        Assert.Equal(FolderPerms.List | FolderPerms.Write, PermissionService.Resolve(rules, Guid.NewGuid(), "/inbox/a.csv"));
        Assert.Equal(FolderPerms.List | FolderPerms.Read, PermissionService.Resolve(rules, u, "/inbox/a.csv"));
        Assert.Equal(FolderPerms.List, PermissionService.Resolve(rules, u, "/inboxx")); // not a prefix match
    }
}

public class CryptoTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

    [Theory] // UT-WF-ENC
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(65536)]
    [InlineData(200_001)]
    public async Task RoundTrip(int size)
    {
        var data = RandomNumberGenerator.GetBytes(size);
        var enc = new MemoryStream();
        await FileCrypto.EncryptAsync(new MemoryStream(data), enc, "k1", Key, default);
        enc.Position = 0;
        Assert.Equal("k1", await FileCrypto.ReadKeyIdAsync(enc, default));
        var dec = new MemoryStream();
        await FileCrypto.DecryptAsync(enc, dec, Key, default);
        Assert.Equal(data, dec.ToArray());
    }

    [Fact] // UT-WF-ENC tamper + truncation
    public async Task TamperAndTruncationDetected()
    {
        var data = RandomNumberGenerator.GetBytes(150_000);
        var enc = new MemoryStream();
        await FileCrypto.EncryptAsync(new MemoryStream(data), enc, "k1", Key, default);
        var bytes = enc.ToArray();
        var tampered = (byte[])bytes.Clone(); tampered[100] ^= 1;
        await Assert.ThrowsAnyAsync<CryptographicException>(() => Decrypt(tampered));
        var truncated = bytes[..(bytes.Length - (150_000 - 2 * 65536) - 4 - 16)]; // drop final chunk
        await Assert.ThrowsAnyAsync<CryptographicException>(() => Decrypt(truncated));
    }

    private static async Task Decrypt(byte[] b)
    {
        var s = new MemoryStream(b);
        await FileCrypto.ReadKeyIdAsync(s, default);
        await FileCrypto.DecryptAsync(s, new MemoryStream(), Key, default);
    }
}

/// <summary>Workflow actions against a temporary storage root, with a scripted sandbox.</summary>
public class WorkflowActionTests
{
    private sealed class ScriptedScanner(ScanVerdict v) : ISandboxScanner
    {
        public Task<ScanOutcome> ScanAsync(string p, string n, string sha, string c, TimeSpan t, TimeSpan i, CancellationToken ct) =>
            Task.FromResult(new ScanOutcome(v, v.ToString(), null));
    }

    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private readonly Organization _org = new() { RootFolder = "org" };
    private VirtualFileSystem Vfs => new(Options.Create(new GecitOptions { DataRoot = _root }));

    private StepContext Ctx(string action, object config, string current, Delivery? existing = null, WorkflowRun? run = null)
    {
        run ??= new WorkflowRun { CurrentPath = current };
        run.CurrentPath = current;
        return new StepContext
        {
            Run = run, Step = new StepSnapshot(1, action, JsonSerializer.Serialize(config)), Org = _org, Vfs = Vfs,
            Config = JsonDocument.Parse(JsonSerializer.Serialize(config)).RootElement, ExistingDelivery = existing
        };
    }

    private string Put(string v, string content)
    {
        var p = Vfs.ToPhysical(_org, v);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    private WorkflowActions Actions(ScanVerdict v = ScanVerdict.Clean) =>
        new(new ScriptedScanner(v), new GecitOptions { EncryptionKeys = { ["default"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) } });

    [Fact] // UT-WF-COPY
    public async Task CopyKeepsSource()
    {
        var src = Put("/inbox/a.csv", "x");
        var r = await Actions().ExecuteAsync(Ctx("Copy", new { targetFolder = "/archive" }, "/inbox/a.csv"), default);
        Assert.Equal(StepState.Succeeded, r.State);
        Assert.True(File.Exists(src));
        Assert.True(File.Exists(Vfs.ToPhysical(_org, "/archive/a.csv")));
        Assert.False(r.ChangesCurrent);
        Assert.NotNull(r.NewDelivery);
    }

    [Fact] // UT-WF-MOVE
    public async Task MoveRemovesSourceAfterVerification()
    {
        var src = Put("/inbox/a.csv", "x");
        var r = await Actions().ExecuteAsync(Ctx("Move", new { targetFolder = "/processing" }, "/inbox/a.csv"), default);
        Assert.Equal(StepState.Succeeded, r.State);
        Assert.False(File.Exists(src));
        Assert.Equal("/processing/a.csv", r.NewCurrentVirtual);
        Assert.Equal(Convert.ToHexString(SHA256.HashData("x"u8.ToArray())).ToLowerInvariant(), r.Sha256);
    }

    [Fact] // UT-WF-IDEM: ledger entry → no second delivery
    public async Task LedgerPreventsSecondDelivery()
    {
        Put("/inbox/a.csv", "x");
        var dst = Put("/archive/a.csv", "x");
        var before = File.GetLastWriteTimeUtc(dst);
        var r = await Actions().ExecuteAsync(Ctx("Copy", new { targetFolder = "/archive" }, "/inbox/a.csv",
            new Delivery { Sha256 = "whatever", TargetPath = "/archive/a.csv" }), default);
        Assert.Equal(StepState.AlreadyDelivered, r.State);
        Assert.Null(r.NewDelivery);
        Assert.Equal(before, File.GetLastWriteTimeUtc(dst));
    }

    [Fact] // UT-WF-IDEM: crash after write, before ledger → recorded, not rewritten
    public async Task SameContentAtTargetIsRecordedNotRewritten()
    {
        var src = Put("/inbox/a.csv", "x");
        Put("/processing/a.csv", "x");
        var r = await Actions().ExecuteAsync(Ctx("Move", new { targetFolder = "/processing" }, "/inbox/a.csv"), default);
        Assert.Equal(StepState.AlreadyDelivered, r.State);
        Assert.NotNull(r.NewDelivery);
        Assert.False(File.Exists(src)); // move completes the interrupted source removal
    }

    [Fact]
    public async Task ConflictWithDifferentContentFails()
    {
        var src = Put("/inbox/a.csv", "new");
        Put("/processing/a.csv", "old");
        var r = await Actions().ExecuteAsync(Ctx("Move", new { targetFolder = "/processing" }, "/inbox/a.csv"), default);
        Assert.Equal(StepState.Failed, r.State);
        Assert.True(File.Exists(src)); // source never deleted on failure
        Assert.Equal("old", File.ReadAllText(Vfs.ToPhysical(_org, "/processing/a.csv")));
    }

    [Theory] // R-WF-13 fail-closed
    [InlineData(ScanVerdict.Unavailable, StepState.Blocked)]
    [InlineData(ScanVerdict.IntegrityMismatch, StepState.Blocked)]
    [InlineData(ScanVerdict.Malicious, StepState.Failed)]
    [InlineData(ScanVerdict.Clean, StepState.Succeeded)]
    public async Task ScanVerdicts(ScanVerdict v, StepState expected)
    {
        Put("/inbox/a.csv", "x");
        var r = await Actions(v).ExecuteAsync(Ctx("SandboxScan", new { }, "/inbox/a.csv"), default);
        Assert.Equal(expected, r.State);
    }

    [Fact] // UT-WF-ZIP
    public async Task CompressExtractAndZipSlip()
    {
        Put("/in/r.txt", "rapor");
        var a = Actions();
        var c = await a.ExecuteAsync(Ctx("Compress", new { deleteInput = false }, "/in/r.txt"), default);
        Assert.Equal("/in/r.txt.zip", c.NewCurrentVirtual);
        var e = await a.ExecuteAsync(Ctx("Extract", new { targetFolder = "/out" }, "/in/r.txt.zip"), default);
        Assert.Equal(StepState.Succeeded, e.State);
        Assert.Equal("rapor", File.ReadAllText(Vfs.ToPhysical(_org, "/out/r.txt")));

        var evil = Vfs.ToPhysical(_org, "/in/evil.zip");
        using (var z = ZipFile.Open(evil, ZipArchiveMode.Create)) using (var w = new StreamWriter(z.CreateEntry("../../escape.txt").Open())) w.Write("x");
        var bad = await a.ExecuteAsync(Ctx("Extract", new { targetFolder = "/out2" }, "/in/evil.zip"), default);
        Assert.Equal(StepState.Failed, bad.State);
        Assert.Contains("Zip-slip", bad.Message);
    }

    [Fact] // UT-WF-ENC via actions
    public async Task EncryptThenDecrypt()
    {
        Put("/in/m.csv", "gizli");
        var a = Actions();
        var run = new WorkflowRun();
        var e = await a.ExecuteAsync(Ctx("Encrypt", new { keyId = "default" }, "/in/m.csv", run: run), default);
        Assert.Equal("/in/m.csv.genc", e.NewCurrentVirtual);
        Assert.False(File.Exists(Vfs.ToPhysical(_org, "/in/m.csv")));
        var d = await a.ExecuteAsync(Ctx("Decrypt", new { }, "/in/m.csv.genc", run: run), default);
        Assert.Equal("gizli", File.ReadAllText(Vfs.ToPhysical(_org, d.NewCurrentVirtual!)));
    }

    [Fact] // UT-WF-DEL / UT-WF-MKDIR
    public async Task DeleteAndCreateFolder()
    {
        var a = Actions();
        var run = new WorkflowRun { CreatedAt = new DateTime(2026, 11, 27) };
        var m = await a.ExecuteAsync(Ctx("CreateFolder", new { path = "/arsiv/{yyyy}/{MM}" }, "/x", run: run), default);
        Assert.True(Directory.Exists(Vfs.ToPhysical(_org, "/arsiv/2026/11")));
        var p = Put("/in/d.csv", "x");
        var d = await a.ExecuteAsync(Ctx("Delete", new { }, "/in/d.csv"), default);
        Assert.False(File.Exists(p));
        Assert.True(d.ChangesCurrent && d.NewCurrentVirtual == null);
        var root = await a.ExecuteAsync(Ctx("Delete", new { path = "/" }, "/in/d.csv"), default);
        Assert.Equal(StepState.Failed, root.State);
    }
}

public class SandboxContractTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(f(r));
    }

    private static async Task<ScanOutcome> Scan(Func<HttpRequestMessage, HttpResponseMessage> f, string sha)
    {
        var file = Path.GetTempFileName();
        await File.WriteAllTextAsync(file, "data");
        var s = new HttpSandboxScanner(new HttpClient(new Handler(f)), Options.Create(new GecitOptions()));
        return await s.ScanAsync(file, "f", sha, "c", TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(50), default);
    }

    private static HttpResponseMessage Json(object o, HttpStatusCode c = HttpStatusCode.OK) =>
        new(c) { Content = new StringContent(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json") };

    [Fact]
    public async Task PendingThenClean() =>
        Assert.Equal(ScanVerdict.Clean, (await Scan(r => r.Method == HttpMethod.Post
            ? Json(new { scanId = "1", status = "pending" }, HttpStatusCode.Accepted)
            : Json(new { scanId = "1", status = "clean", sha256 = "abc" }), "abc")).Verdict);

    [Fact]
    public async Task ServerErrorIsUnavailable() =>
        Assert.Equal(ScanVerdict.Unavailable, (await Scan(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable), "abc")).Verdict);

    [Fact]
    public async Task GarbageIsUnavailable() =>
        Assert.Equal(ScanVerdict.Unavailable, (await Scan(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") }, "abc")).Verdict);

    [Fact]
    public async Task PendingForeverTimesOut() =>
        Assert.Equal(ScanVerdict.Unavailable, (await Scan(_ => Json(new { scanId = "1", status = "pending" }), "abc")).Verdict);

    [Fact]
    public async Task CleanWithOtherHashIsNotClean() =>
        Assert.Equal(ScanVerdict.IntegrityMismatch, (await Scan(_ => Json(new { scanId = "1", status = "clean", sha256 = "zzz" }), "abc")).Verdict);
}

public class CloserContractTests
{
    [Fact]
    public void CompletedRequiresEverySubjectVerified()
    {
        var req = new List<ClosureSubject> { new("a", "human"), new("b", "service") };
        var ok = new ClosureResponse(Guid.NewGuid(), "completed", [new("a", true, true, 1), new("b", true, true, 0)], DateTime.UtcNow, null);
        var partial = ok with { Subjects = [new("a", true, true, 1), new("b", true, false, 1)] };
        var missing = ok with { Subjects = [new("a", true, true, 1)] };
        var pending = ok with { Status = "pending" };
        Assert.True(ok.IsVerifiedComplete(req));
        Assert.False(partial.IsVerifiedComplete(req));
        Assert.False(missing.IsVerifiedComplete(req));
        Assert.False(pending.IsVerifiedComplete(req));
    }

    [Fact]
    public void HmacSignatureIsStable() =>
        Assert.Equal(LegacyCloserClient.Sign("s", "1", "{}"), LegacyCloserClient.Sign("s", "1", "{}"));
}
