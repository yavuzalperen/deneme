using Gecit.Core.Data;
using Gecit.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Gecit.Core.Services;

public class TransferService(IDbContextFactory<GecitDbContext> dbf, AuditService audit)
{
    public async Task<Transfer> StartAsync(Transfer t, CancellationToken ct = default)
    {
        t.FileName = Path.GetFileName(t.Path);
        t.Result = TransferResult.InProgress;
        await using var db = await dbf.CreateDbContextAsync(ct);
        db.Transfers.Add(t);
        await db.SaveChangesAsync(ct);
        return t;
    }

    public async Task FinishAsync(Guid id, TransferResult result, long bytes, string? sha256, string? error = null, CancellationToken ct = default)
    {
        await using var db = await dbf.CreateDbContextAsync(ct);
        var t = await db.Transfers.FirstAsync(x => x.Id == id, ct);
        t.Result = result; t.Bytes = bytes; t.Sha256 = sha256; t.Error = error; t.EndedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        var type = result switch
        {
            TransferResult.Success when t.Operation == TransferOperation.Upload => AuditTypes.Upload,
            TransferResult.Success => AuditTypes.Download,
            TransferResult.Incomplete when t.Operation == TransferOperation.Upload => AuditTypes.UploadIncomplete,
            TransferResult.HostKeyMismatch => AuditTypes.HostKeyMismatch,
            _ => "Transfer" + result
        };
        await audit.WriteAsync(new AuditEntry(type, t.OrganizationId, t.UserId, t.Username, t.Channel, t.SourceIp, t.SessionId,
            new { transferId = t.Id, path = t.Path, direction = t.Direction.ToString(), bytes, sha256, remote = t.RemoteHost, error }), ct);
    }
}
