using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;
using Nop.Services.Configuration;
using Nop.Services.Plugins;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Scheduling;

/// <summary>
/// The background worker. Runs inside the IIS application but outside every web request, so research and AI calls
/// never slow down or time out a page. Every few minutes it runs the planner (on one server at a time); every few
/// seconds it leases the next job from the database queue. Jobs survive restarts: an interrupted job's lease
/// expires and it is picked up again.
/// Keep the IIS application pool always running (see docs/INSTALL.md) so the worker runs with nobody logged in.
/// </summary>
public class ContentWorkerHostedService : BackgroundService
{
    private static readonly TimeSpan PlannerInterval = TimeSpan.FromMinutes(5);
    private readonly IHostApplicationLifetime _lifetime;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly string _workerId = AutomationLogService.Truncate($"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}", 200);
    private DateTime _nextPlannerRunUtc = DateTime.MinValue;
    private bool _wasRunning;

    public ContentWorkerHostedService(IHostApplicationLifetime lifetime, IServiceScopeFactory scopeFactory)
    {
        _lifetime = lifetime;
        _scopeFactory = scopeFactory;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        //wait until nopCommerce has fully started (plugins loaded, database ready)
        var started = new TaskCompletionSource();
        await using (_lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
        await using (stoppingToken.Register(() => started.TrySetCanceled()))
        {
            try { await started.Task; }
            catch (TaskCanceledException) { return; }
        }

        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);

        var running = new List<Task>();
        while (!stoppingToken.IsCancellationRequested)
        {
            var pollSeconds = 20;
            try
            {
                var (active, settings) = await GetStateAsync();
                if (active)
                {
                    pollSeconds = Math.Clamp(settings.WorkerPollSeconds, 5, 300);

                    //plan straight away when automation is started or resumed
                    var isRunning = settings.AutomationEnabled && !settings.AutomationPaused;
                    if (isRunning && !_wasRunning)
                        _nextPlannerRunUtc = DateTime.MinValue;
                    _wasRunning = isRunning;

                    if (DateTime.UtcNow >= _nextPlannerRunUtc)
                    {
                        //if another server (or this site before an app pool recycle) holds the planner lock, try again soon
                        _nextPlannerRunUtc = DateTime.UtcNow.AddMinutes(1);
                        if (await RunPlannerAsync())
                            _nextPlannerRunUtc = DateTime.UtcNow.Add(PlannerInterval);
                    }

                    running.RemoveAll(t => t.IsCompleted);
                    //while automation is off or paused, only jobs an editor started by hand run
                    var minPriority = settings.AutomationEnabled && !settings.AutomationPaused ? int.MinValue : JobQueueService.ManualPriority;
                    {
                        while (running.Count < Math.Clamp(settings.WorkerConcurrency, 1, 4))
                        {
                            var job = await LeaseAsync(TimeSpan.FromMinutes(Math.Clamp(settings.JobLeaseMinutes, 5, 120)), minPriority);
                            if (job is null)
                                break;
                            running.Add(RunJobAsync(job, TimeSpan.FromMinutes(Math.Clamp(settings.JobLeaseMinutes, 5, 120)), stoppingToken));
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await LogAsync(l => l.ErrorAsync("Worker", $"Worker loop error: {ex.Message}", ex));
            }

            try { await Task.Delay(TimeSpan.FromSeconds(pollSeconds), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }

        //give running jobs a moment to hand themselves back to the queue
        await Task.WhenAny(Task.WhenAll(running), Task.Delay(TimeSpan.FromSeconds(10)));
    }

    /// <summary>The worker is active only when the database is installed and this plugin is installed</summary>
    private async Task<(bool Active, AiContentStudioSettings Settings)> GetStateAsync()
    {
        if (!DataSettingsManager.IsDatabaseInstalled())
            return (false, null);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var pluginService = scope.ServiceProvider.GetRequiredService<IPluginService>();
        var descriptor = await pluginService.GetPluginDescriptorBySystemNameAsync<IPlugin>(AiContentStudioDefaults.SystemName);
        if (descriptor?.Installed != true)
            return (false, null);

        var settings = await scope.ServiceProvider.GetRequiredService<ISettingService>().LoadSettingAsync<AiContentStudioSettings>();
        return (true, settings);
    }

    /// <returns>false when another worker holds the planner lock</returns>
    private async Task<bool> RunPlannerAsync()
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<JobQueueService>();
        if (!await queue.TryAcquireLockAsync("lock:planner", _workerId, TimeSpan.FromMinutes(4)))
            return false;

        var settings = await scope.ServiceProvider.GetRequiredService<ISettingService>().LoadSettingAsync<AiContentStudioSettings>();
        await scope.ServiceProvider.GetRequiredService<PlannerService>().RunAsync(settings);
        return true;
    }

    private async Task<AicsJob> LeaseAsync(TimeSpan lease, int minPriority)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<JobQueueService>().LeaseNextAsync(_workerId, lease, minPriority);
    }

    private async Task RunJobAsync(AicsJob job, TimeSpan lease, CancellationToken stoppingToken)
    {
        await Task.Yield();
        using var renewCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var renewal = RenewLeaseLoopAsync(job, lease, renewCts.Token);

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<JobExecutor>().ExecuteAsync(job, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            await LogAsync(l => l.ErrorAsync("Worker", $"Job #{job.Id} crashed: {ex.Message}", ex, job.ArticleId, job.Id));
        }
        finally
        {
            renewCts.Cancel();
            try { await renewal; } catch (OperationCanceledException) { }
        }
    }

    private async Task RenewLeaseLoopAsync(AicsJob job, TimeSpan lease, CancellationToken ct)
    {
        var every = TimeSpan.FromTicks(lease.Ticks / 3);
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(every, ct);
            await using var scope = _scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<JobQueueService>().RenewLeaseAsync(job, _workerId, lease);
        }
    }

    private async Task LogAsync(Func<AutomationLogService, Task> write)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            await write(scope.ServiceProvider.GetRequiredService<AutomationLogService>());
        }
        catch
        {
            //never let logging stop the worker
        }
    }
}
