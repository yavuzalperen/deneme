using System.Security.Cryptography;
using Gecit.Core.Data;
using Gecit.Core.Domain;
using Gecit.Core.Services;
using Gecit.Core.Storage;
using Gecit.Core.Workflow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Gecit.Server.Outbound;

public record OutboundResult(bool Success, Guid TransferId, TransferResult Result, string? Sha256, long Bytes, string? Error);

/// <summary>Read-through stream that hashes everything read from it.</summary>
public sealed class HashingStream(Stream inner) : Stream
{
    private readonly IncrementalHash _h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    public long Count { get; private set; }
    public string Hex() => Convert.ToHexString(_h.GetHashAndReset()).ToLowerInvariant();
    public override int Read(byte[] buffer, int offset, int count) { var n = inner.Read(buffer, offset, count); _h.AppendData(buffer, offset, n); Count += n; return n; }
    public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer, offset, count); _h.AppendData(buffer, offset, count); Count += count; }
    public override bool CanRead => inner.CanRead; public override bool CanSeek => false; public override bool CanWrite => inner.CanWrite;
    public override long Length => inner.Length; public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
}

/// <summary>Bank → partner SFTP client (SSH.NET). Host key is pinned by SHA256 fingerprint; no trust-on-first-use.</summary>
public class OutboundSftpClient(
    IDbContextFactory<GecitDbContext> dbf, VirtualFileSystem vfs, TransferService transfers, WorkflowEngine workflows,
    IDataProtectionProvider dp, ILogger<OutboundSftpClient> log)
{
    public const string ProtectorPurpose = "Gecit.PartnerEndpoint.Password";

    private SftpClient Build(PartnerEndpoint ep, Action<string> onMismatch)
    {
        var methods = new List<AuthenticationMethod>();
        if (!string.IsNullOrEmpty(ep.ProtectedPassword))
            methods.Add(new PasswordAuthenticationMethod(ep.Username, dp.CreateProtector(ProtectorPurpose).Unprotect(ep.ProtectedPassword)));
        if (!string.IsNullOrEmpty(ep.PrivateKeyPath))
            methods.Add(new PrivateKeyAuthenticationMethod(ep.Username, new PrivateKeyFile(ep.PrivateKeyPath)));
        var ci = new Renci.SshNet.ConnectionInfo(ep.Host, ep.Port, ep.Username, methods.ToArray()) { Timeout = TimeSpan.FromSeconds(15) };
        var client = new SftpClient(ci);
        client.HostKeyReceived += (_, e) =>
        {
            var actual = "SHA256:" + e.FingerPrintSHA256;
            e.CanTrust = !string.IsNullOrEmpty(ep.HostKeySha256) && string.Equals(actual, ep.HostKeySha256, StringComparison.Ordinal);
            if (!e.CanTrust) onMismatch(actual);
        };
        return client;
    }

    /// <summary>Reads the remote host key fingerprint without authenticating (for an admin to verify out-of-band and pin).</summary>
    public static async Task<string> ScanHostKeyAsync(string host, int port)
    {
        string? fp = null;
        var ci = new Renci.SshNet.ConnectionInfo(host, port, "gecit-hostkey-scan", new PasswordAuthenticationMethod("gecit-hostkey-scan", "x")) { Timeout = TimeSpan.FromSeconds(10) };
        using var c = new SshClient(ci);
        c.HostKeyReceived += (_, e) => { fp = "SHA256:" + e.FingerPrintSHA256; e.CanTrust = false; };
        try { await Task.Run(() => c.Connect()); } catch (SshConnectionException) { } catch (SshAuthenticationException) { }
        return fp ?? throw new InvalidOperationException("Host key alınamadı");
    }

    public async Task<OutboundResult> PushAsync(Guid endpointId, string localVirtual, string? remoteName, string actor, CancellationToken ct)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var ep = await db.Endpoints.AsNoTracking().FirstAsync(e => e.Id == endpointId, ct);
        var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == ep.OrganizationId, ct);
        var v = VirtualFileSystem.Normalize(localVirtual);
        var phys = vfs.ToPhysical(org, v);
        var remoteDir = ep.RemoteDirectory.TrimEnd('/');
        var remotePath = remoteDir + "/" + (remoteName ?? Path.GetFileName(v));
        var t = await transfers.StartAsync(new Transfer
        {
            OrganizationId = org.Id, OrganizationCode = org.Code, Username = actor, Direction = TransferDirection.Outbound,
            Operation = TransferOperation.Upload, Channel = "sftp-client", Path = v, RemoteHost = $"{ep.Host}:{ep.Port}{remotePath}"
        }, ct);
        string? mismatch = null;
        try
        {
            if (!File.Exists(phys)) throw new FileNotFoundException("Yerel dosya yok", v);
            using var client = Build(ep, fp => mismatch = fp);
            await Task.Run(() => client.Connect(), ct);
            string sha;
            long bytes;
            var part = remotePath + ".gecit-part";
            await using (var hs = new HashingStream(File.OpenRead(phys)))
            {
                await Task.Run(() => client.UploadFile(hs, part, canOverride: true), ct);
                sha = hs.Hex();
                bytes = hs.Count;
            }
            var remoteSize = client.GetAttributes(part).Size;
            if (remoteSize != bytes) throw new IOException($"Uzak boyut {remoteSize} != {bytes}");
            if (ep.VerifyByReadBack)
            {
                using var rb = new HashingStream(Stream.Null);
                await Task.Run(() => client.DownloadFile(part, rb), ct);
                var remoteSha = rb.Hex();
                if (remoteSha != sha) throw new IOException($"Uzak hash uyuşmuyor ({remoteSha} != {sha})");
            }
            if (client.Exists(remotePath)) client.DeleteFile(remotePath);
            client.RenameFile(part, remotePath);
            client.Disconnect();
            await transfers.FinishAsync(t.Id, TransferResult.Success, bytes, sha, null, ct);
            return new OutboundResult(true, t.Id, TransferResult.Success, sha, bytes, null);
        }
        catch (Exception ex) when (mismatch != null || ex is SshConnectionException)
        {
            if (mismatch != null)
            {
                var err = $"Host key uyuşmazlığı: beklenen {ep.HostKeySha256 ?? "(pin yok)"}, gelen {mismatch}. Bağlantı reddedildi.";
                await transfers.FinishAsync(t.Id, TransferResult.HostKeyMismatch, 0, null, err, ct);
                return new OutboundResult(false, t.Id, TransferResult.HostKeyMismatch, null, 0, err);
            }
            await transfers.FinishAsync(t.Id, TransferResult.Failed, 0, null, ex.Message, ct);
            return new OutboundResult(false, t.Id, TransferResult.Failed, null, 0, ex.Message);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Outbound push failed");
            await transfers.FinishAsync(t.Id, TransferResult.Failed, 0, null, ex.Message, ct);
            return new OutboundResult(false, t.Id, TransferResult.Failed, null, 0, ex.Message);
        }
    }

    public async Task<OutboundResult> PullAsync(Guid endpointId, string remoteName, string localFolderVirtual, string actor, CancellationToken ct)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var ep = await db.Endpoints.AsNoTracking().FirstAsync(e => e.Id == endpointId, ct);
        var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == ep.OrganizationId, ct);
        var remotePath = ep.RemoteDirectory.TrimEnd('/') + "/" + remoteName;
        var v = VirtualFileSystem.Normalize(localFolderVirtual.TrimEnd('/') + "/" + Path.GetFileName(remoteName));
        var phys = vfs.ToPhysical(org, v);
        var t = await transfers.StartAsync(new Transfer
        {
            OrganizationId = org.Id, OrganizationCode = org.Code, Username = actor, Direction = TransferDirection.Inbound,
            Operation = TransferOperation.Download, Channel = "sftp-client", Path = v, RemoteHost = $"{ep.Host}:{ep.Port}{remotePath}"
        }, ct);
        string? mismatch = null;
        var staging = vfs.NewStagingFile(t.Id);
        try
        {
            using var client = Build(ep, fp => mismatch = fp);
            await Task.Run(() => client.Connect(), ct);
            string sha; long bytes;
            await using (var hs = new HashingStream(File.Create(staging)))
            {
                await Task.Run(() => client.DownloadFile(remotePath, hs), ct);
                sha = hs.Hex(); bytes = hs.Count;
            }
            var remoteSize = client.GetAttributes(remotePath).Size;
            if (remoteSize != bytes) throw new IOException($"Uzak boyut {remoteSize} != {bytes}");
            client.Disconnect();
            Directory.CreateDirectory(Path.GetDirectoryName(phys)!);
            File.Move(staging, phys, overwrite: true);
            await transfers.FinishAsync(t.Id, TransferResult.Success, bytes, sha, null, ct);
            await workflows.OnUploadCompletedAsync(org.Id, v, sha, ct);
            return new OutboundResult(true, t.Id, TransferResult.Success, sha, bytes, null);
        }
        catch (Exception ex)
        {
            if (File.Exists(staging)) File.Delete(staging);
            var res = mismatch != null ? TransferResult.HostKeyMismatch : TransferResult.Failed;
            var err = mismatch != null ? $"Host key uyuşmazlığı: beklenen {ep.HostKeySha256 ?? "(pin yok)"}, gelen {mismatch}" : ex.Message;
            await transfers.FinishAsync(t.Id, res, 0, null, err, ct);
            return new OutboundResult(false, t.Id, res, null, 0, err);
        }
    }
}
