// gecit-migrate: legacy SFTP export → Geçit MFT
//   gecit-migrate preview   --export <dir> --mapping <mapping.json> [--files] [--report-dir <dir>]
//   gecit-migrate import    --export <dir> --mapping <mapping.json> [--files] [--report-dir <dir>]
//   gecit-migrate reconcile --export <dir> --mapping <mapping.json> [--report-dir <dir>]
// Connection string: env ConnectionStrings__Gecit ; storage root: env Gecit__DataRoot (default "data").
using System.Text;
using Gecit.Core;
using Gecit.Core.Data;
using Gecit.Core.Migration;
using Gecit.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("usage: gecit-migrate preview|import|reconcile --export <dir> --mapping <file> [--files] [--report-dir <dir>]");
    return 2;
}
string? Arg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
var cmd = args[0];
var export = Arg("--export") ?? throw new ArgumentException("--export required");
var mappingPath = Arg("--mapping") ?? Path.Combine(export, "mapping.json");
var reportDir = Arg("--report-dir") ?? "reports";
var includeFiles = args.Contains("--files");
var cs = Environment.GetEnvironmentVariable("ConnectionStrings__Gecit") ?? throw new InvalidOperationException("ConnectionStrings__Gecit not set");
var opts = Options.Create(new GecitOptions { DataRoot = Environment.GetEnvironmentVariable("Gecit__DataRoot") ?? "data" });

var services = new DbFactory(new DbContextOptionsBuilder<GecitDbContext>().UseSqlServer(cs).Options);
await using (var db = services.CreateDbContext()) await db.Database.EnsureCreatedAsync();
var svc = new MigrationService(services, new VirtualFileSystem(opts));
var map = MigrationService.LoadMapping(mappingPath);
Directory.CreateDirectory(reportDir);
var stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ");

static string Csv(string? s) => s == null ? "" : s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

switch (cmd)
{
    case "preview":
    case "import":
    {
        var report = cmd == "preview" ? await svc.PreviewAsync(export, map, includeFiles, default) : await svc.ImportAsync(export, map, includeFiles, default);
        var planFile = Path.Combine(reportDir, $"{cmd}-{stamp}.csv");
        var sb = new StringBuilder("kind,legacy_key,action,description,error_code,source_file,line\n");
        foreach (var i in report.Items) sb.AppendLine(string.Join(',', Csv(i.Kind), Csv(i.LegacyKey), i.Action, Csv(i.Description), Csv(i.ErrorCode), Csv(i.SourceFile), i.Line));
        await File.WriteAllTextAsync(planFile, sb.ToString());
        var errors = report.Items.Where(i => i.Action == PlanAction.Error).ToList();
        var errFile = Path.Combine(reportDir, $"errors-{stamp}.csv");
        var eb = new StringBuilder("kind,legacy_key,error_code,message,source_file,line\n");
        foreach (var e in errors) eb.AppendLine(string.Join(',', Csv(e.Kind), Csv(e.LegacyKey), Csv(e.ErrorCode), Csv(e.Description), Csv(e.SourceFile), e.Line));
        await File.WriteAllTextAsync(errFile, eb.ToString());
        Console.WriteLine($"{cmd.ToUpperInvariant()}: {report.Summary()}");
        Console.WriteLine($"plan: {planFile}");
        Console.WriteLine($"errors ({errors.Count}): {errFile}");
        foreach (var e in errors) Console.WriteLine($"  ERROR {e.Kind} {e.LegacyKey}: {e.ErrorCode} {e.Description} ({e.SourceFile}:{e.Line})");
        return 0;
    }
    case "reconcile":
    {
        var lines = await svc.ReconcileAsync(export, map, default);
        var file = Path.Combine(reportDir, $"reconcile-{stamp}.csv");
        var sb = new StringBuilder("kind,key,status,detail\n");
        foreach (var l in lines) sb.AppendLine(string.Join(',', Csv(l.Kind), Csv(l.Key), Csv(l.Status), Csv(l.Detail)));
        await File.WriteAllTextAsync(file, sb.ToString());
        foreach (var g in lines.GroupBy(l => l.Kind)) Console.WriteLine($"RECONCILE {g.Key}: " + string.Join(" ", g.GroupBy(x => x.Status).Select(x => $"{x.Key}={x.Count()}")));
        Console.WriteLine($"report: {file}");
        var bad = lines.Where(l => !l.Status.StartsWith("OK") && l.Status != "SOURCE-REJECTED").ToList();
        foreach (var b in bad) Console.WriteLine($"  {b.Status} {b.Kind} {b.Key} {b.Detail}");
        return bad.Count == 0 ? 0 : 1;
    }
    default:
        Console.Error.WriteLine("unknown command " + cmd);
        return 2;
}

class DbFactory(DbContextOptions<GecitDbContext> o) : IDbContextFactory<GecitDbContext>
{
    public GecitDbContext CreateDbContext() => new(o);
}
