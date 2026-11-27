using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Gecit.Core.Services;

public record ClosureSubject(
    [property: JsonPropertyName("legacyUsername")] string LegacyUsername,
    [property: JsonPropertyName("kind")] string Kind);

public record ClosureScope(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("organizationCode")] string OrganizationCode);

public record ClosureTrigger(
    [property: JsonPropertyName("channel")] string Channel,
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("authenticatedAt")] DateTime AuthenticatedAt);

public record ClosureRequest(
    [property: JsonPropertyName("closureId")] Guid ClosureId,
    [property: JsonPropertyName("cutoverId")] Guid CutoverId,
    [property: JsonPropertyName("scope")] ClosureScope Scope,
    [property: JsonPropertyName("subjects")] List<ClosureSubject> Subjects,
    [property: JsonPropertyName("trigger")] ClosureTrigger Trigger,
    [property: JsonPropertyName("requestedAt")] DateTime RequestedAt);

public record ClosureSubjectResult(
    [property: JsonPropertyName("legacyUsername")] string LegacyUsername,
    [property: JsonPropertyName("newConnectionsBlocked")] bool NewConnectionsBlocked,
    [property: JsonPropertyName("activeSessionsTerminated")] bool ActiveSessionsTerminated,
    [property: JsonPropertyName("terminatedSessionCount")] int TerminatedSessionCount);

public record ClosureResponse(
    [property: JsonPropertyName("closureId")] Guid ClosureId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("subjects")] List<ClosureSubjectResult>? Subjects,
    [property: JsonPropertyName("verifiedAt")] DateTime? VerifiedAt,
    [property: JsonPropertyName("error")] string? Error)
{
    /// <summary>Completed only when the closer reports completion AND every requested subject is verified.</summary>
    public bool IsVerifiedComplete(IEnumerable<ClosureSubject> requested) =>
        Status == "completed" && Subjects != null &&
        requested.All(r => Subjects.Any(s => s.LegacyUsername == r.LegacyUsername && s.NewConnectionsBlocked && s.ActiveSessionsTerminated));
}

/// <summary>Client for the bank's legacy-access closure service (spec §7). Authenticated with Bearer + HMAC-SHA256.</summary>
public class LegacyCloserClient(HttpClient http, IOptions<GecitOptions> opt)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Sign(string secret, string timestamp, string body)
    {
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(timestamp + "." + body))).ToLowerInvariant();
    }

    private HttpRequestMessage Build(HttpMethod method, string path, string body, Guid closureId)
    {
        var o = opt.Value.LegacyCloser;
        var req = new HttpRequestMessage(method, o.BaseUrl.TrimEnd('/') + path);
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", o.BearerToken);
        req.Headers.Add("X-Gecit-Timestamp", ts);
        req.Headers.Add("X-Gecit-Signature", Sign(o.HmacSecret, ts, body));
        req.Headers.Add("Idempotency-Key", closureId.ToString());
        if (method == HttpMethod.Post) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return req;
    }

    public async Task<ClosureResponse> PostAsync(ClosureRequest r, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(r, Json);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(opt.Value.LegacyCloser.TimeoutSeconds));
        using var resp = await http.SendAsync(Build(HttpMethod.Post, "/v1/closures", body, r.ClosureId), cts.Token);
        if (resp.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Accepted))
            throw new HttpRequestException($"Closer POST returned {(int)resp.StatusCode}: {await resp.Content.ReadAsStringAsync(ct)}");
        return (await resp.Content.ReadFromJsonAsync<ClosureResponse>(Json, cts.Token))!;
    }

    /// <summary>Returns null on 404 (closure unknown to the closer).</summary>
    public async Task<ClosureResponse?> GetAsync(Guid closureId, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(opt.Value.LegacyCloser.TimeoutSeconds));
        using var resp = await http.SendAsync(Build(HttpMethod.Get, $"/v1/closures/{closureId}", "", closureId), cts.Token);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        if (resp.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException($"Closer GET returned {(int)resp.StatusCode}");
        return (await resp.Content.ReadFromJsonAsync<ClosureResponse>(Json, cts.Token))!;
    }
}
