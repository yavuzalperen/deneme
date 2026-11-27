using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Gecit.Core.Domain;
using Gecit.Core.Services;
using Gecit.Core.Storage;
using Gecit.Core.Workflow;

namespace Gecit.Server.Sftp;

/// <summary>
/// SFTP protocol version 3 (draft-ietf-secsh-filexfer-02) over an SSH channel stream.
/// Every file operation passes the cutover/password gate and folder permissions. Uploads are staged and only
/// committed on SSH_FXP_CLOSE; an interrupted upload never becomes visible.
/// </summary>
public sealed class SftpSubsystem(
    SshConnectionState conn, VirtualFileSystem vfs, PermissionService perms, CutoverService cutover,
    TransferService transfers, WorkflowEngine workflows, AuditService audit, ILogger<SftpSubsystem> log)
{
    private const byte INIT = 1, VERSION = 2, OPEN = 3, CLOSE = 4, READ = 5, WRITE = 6, LSTAT = 7, FSTAT = 8, SETSTAT = 9, FSETSTAT = 10,
        OPENDIR = 11, READDIR = 12, REMOVE = 13, MKDIR = 14, RMDIR = 15, REALPATH = 16, STAT = 17, RENAME = 18, READLINK = 19, SYMLINK = 20,
        STATUS = 101, HANDLE = 102, DATA = 103, NAME = 104, ATTRS = 105, EXTENDED = 200;
    private const uint OK = 0, EOF = 1, NO_SUCH_FILE = 2, PERMISSION_DENIED = 3, FAILURE = 4, BAD_MESSAGE = 5, OP_UNSUPPORTED = 8;
    private const uint PF_READ = 1, PF_WRITE = 2, PF_APPEND = 4, PF_CREAT = 8, PF_TRUNC = 0x10, PF_EXCL = 0x20;
    private const uint ATTR_SIZE = 1, ATTR_PERMISSIONS = 4, ATTR_ACMODTIME = 8;
    private const int MaxPacket = 256 * 1024;

    private abstract class Handle { }
    private sealed class FileHandle : Handle
    {
        public required FileStream Stream; public required Guid TransferId; public required bool Write; public required string Virtual;
        public string? StagingPath; public string? FinalPath; public long NextOffset; public bool OutOfOrder; public long Bytes;
        public IncrementalHash Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    }
    private sealed class DirHandle : Handle { public required Queue<FileSystemInfo> Entries; }

    private readonly Dictionary<string, Handle> _handles = new();
    private int _handleSeq;
    private DateTime _gateAllowedUntil = DateTime.MinValue;
    private Stream _out = Stream.Null;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private UserAccount User => conn.User!;
    private Organization Org => conn.Org!;

    public async Task RunAsync(Stream s, CancellationToken ct)
    {
        _out = s;
        var lenBuf = new byte[4];
        while (true)
        {
            try { await s.ReadExactlyAsync(lenBuf, ct); }
            catch (EndOfStreamException) { return; }
            var len = BinaryPrimitives.ReadInt32BigEndian(lenBuf);
            if (len <= 0 || len > MaxPacket) { log.LogWarning("Bad SFTP packet length {Len}", len); return; }
            var body = new byte[len];
            await s.ReadExactlyAsync(body, ct);
            await DispatchAsync(new Reader(body), ct);
        }
    }

    private async Task DispatchAsync(Reader r, CancellationToken ct)
    {
        var type = r.Byte();
        if (type == INIT)
        {
            var w = new Writer(VERSION); w.U32(3);
            await SendAsync(w);
            return;
        }
        var id = r.U32();
        try
        {
            switch (type)
            {
                case REALPATH: await RealPathAsync(id, r.Str()); break;
                case STAT: case LSTAT: await StatAsync(id, r.Str(), ct); break;
                case FSTAT: await FStatAsync(id, r.Str()); break;
                case OPEN: await OpenAsync(id, r.Str(), r.U32(), ct); break;
                case CLOSE: await CloseAsync(id, r.Str(), ct); break;
                case READ: await ReadAsync(id, r.Str(), r.U64(), r.U32(), ct); break;
                case WRITE: await WriteAsync(id, r.Str(), r.U64(), r.Bytes(), ct); break;
                case OPENDIR: await OpenDirAsync(id, r.Str(), ct); break;
                case READDIR: await ReadDirAsync(id, r.Str()); break;
                case REMOVE: await RemoveAsync(id, r.Str(), ct); break;
                case MKDIR: await MkDirAsync(id, r.Str(), ct); break;
                case RMDIR: await RmDirAsync(id, r.Str(), ct); break;
                case RENAME: await RenameAsync(id, r.Str(), r.Str(), ct); break;
                case SETSTAT: case FSETSTAT: await StatusAsync(id, OK, "ok"); break; // attributes are managed by the server
                case READLINK: case SYMLINK: case EXTENDED: await StatusAsync(id, OP_UNSUPPORTED, "Desteklenmiyor"); break;
                default: await StatusAsync(id, OP_UNSUPPORTED, "Desteklenmiyor"); break;
            }
        }
        catch (PathEscapeException ex) { await StatusAsync(id, PERMISSION_DENIED, ex.Message); }
        catch (FileNotFoundException) { await StatusAsync(id, NO_SUCH_FILE, "Bulunamadı"); }
        catch (DirectoryNotFoundException) { await StatusAsync(id, NO_SUCH_FILE, "Bulunamadı"); }
        catch (UnauthorizedAccessException) { await StatusAsync(id, PERMISSION_DENIED, "Erişim reddedildi"); }
        catch (IOException ex) { await StatusAsync(id, FAILURE, ex.Message); }
    }

    // ---------------- gate ----------------

    /// <summary>Returns null when allowed; otherwise the denial message. Cutover pending → waits up to GateWaitSeconds.</summary>
    private async Task<string?> GateAsync(string op, string path, CancellationToken ct)
    {
        if (DateTime.UtcNow < _gateAllowedUntil) return null;
        var d = await cutover.CheckFileAccessAsync(User.Id, ct);
        if (d == GateDecision.Allowed) { _gateAllowedUntil = DateTime.UtcNow.AddSeconds(5); return null; }
        var msg = d switch
        {
            GateDecision.PasswordChangeRequired => "Parola degisimi gerekli: ssh -p <port> " + User.Username + "@<sunucu> passwd veya web portal",
            GateDecision.CutoverPending => "Eski sistem erisimi kapatilmadan yeni sistemde dosya erisimi acilmaz (gecis beklemede)",
            _ => "Hesap devre disi"
        };
        await audit.WriteAsync(new AuditEntry(AuditTypes.AccessDenied, Org.Id, User.Id, User.Username, conn.Channel, conn.RemoteIp, conn.SessionId,
            new { op, path, reason = d.ToString() }), ct);
        return msg;
    }

    private async Task<bool> RequireAsync(uint id, string op, string vpath, FolderPerms needed, CancellationToken ct)
    {
        var gate = await GateAsync(op, vpath, ct);
        if (gate != null) { await StatusAsync(id, PERMISSION_DENIED, gate); return false; }
        var p = await perms.GetAsync(User, vpath, ct);
        if ((p & needed) != needed)
        {
            await audit.WriteAsync(new AuditEntry(AuditTypes.AccessDenied, Org.Id, User.Id, User.Username, conn.Channel, conn.RemoteIp, conn.SessionId,
                new { op, path = vpath, reason = "FolderPermission", needed = needed.ToString(), granted = p.ToString() }), ct);
            // Do not reveal existence of paths the user cannot list
            await StatusAsync(id, p == FolderPerms.None ? NO_SUCH_FILE : PERMISSION_DENIED, "Yetki yok");
            return false;
        }
        return true;
    }

    private static string Parent(string v) => VirtualFileSystem.Normalize(v == "/" ? "/" : v[..Math.Max(1, v.LastIndexOf('/'))]);

    // ---------------- handlers ----------------

    private async Task RealPathAsync(uint id, string path)
    {
        var v = VirtualFileSystem.Normalize(path);
        var w = new Writer(NAME); w.U32(id); w.U32(1); w.Str(v); w.Str(v); w.U32(0);
        await SendAsync(w);
    }

    private async Task StatAsync(uint id, string path, CancellationToken ct)
    {
        var v = VirtualFileSystem.Normalize(path);
        var gate = await GateAsync("stat", v, ct);
        if (gate != null) { await StatusAsync(id, PERMISSION_DENIED, gate); return; }
        var p = await perms.GetAsync(User, v, ct);
        var parentPerms = v == "/" ? p : await perms.GetAsync(User, Parent(v), ct);
        if (p == FolderPerms.None && parentPerms == FolderPerms.None && v != "/") { await StatusAsync(id, NO_SUCH_FILE, "Bulunamadı"); return; }
        var phys = vfs.ToPhysical(Org, v);
        FileSystemInfo? fi = File.Exists(phys) ? new FileInfo(phys) : Directory.Exists(phys) ? new DirectoryInfo(phys) : null;
        if (fi == null) { await StatusAsync(id, NO_SUCH_FILE, "Bulunamadı"); return; }
        var w = new Writer(ATTRS); w.U32(id); WriteAttrs(w, fi);
        await SendAsync(w);
    }

    private async Task FStatAsync(uint id, string handle)
    {
        if (!_handles.TryGetValue(handle, out var h) || h is not FileHandle fh) { await StatusAsync(id, FAILURE, "Geçersiz handle"); return; }
        var w = new Writer(ATTRS); w.U32(id);
        w.U32(ATTR_SIZE | ATTR_PERMISSIONS); w.U64((ulong)fh.Stream.Length); w.U32(0x8000 | 0x1A4);
        await SendAsync(w);
    }

    private async Task OpenAsync(uint id, string path, uint pflags, CancellationToken ct)
    {
        var v = VirtualFileSystem.Normalize(path);
        if (v == "/") { await StatusAsync(id, FAILURE, "Klasör açılamaz"); return; }
        var phys = vfs.ToPhysical(Org, v);
        if ((pflags & PF_WRITE) != 0)
        {
            if ((pflags & PF_APPEND) != 0) { await StatusAsync(id, OP_UNSUPPORTED, "Ekleme kipi desteklenmiyor"); return; }
            if (!await RequireAsync(id, "upload", v, FolderPerms.Write, ct)) return;
            if (!Directory.Exists(Path.GetDirectoryName(phys))) { await StatusAsync(id, NO_SUCH_FILE, "Hedef klasör yok"); return; }
            if (Directory.Exists(phys)) { await StatusAsync(id, FAILURE, "Hedef bir klasör"); return; }
            if ((pflags & PF_EXCL) != 0 && File.Exists(phys)) { await StatusAsync(id, FAILURE, "Dosya mevcut"); return; }
            var t = await transfers.StartAsync(new Transfer
            {
                SessionId = conn.SessionId, OrganizationId = Org.Id, OrganizationCode = Org.Code, UserId = User.Id, Username = User.Username,
                Direction = TransferDirection.Inbound, Operation = TransferOperation.Upload, Channel = "sftp-server", Path = v, SourceIp = conn.RemoteIp
            }, ct);
            var staging = vfs.NewStagingFile(t.Id);
            var fs = new FileStream(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16);
            await SendHandleAsync(id, new FileHandle { Stream = fs, TransferId = t.Id, Write = true, Virtual = v, StagingPath = staging, FinalPath = phys });
        }
        else
        {
            if (!await RequireAsync(id, "download", v, FolderPerms.Read, ct)) return;
            if (!File.Exists(phys)) { await StatusAsync(id, NO_SUCH_FILE, "Bulunamadı"); return; }
            var t = await transfers.StartAsync(new Transfer
            {
                SessionId = conn.SessionId, OrganizationId = Org.Id, OrganizationCode = Org.Code, UserId = User.Id, Username = User.Username,
                Direction = TransferDirection.Outbound, Operation = TransferOperation.Download, Channel = "sftp-server", Path = v, SourceIp = conn.RemoteIp
            }, ct);
            var fs = new FileStream(phys, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            await SendHandleAsync(id, new FileHandle { Stream = fs, TransferId = t.Id, Write = false, Virtual = v });
        }
    }

    private async Task WriteAsync(uint id, string handle, ulong offset, byte[] data, CancellationToken ct)
    {
        if (!_handles.TryGetValue(handle, out var h) || h is not FileHandle { Write: true } fh) { await StatusAsync(id, FAILURE, "Geçersiz handle"); return; }
        if ((long)offset != fh.NextOffset) fh.OutOfOrder = true;
        else fh.Hash.AppendData(data);
        fh.Stream.Position = (long)offset;
        await fh.Stream.WriteAsync(data, ct);
        fh.NextOffset = Math.Max(fh.NextOffset, (long)offset + data.Length);
        fh.Bytes += data.Length;
        await StatusAsync(id, OK, "");
    }

    private async Task ReadAsync(uint id, string handle, ulong offset, uint len, CancellationToken ct)
    {
        if (!_handles.TryGetValue(handle, out var h) || h is not FileHandle { Write: false } fh) { await StatusAsync(id, FAILURE, "Geçersiz handle"); return; }
        len = Math.Min(len, 64 * 1024);
        if ((long)offset >= fh.Stream.Length) { await StatusAsync(id, EOF, "EOF"); return; }
        fh.Stream.Position = (long)offset;
        var buf = new byte[len];
        var n = await fh.Stream.ReadAsync(buf.AsMemory(0, (int)len), ct);
        if ((long)offset == fh.NextOffset) { fh.Hash.AppendData(buf, 0, n); fh.NextOffset += n; }
        else fh.OutOfOrder = true;
        fh.Bytes += n;
        var w = new Writer(DATA); w.U32(id); w.Bytes(buf.AsSpan(0, n));
        await SendAsync(w);
    }

    private async Task CloseAsync(uint id, string handle, CancellationToken ct)
    {
        if (!_handles.Remove(handle, out var h)) { await StatusAsync(id, FAILURE, "Geçersiz handle"); return; }
        if (h is DirHandle) { await StatusAsync(id, OK, ""); return; }
        var fh = (FileHandle)h;
        if (!fh.Write)
        {
            var complete = !fh.OutOfOrder && fh.NextOffset == fh.Stream.Length;
            var sha = complete ? Convert.ToHexString(fh.Hash.GetHashAndReset()).ToLowerInvariant() : null;
            var size = fh.Stream.Length;
            await fh.Stream.DisposeAsync();
            await transfers.FinishAsync(fh.TransferId, complete ? TransferResult.Success : TransferResult.Incomplete, complete ? size : fh.Bytes, sha,
                complete ? null : "Dosyanın tamamı okunmadı", ct);
            await StatusAsync(id, OK, "");
            return;
        }
        // Commit upload: fsync, final hash, atomic move into place, then workflow trigger.
        await fh.Stream.FlushAsync(ct);
        fh.Stream.Flush(true);
        string sha256;
        if (fh.OutOfOrder)
        {
            fh.Stream.Position = 0;
            sha256 = Convert.ToHexString(await SHA256.HashDataAsync(fh.Stream, ct)).ToLowerInvariant();
        }
        else sha256 = Convert.ToHexString(fh.Hash.GetHashAndReset()).ToLowerInvariant();
        var length = fh.Stream.Length;
        await fh.Stream.DisposeAsync();
        File.Move(fh.StagingPath!, fh.FinalPath!, overwrite: true);
        await transfers.FinishAsync(fh.TransferId, TransferResult.Success, length, sha256, null, ct);
        await StatusAsync(id, OK, "");
        try { await workflows.OnUploadCompletedAsync(Org.Id, fh.Virtual, sha256, ct); }
        catch (Exception ex) { log.LogError(ex, "Workflow trigger failed for {Path}", fh.Virtual); }
    }

    /// <summary>Called when the channel ends: open uploads are discarded (never committed) and recorded as Incomplete.</summary>
    public async Task AbortOpenHandlesAsync()
    {
        foreach (var h in _handles.Values.OfType<FileHandle>())
        {
            try
            {
                await h.Stream.DisposeAsync();
                if (h.Write && h.StagingPath != null && File.Exists(h.StagingPath)) File.Delete(h.StagingPath);
                await transfers.FinishAsync(h.TransferId, TransferResult.Incomplete, h.Bytes, null,
                    h.Write ? "Bağlantı yükleme tamamlanmadan kapandı; dosya teslim edilmedi" : "Bağlantı indirme tamamlanmadan kapandı");
            }
            catch (Exception ex) { log.LogError(ex, "Abort handle cleanup failed"); }
        }
        _handles.Clear();
    }

    private async Task OpenDirAsync(uint id, string path, CancellationToken ct)
    {
        var v = VirtualFileSystem.Normalize(path);
        if (!await RequireAsync(id, "list", v, FolderPerms.List, ct)) return;
        var phys = vfs.ToPhysical(Org, v);
        if (!Directory.Exists(phys)) { await StatusAsync(id, NO_SUCH_FILE, "Bulunamadı"); return; }
        var entries = new DirectoryInfo(phys).EnumerateFileSystemInfos()
            .Where(e => !e.Name.StartsWith(".gecit-") && !e.Attributes.HasFlag(FileAttributes.ReparsePoint)).OrderBy(e => e.Name).ToList();
        await SendHandleAsync(id, new DirHandle { Entries = new Queue<FileSystemInfo>(entries) });
    }

    private async Task ReadDirAsync(uint id, string handle)
    {
        if (!_handles.TryGetValue(handle, out var h) || h is not DirHandle dh) { await StatusAsync(id, FAILURE, "Geçersiz handle"); return; }
        if (dh.Entries.Count == 0) { await StatusAsync(id, EOF, "EOF"); return; }
        var batch = new List<FileSystemInfo>();
        while (batch.Count < 100 && dh.Entries.Count > 0) batch.Add(dh.Entries.Dequeue());
        var w = new Writer(NAME); w.U32(id); w.U32((uint)batch.Count);
        foreach (var e in batch) { w.Str(e.Name); w.Str(LongName(e)); WriteAttrs(w, e); }
        await SendAsync(w);
    }

    private async Task RemoveAsync(uint id, string path, CancellationToken ct)
    {
        var v = VirtualFileSystem.Normalize(path);
        if (!await RequireAsync(id, "remove", v, FolderPerms.Delete, ct)) return;
        var phys = vfs.ToPhysical(Org, v);
        if (!File.Exists(phys)) { await StatusAsync(id, NO_SUCH_FILE, "Bulunamadı"); return; }
        File.Delete(phys);
        await audit.WriteAsync(new AuditEntry(AuditTypes.Delete, Org.Id, User.Id, User.Username, conn.Channel, conn.RemoteIp, conn.SessionId, new { path = v }), ct);
        await StatusAsync(id, OK, "");
    }

    private async Task MkDirAsync(uint id, string path, CancellationToken ct)
    {
        var v = VirtualFileSystem.Normalize(path);
        if (!await RequireAsync(id, "mkdir", v, FolderPerms.MkDir, ct)) return;
        var phys = vfs.ToPhysical(Org, v);
        if (Directory.Exists(phys) || File.Exists(phys)) { await StatusAsync(id, FAILURE, "Mevcut"); return; }
        Directory.CreateDirectory(phys);
        await audit.WriteAsync(new AuditEntry(AuditTypes.MkDir, Org.Id, User.Id, User.Username, conn.Channel, conn.RemoteIp, conn.SessionId, new { path = v }), ct);
        await StatusAsync(id, OK, "");
    }

    private async Task RmDirAsync(uint id, string path, CancellationToken ct)
    {
        var v = VirtualFileSystem.Normalize(path);
        if (v == "/") { await StatusAsync(id, PERMISSION_DENIED, "Kök silinemez"); return; }
        if (!await RequireAsync(id, "rmdir", v, FolderPerms.Delete, ct)) return;
        var phys = vfs.ToPhysical(Org, v);
        if (!Directory.Exists(phys)) { await StatusAsync(id, NO_SUCH_FILE, "Bulunamadı"); return; }
        Directory.Delete(phys, recursive: false);
        await StatusAsync(id, OK, "");
    }

    private async Task RenameAsync(uint id, string from, string to, CancellationToken ct)
    {
        var vf = VirtualFileSystem.Normalize(from);
        var vt = VirtualFileSystem.Normalize(to);
        if (!await RequireAsync(id, "rename", vf, FolderPerms.Rename, ct)) return;
        if (!await RequireAsync(id, "rename", vt, FolderPerms.Write, ct)) return;
        var pf = vfs.ToPhysical(Org, vf);
        var pt = vfs.ToPhysical(Org, vt);
        if (File.Exists(pt) || Directory.Exists(pt)) { await StatusAsync(id, FAILURE, "Hedef mevcut"); return; }
        if (File.Exists(pf)) File.Move(pf, pt);
        else if (Directory.Exists(pf)) Directory.Move(pf, pt);
        else { await StatusAsync(id, NO_SUCH_FILE, "Bulunamadı"); return; }
        await audit.WriteAsync(new AuditEntry(AuditTypes.Rename, Org.Id, User.Id, User.Username, conn.Channel, conn.RemoteIp, conn.SessionId, new { from = vf, to = vt }), ct);
        await StatusAsync(id, OK, "");
    }

    // ---------------- encoding ----------------

    private async Task SendHandleAsync(uint id, Handle h)
    {
        var key = (++_handleSeq).ToString("x8");
        _handles[key] = h;
        var w = new Writer(HANDLE); w.U32(id); w.Str(key);
        await SendAsync(w);
    }

    private async Task StatusAsync(uint id, uint code, string message)
    {
        var w = new Writer(STATUS); w.U32(id); w.U32(code); w.Str(message); w.Str("tr");
        await SendAsync(w);
    }

    private async Task SendAsync(Writer w)
    {
        var payload = w.ToArray();
        await _writeLock.WaitAsync();
        try { await _out.WriteAsync(payload); await _out.FlushAsync(); }
        finally { _writeLock.Release(); }
    }

    private static void WriteAttrs(Writer w, FileSystemInfo fi)
    {
        var isDir = fi is DirectoryInfo;
        w.U32(ATTR_SIZE | ATTR_PERMISSIONS | ATTR_ACMODTIME);
        w.U64(isDir ? 0 : (ulong)((FileInfo)fi).Length);
        w.U32(isDir ? 0x4000u | 0x1EDu : 0x8000u | 0x1A4u);
        var t = (uint)new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds();
        w.U32(t); w.U32(t);
    }

    private static string LongName(FileSystemInfo e)
    {
        var isDir = e is DirectoryInfo;
        var size = isDir ? 0 : ((FileInfo)e).Length;
        return $"{(isDir ? "drwxr-xr-x" : "-rw-r--r--")} 1 gecit gecit {size,12} {e.LastWriteTimeUtc:MMM dd HH:mm} {e.Name}";
    }

    private sealed class Reader(byte[] b)
    {
        private int _o;
        public byte Byte() => b[_o++];
        public uint U32() { var v = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(_o)); _o += 4; return v; }
        public ulong U64() { var v = BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(_o)); _o += 8; return v; }
        public byte[] Bytes() { var n = (int)U32(); if (n < 0 || _o + n > b.Length) throw new IOException("Bad SFTP string"); var r = b.AsSpan(_o, n).ToArray(); _o += n; return r; }
        public string Str() => Encoding.UTF8.GetString(Bytes());
    }

    private sealed class Writer
    {
        private readonly MemoryStream _ms = new();
        public Writer(byte type) { _ms.Write(new byte[4]); _ms.WriteByte(type); }
        public void U32(uint v) { Span<byte> s = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(s, v); _ms.Write(s); }
        public void U64(ulong v) { Span<byte> s = stackalloc byte[8]; BinaryPrimitives.WriteUInt64BigEndian(s, v); _ms.Write(s); }
        public void Str(string s) => Bytes(Encoding.UTF8.GetBytes(s));
        public void Bytes(ReadOnlySpan<byte> b) { U32((uint)b.Length); _ms.Write(b); }
        public byte[] ToArray()
        {
            var a = _ms.ToArray();
            BinaryPrimitives.WriteInt32BigEndian(a, a.Length - 4);
            return a;
        }
    }
}
