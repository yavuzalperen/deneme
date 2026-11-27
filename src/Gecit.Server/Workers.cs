using Gecit.Core.Services;
using Gecit.Core.Workflow;

namespace Gecit.Server;

/// <summary>Processes pending cutover records (closure requests, status polling, retries). Safe across restarts and nodes (DB lease).</summary>
public class CutoverWorker(IServiceProvider sp, CutoverSignal signal, ILogger<CutoverWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = sp.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<CutoverService>();
                var closer = scope.ServiceProvider.GetRequiredService<LegacyCloserClient>();
                await svc.ProcessDueAsync(closer, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Cutover worker iteration failed"); }
            try { await signal.WaitAsync(TimeSpan.FromMilliseconds(500), ct); } catch (OperationCanceledException) { break; }
        }
    }
}

public class WorkflowWorker(IServiceProvider sp, WorkflowSignal signal, ILogger<WorkflowWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = sp.CreateScope();
                await scope.ServiceProvider.GetRequiredService<WorkflowEngine>().ProcessDueAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Workflow worker iteration failed"); }
            try { await signal.WaitAsync(TimeSpan.FromSeconds(1), ct); } catch (OperationCanceledException) { break; }
        }
    }
}
