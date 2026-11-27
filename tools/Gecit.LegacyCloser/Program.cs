// Reference implementation of the bank-side "legacy access closure" service (spec §7) for an OpenSSH-based legacy SFTP system.
//   * new connections are blocked by adding the account to a group listed in sshd "DenyGroups"
//   * open sessions are terminated by killing every process owned by the account (sshd session child + sftp-server)
//   * both are verified before "completed" is reported
// Idempotent by closureId (state persisted to a JSON file). /_control offers fault injection for tests (lost responses, delays).
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
var app = builder.Build();

var cfg = app.Configuration.GetSection("Closer");
var bearer = cfg["BearerToken"] ?? throw new InvalidOperationException("Closer:BearerToken required");
var secret = cfg["HmacSecret"] ?? throw new InvalidOperationException("Closer:HmacSecret required");
var denyGroup = cfg["DenyGroup"] ?? "gecit-closed";
var stateFile = cfg["StateFile"] ?? "data/legacy/closures.json";
var dryRun = bool.TryParse(cfg["DryRun"], out var dr) && dr; // DryRun: no OS changes (unit/demo use without root)
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
var log = app.Logger;

var closures = new ConcurrentDictionary<string, Closure>();
if (File.Exists(stateFile))
    foreach (var c in JsonSerializer.Deserialize<List<Closure>>(File.ReadAllText(stateFile), json) ?? [])
        closures[c.ClosureId] = c;
var fileLock = new SemaphoreSlim(1, 1);
var faults = new Faults();

async Task Persist()
{
    await fileLock.WaitAsync();
    try
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(stateFile))!);
        await File.WriteAllTextAsync(stateFile + ".tmp", JsonSerializer.Serialize(closures.Values.OrderBy(c => c.CreatedAt), json));
        File.Move(stateFile + ".tmp", stateFile, true);
    }
    finally { fileLock.Release(); }
}

bool Authorized(HttpRequest req, string body, out string why)
{
    why = "";
    if (req.Headers.Authorization.ToString() != "Bearer " + bearer) { why = "bearer"; return false; }
    var ts = req.Headers["X-Gecit-Timestamp"].ToString();
    if (!long.TryParse(ts, out var t) || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - t) > 300) { why = "timestamp"; return false; }
    using var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
    var expected = Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(ts + "." + body))).ToLowerInvariant();
    if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(req.Headers["X-Gecit-Signature"].ToString())))
    { why = "signature"; return false; }
    return true;
}

static (int code, string output) Run(string file, params string[] args)
{
    var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var a in args) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
    p.WaitForExit();
    return (p.ExitCode, o.Trim());
}

SubjectResult CloseSubject(string user)
{
    if (dryRun) return new SubjectResult(user, true, true, 0);
    if (!System.Text.RegularExpressions.Regex.IsMatch(user, "^[a-z_][a-z0-9_.-]{0,31}$"))
        return new SubjectResult(user, false, false, 0) { Error = "invalid username" };
    if (Run("id", "-u", user).code != 0) return new SubjectResult(user, false, false, 0) { Error = "unknown legacy account" };
    // 1) block new connections (sshd re-reads group membership on every new connection)
    Run("gpasswd", "-a", user, denyGroup);
    var blocked = Run("id", "-nG", user).output.Split(' ').Contains(denyGroup);
    // 2) terminate open sessions; 3) verify none survive
    var before = Run("pgrep", "-u", user).output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
    for (int i = 0; i < 20; i++)
    {
        Run("pkill", "-KILL", "-u", user);
        if (Run("pgrep", "-u", user).code != 0) break;
        Thread.Sleep(250);
    }
    var terminated = Run("pgrep", "-u", user).code != 0;
    return new SubjectResult(user, blocked, terminated, before);
}

static string Canonical(JsonNode body) =>
    JsonSerializer.Serialize(new { closureId = body["closureId"]?.ToString(), scope = body["scope"]?.ToJsonString(), subjects = body["subjects"]?.ToJsonString() });

