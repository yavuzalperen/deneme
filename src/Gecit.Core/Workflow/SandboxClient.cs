using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Gecit.Core.Workflow;

public record ScanResult(
    [property: JsonPropertyName("scanId")] string ScanId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("sha256")] string? Sha256,
    [property: JsonPropertyName("engine")] string? Engine,
    [property: JsonPropertyName("details")] string? Details);

public enum ScanVerdict { Clean, Malicious, Unavailable, IntegrityMismatch }

public record ScanOutcome(ScanVerdict Verdict, string Message, ScanResult? Raw);

public interface ISandboxScanner
{
    Task<ScanOutcome> ScanAsync(string physicalPath, string fileName, string sha256, string correlationId, TimeSpan timeout, TimeSpan pollInterval, CancellationToken ct);
}

/// <summary>HTTP implementation of the scan contract in spec §6.4. Fail-closed: anything but a matching "clean" is not clean.</summary>
public class HttpSandboxScanner(HttpClient http, IOptions<GecitOptions> opt) : ISandboxScanner
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ScanOutcome> ScanAsync(string physicalPath, string fileName, string sha256, string correlationId, TimeSpan timeout, TimeSpan pollInterval, CancellationToken ct)
    {
        var o = opt.Value.Sandbox;
        var deadline = DateTime.UtcNow + timeout;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            ScanResult? r;
            await using (var fs = File.OpenRead(physicalPath))
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, o.BaseUrl.TrimEnd('/') + "/v1/scans");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.BearerToken);
                req.Headers.Add("X-File-Name", Uri.EscapeDataString(fileName));
                req.Headers.Add("X-File-Sha256", sha256);
                req.Headers.Add("X-Correlation-Id", correlationId);
                req.Content = new StreamContent(fs, 81920);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                if (!resp.IsSuccessStatusCode) return new ScanOutcome(ScanVerdict.Unavailable, $"ScanUnavailable: HTTP {(int)resp.StatusCode}", null);
                r = await resp.Content.ReadFromJsonAsync<ScanResult>(Json, cts.Token);
            }
            while (r is { Status: "pending" })
            {
                if (DateTime.UtcNow + pollInterval > deadline) return new ScanOutcome(ScanVerdict.Unavailable, "ScanUnavailable: timeout while pending", r);
                await Task.Delay(pollInterval, cts.Token);
                using var get = new HttpRequestMessage(HttpMethod.Get, o.BaseUrl.TrimEnd('/') + "/v1/scans/" + Uri.EscapeDataString(r.ScanId));
                get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.BearerToken);
                using var resp = await http.SendAsync(get, cts.Token);
                if (!resp.IsSuccessStatusCode) return new ScanOutcome(ScanVerdict.Unavailable, $"ScanUnavailable: HTTP {(int)resp.StatusCode} on status", r);
                r = await resp.Content.ReadFromJsonAsync<ScanResult>(Json, cts.Token);
            }
            if (r == null) return new ScanOutcome(ScanVerdict.Unavailable, "ScanUnavailable: empty response", null);
            return r.Status switch
            {
                "clean" when string.Equals(r.Sha256, sha256, StringComparison.OrdinalIgnoreCase) => new ScanOutcome(ScanVerdict.Clean, $"clean ({r.Engine})", r),
                "clean" => new ScanOutcome(ScanVerdict.IntegrityMismatch, "Scanner hash does not match the delivered file", r),
                "malicious" => new ScanOutcome(ScanVerdict.Malicious, $"malicious: {r.Details}", r),
                _ => new ScanOutcome(ScanVerdict.Unavailable, $"ScanUnavailable: status={r.Status} {r.Details}", r)
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException or NotSupportedException)
        {
            if (ct.IsCancellationRequested) throw;
            return new ScanOutcome(ScanVerdict.Unavailable, "ScanUnavailable: " + ex.GetType().Name + " " + ex.Message, null);
        }
    }
}
