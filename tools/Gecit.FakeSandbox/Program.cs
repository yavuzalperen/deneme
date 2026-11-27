// TEST implementation of the Geçit sandbox scan contract (spec §6.4). NOT a malware scanner.
//   * content containing the EICAR test string → "malicious", anything else → "clean"
//   * POST /_control {"mode":"normal|down|timeout|error|pending-forever|wrong-hash","asyncScan":true} for failure-mode tests
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
var app = builder.Build();
var token = app.Configuration["Sandbox:BearerToken"] ?? "";
var mode = "normal";
var asyncScan = true;
var scans = new ConcurrentDictionary<string, (string Status, string Sha, string Name, DateTime ReadyAt, string Details)>();
var eicar = Encoding.ASCII.GetBytes(@"X5O!P%@AP[4\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*");
long scanCount = 0;

bool Auth(HttpRequest r) => r.Headers.Authorization.ToString() == "Bearer " + token;

app.MapPost("/v1/scans", async (HttpContext ctx) =>
{
    if (!Auth(ctx.Request)) return Results.Unauthorized();
    if (mode == "down") return Results.StatusCode(503);
    if (mode == "timeout") { await Task.Delay(TimeSpan.FromMinutes(5), ctx.RequestAborted); return Results.StatusCode(504); }
    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    var buf = new byte[81920];
    var window = new List<byte>();
    bool infected = false;
    int n;
    while ((n = await ctx.Request.Body.ReadAsync(buf)) > 0)
    {
        sha.AppendData(buf, 0, n);
        window.AddRange(buf.AsSpan(0, n).ToArray());
        if (!infected && window.Count >= eicar.Length && IndexOf(window, eicar) >= 0) infected = true;
        if (window.Count > 1 << 20) window.RemoveRange(0, window.Count - eicar.Length);
    }
    var hex = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    if (mode == "wrong-hash") hex = new string('0', 64);
    var id = Guid.NewGuid().ToString("N");
    var status = mode == "error" ? "error" : infected ? "malicious" : "clean";
    var name = Uri.UnescapeDataString(ctx.Request.Headers["X-File-Name"].ToString());
    Interlocked.Increment(ref scanCount);
    scans[id] = (mode == "pending-forever" ? "pending" : status, hex, name, DateTime.UtcNow.AddMilliseconds(asyncScan ? 600 : 0),
        infected ? "EICAR-Test-File" : "");
    app.Logger.LogInformation("scan {Id} {Name} → {Status} (mode={Mode})", id, name, status, mode);
    if (asyncScan || mode == "pending-forever") return Results.Json(new { scanId = id, status = "pending" }, statusCode: 202);
    return Results.Ok(new { scanId = id, status, sha256 = hex, engine = "gecit-fake-sandbox/1.0", details = scans[id].Details });
});

app.MapGet("/v1/scans/{id}", (string id, HttpContext ctx) =>
{
    if (!Auth(ctx.Request)) return Results.Unauthorized();
    if (mode == "down") return Results.StatusCode(503);
    if (!scans.TryGetValue(id, out var s)) return Results.NotFound();
    var status = DateTime.UtcNow < s.ReadyAt ? "pending" : s.Status;
    return Results.Ok(new { scanId = id, status, sha256 = s.Sha, engine = "gecit-fake-sandbox/1.0", details = s.Details, sanitizedUrl = (string?)null });
});

app.MapPost("/_control", async (HttpContext ctx) =>
{
    var j = (await JsonNode.ParseAsync(ctx.Request.Body))!;
    if (j["mode"] is { } m) mode = m.ToString();
    if (j["asyncScan"] is { } a) asyncScan = a.GetValue<bool>();
    return Results.Ok(new { mode, asyncScan, scanCount });
});
app.MapGet("/_stats", () => new { mode, asyncScan, scanCount });
app.MapGet("/health", () => Results.Ok(new { status = "ok", mode }));
app.Run();

static int IndexOf(List<byte> hay, byte[] needle)
{
    for (int i = 0; i <= hay.Count - needle.Length; i++)
    {
        int j = 0;
        while (j < needle.Length && hay[i + j] == needle[j]) j++;
        if (j == needle.Length) return i;
    }
    return -1;
}
