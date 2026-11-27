using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Gecit.Core.Data;
using Gecit.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Gecit.Core.Services;

public static class AuditTypes
{
    public const string LoginSuccess = "LoginSuccess";
    public const string LoginFailure = "LoginFailure";
    public const string AccountLocked = "AccountLocked";
    public const string PasswordChanged = "PasswordChanged";
    public const string TempPasswordIssued = "TempPasswordIssued";
    public const string Upload = "Upload";
    public const string Download = "Download";
    public const string UploadIncomplete = "UploadIncomplete";
    public const string Delete = "Delete";
    public const string Rename = "Rename";
    public const string MkDir = "MkDir";
    public const string AccessDenied = "AccessDenied";
    public const string CutoverTriggered = "CutoverTriggered";
    public const string CutoverCompleted = "CutoverCompleted";
    public const string CutoverAttemptFailed = "CutoverAttemptFailed";
    public const string CutoverStalled = "CutoverStalled";
    public const string HostKeyMismatch = "HostKeyMismatch";
    public const string WorkflowStep = "WorkflowStep";
    public const string AdminChange = "AdminChange";
    public const string ServiceAccountActivated = "ServiceAccountActivated";
}

public record AuditEntry(
    string Type, Guid? OrganizationId = null, Guid? UserId = null, string? Username = null,
    string? Channel = null, string? SourceIp = null, Guid? SessionId = null, object? Detail = null);

/// <summary>Writes audit events to SQL, a JSON-lines file and (optionally) RFC 5424 syslog for SIEM.</summary>
public class AuditService(IDbContextFactory<GecitDbContext> dbf, IOptions<GecitOptions> opt, ILogger<AuditService> log)
{
    private static readonly object FileLock = new();
    private readonly UdpClient? _udp = string.IsNullOrEmpty(opt.Value.Syslog.Host) ? null : new UdpClient();

    public static int? FileOrbisType(string type) => type switch
    {
        AuditTypes.Upload => 3,   // numeric SIEM event code: 3 = upload
        AuditTypes.Download => 1, // numeric SIEM event code: 1 = download
        _ => null
    };

    public async Task WriteAsync(AuditEntry e, CancellationToken ct = default)
    {
        var detail = e.Detail is null ? null : e.Detail as string ?? JsonSerializer.Serialize(e.Detail);
        if (detail is { Length: > 4000 }) detail = detail[..4000];
        var ev = new AuditEvent
        {
            Type = e.Type, FoType = FileOrbisType(e.Type), OrganizationId = e.OrganizationId, UserId = e.UserId,
            Username = e.Username, Channel = e.Channel, SourceIp = e.SourceIp, SessionId = e.SessionId, Detail = detail
        };
        try
        {
            await using var db = await dbf.CreateDbContextAsync(ct);
            db.AuditEvents.Add(ev);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) { log.LogError(ex, "Audit DB write failed for {Type}", e.Type); }

        var json = JsonSerializer.Serialize(new
        {
            time = ev.Time.ToString("O"), type = ev.Type, foType = ev.FoType, org = ev.OrganizationId, userId = ev.UserId,
            user = ev.Username, channel = ev.Channel, ip = ev.SourceIp, session = ev.SessionId, detail = ev.Detail
        });
        var file = opt.Value.Syslog.JsonFile;
        if (!string.IsNullOrEmpty(file))
        {
            try
            {
                lock (FileLock)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
                    File.AppendAllText(file, json + "\n");
                }
            }
            catch (Exception ex) { log.LogError(ex, "Audit file write failed"); }
        }
        if (_udp != null)
        {
            // RFC 5424: <PRI>1 TIMESTAMP HOST APP PROCID MSGID SD MSG ; facility local0 (16), severity notice (5)
            var msg = $"<133>1 {ev.Time:O} {Environment.MachineName} gecit - {ev.Type} - {json}";
            var bytes = Encoding.UTF8.GetBytes(msg);
            try { await _udp.SendAsync(bytes, opt.Value.Syslog.Host!, opt.Value.Syslog.Port, ct); } catch { /* best effort */ }
        }
    }
}