app.MapPost("/v1/closures", async (HttpContext ctx) =>
{
    using var reader = new StreamReader(ctx.Request.Body);
    var body = await reader.ReadToEndAsync();
    if (!Authorized(ctx.Request, body, out var why)) { log.LogWarning("Unauthorized closure request ({Why})", why); return Results.Unauthorized(); }
    var node = JsonNode.Parse(body)!;
    var id = node["closureId"]!.ToString();
    if (ctx.Request.Headers["Idempotency-Key"] != id) return Results.BadRequest("Idempotency-Key must equal closureId");
    if (faults.DelayMs > 0) await Task.Delay(faults.DelayMs);

    var canonical = Canonical(node);
    var isNew = false;
    var c = closures.GetOrAdd(id, _ =>
    {
        isNew = true;
        return new Closure
        {
            ClosureId = id, CanonicalRequest = canonical, CreatedAt = DateTime.UtcNow, Status = "pending",
            Scope = node["scope"]?["type"]?.ToString() ?? "", OrganizationCode = node["scope"]?["organizationCode"]?.ToString() ?? "",
            Subjects = node["subjects"]!.AsArray().Select(s => s!["legacyUsername"]!.ToString()).ToList()
        };
    });
    if (!isNew && c.CanonicalRequest != canonical) return Results.Conflict(new { error = "closureId reused with a different request" });
    lock (c)
    {
        if (c.Status != "completed")
        {
            c.ApplyCount++;
            c.Results = c.Subjects.Select(CloseSubject).ToList();
            c.Status = c.Results.All(r => r.NewConnectionsBlocked && r.ActiveSessionsTerminated) ? "completed" : "pending";
            c.VerifiedAt = DateTime.UtcNow;
            log.LogInformation("Closure {Id} applied (#{N}) for [{Subjects}] → {Status}", id, c.ApplyCount, string.Join(",", c.Subjects), c.Status);
        }
        else c.DuplicateRequests++;
    }
    await Persist();
    if (faults.DropResponses > 0)
    {
        Interlocked.Decrement(ref faults.DropResponses);
        log.LogWarning("FAULT: closure {Id} committed, dropping the HTTP response", id);
        ctx.Abort();
        return Results.Empty;
    }
    return isNew ? Results.Json(c.ToResponse(), statusCode: 202) : Results.Ok(c.ToResponse());
});

app.MapGet("/v1/closures/{id}", async (string id, HttpContext ctx) =>
{
    if (!Authorized(ctx.Request, "", out _)) return Results.Unauthorized();
    if (faults.FailGets > 0) { Interlocked.Decrement(ref faults.FailGets); ctx.Abort(); return Results.Empty; }
    if (!closures.TryGetValue(id, out var c)) return Results.NotFound();
    lock (c)
    {
        // pending (e.g. a process survived) → retry the termination on each poll
        if (c.Status == "pending")
        {
            c.ApplyCount++;
            c.Results = c.Subjects.Select(CloseSubject).ToList();
            c.Status = c.Results.All(r => r.NewConnectionsBlocked && r.ActiveSessionsTerminated) ? "completed" : "pending";
            c.VerifiedAt = DateTime.UtcNow;
        }
    }
    await Persist();
    return Results.Ok(c.ToResponse());
});

// ---- test / operations helpers (bind to localhost only in real deployments) ----
app.MapPost("/_control", async (HttpContext ctx) =>
{
    var n = (await JsonNode.ParseAsync(ctx.Request.Body))!;
    if (n["dropResponses"] is { } d) faults.DropResponses = d.GetValue<int>();
    if (n["delayMs"] is { } dl) faults.DelayMs = dl.GetValue<int>();
    if (n["failGets"] is { } fg) faults.FailGets = fg.GetValue<int>();
    return Results.Ok(faults);
});
app.MapGet("/_closures", () => closures.Values.OrderBy(c => c.CreatedAt));
app.MapPost("/_reopen/{user}", (string user) =>
{
    if (!dryRun) Run("gpasswd", "-d", user, denyGroup);
    return Results.Ok();
});
app.MapGet("/health", () => Results.Ok(new { status = "ok", denyGroup, dryRun }));
app.Run();

record SubjectResult(string LegacyUsername, bool NewConnectionsBlocked, bool ActiveSessionsTerminated, int TerminatedSessionCount)
{
    public string? Error { get; init; }
}

class Closure
{
    public string ClosureId { get; set; } = "";
    public string CanonicalRequest { get; set; } = "";
    public string Scope { get; set; } = "";
    public string OrganizationCode { get; set; } = "";
    public List<string> Subjects { get; set; } = [];
    public string Status { get; set; } = "pending";
    public List<SubjectResult> Results { get; set; } = [];
    public DateTime CreatedAt { get; set; }
    public DateTime? VerifiedAt { get; set; }
    /// <summary>How many times the closure was actually executed (must stay 1 once completed).</summary>
    public int ApplyCount { get; set; }
    public int DuplicateRequests { get; set; }
    public object ToResponse() => new { closureId = ClosureId, status = Status, subjects = Results, verifiedAt = VerifiedAt, error = (string?)null };
}

class Faults
{
    public int DropResponses;
    public int DelayMs;
    public int FailGets;
    public int DropResponsesValue => DropResponses;
}
