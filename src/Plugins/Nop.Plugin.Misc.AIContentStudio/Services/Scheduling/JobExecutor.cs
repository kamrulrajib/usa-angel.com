using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Ai;
using Nop.Plugin.Misc.AIContentStudio.Services.Analytics;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;
using Nop.Plugin.Misc.AIContentStudio.Services.Content;
using Nop.Plugin.Misc.AIContentStudio.Services.Publishing;
using Nop.Plugin.Misc.AIContentStudio.Services.Research;
using Nop.Services.Configuration;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Scheduling;

/// <summary>Runs one leased job inside its own DI scope and records the outcome</summary>
public class JobExecutor
{
    private readonly ArticleGenerationService _generation;
    private readonly ArticleService _articleService;
    private readonly AutomationLogService _log;
    private readonly ISettingService _settingService;
    private readonly JobQueueService _queue;
    private readonly NotificationService _notifications;
    private readonly PerformanceService _performance;
    private readonly PublishingService _publishing;
    private readonly ResearchService _research;
    private readonly SourceService _sources;

    public JobExecutor(ArticleGenerationService generation,
        ArticleService articleService,
        AutomationLogService log,
        ISettingService settingService,
        JobQueueService queue,
        NotificationService notifications,
        PerformanceService performance,
        PublishingService publishing,
        ResearchService research,
        SourceService sources)
    {
        _generation = generation;
        _articleService = articleService;
        _log = log;
        _settingService = settingService;
        _queue = queue;
        _notifications = notifications;
        _performance = performance;
        _publishing = publishing;
        _research = research;
        _sources = sources;
    }

    public async Task ExecuteAsync(AicsJob job, CancellationToken ct)
    {
        var settings = await _settingService.LoadSettingAsync<AiContentStudioSettings>();
        var payload = JobQueueService.ReadPayload(job);

        try
        {
            switch (job.JobType)
            {
                case JobType.FetchFeeds:
                    var added = await _sources.FetchFeedsAsync(ct);
                    if (added > 0)
                        await _log.InfoAsync("Feeds", $"{added} new feed item(s)", jobId: job.Id);
                    break;

                case JobType.DiscoverTopics:
                    await _research.DiscoverTopicsAsync(settings, payload.ContentType, Math.Max(3, payload.Count), payload.CategoryId, job.Id, ct);
                    break;

                case JobType.GenerateArticle:
                    await _generation.GenerateFromTopicAsync(settings, payload.TopicId, payload.SlotId, job.Id, ct);
                    break;

                case JobType.GenerateImage:
                    await _generation.RegenerateImageAsync(settings, await RequireArticleAsync(payload.ArticleId), job.Id, ct);
                    break;

                case JobType.ValidateArticle:
                    var article = await RequireArticleAsync(payload.ArticleId);
                    if (!string.IsNullOrWhiteSpace(payload.Instructions))
                        await _generation.RewriteAsync(settings, article, payload.Instructions, payload.CustomerId, job.Id, ct);
                    else
                        await _generation.RevalidateAsync(settings, article, job.Id, ct);
                    break;

                case JobType.PublishArticle:
                    await _publishing.PublishAsync(settings, await RequireArticleAsync(payload.ArticleId), payload.CustomerId, payload.OverrideHold);
                    break;

                case JobType.SyncPerformance:
                    await _performance.SyncAsync(settings, ct);
                    await _log.PurgeAsync(settings.LogRetentionDays);
                    await _queue.PurgeCompletedAsync(settings.LogRetentionDays);
                    break;
            }

            await _queue.CompleteAsync(job);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            //the site is shutting down: hand the job back without counting the attempt
            job.Attempts = Math.Max(0, job.Attempts - 1);
            await _queue.FailAsync(job, "Interrupted by application shutdown", retryable: true);
            throw;
        }
        catch (Exception ex)
        {
            var retryable = ex is AiProviderException { Retryable: true } or HttpRequestException or TimeoutException;
            await _queue.FailAsync(job, ex.Message, retryable);
            await _log.ErrorAsync("Jobs", $"{job.JobType} job #{job.Id} failed (attempt {job.Attempts}/{job.MaxAttempts}): {ex.Message}", ex, payload.ArticleId, job.Id);

            if (ex is BudgetExceededException)
                await _notifications.CriticalAsync(settings, "AI budget limit reached", $"{ex.Message}\nNew AI work is paused until the limit resets or is raised; already approved articles still publish.");
            else if (job.Status is JobStatus.DeadLetter or JobStatus.Failed && job.JobType is JobType.PublishArticle or JobType.GenerateArticle)
                await _notifications.CriticalAsync(settings, $"{job.JobType} failed", $"Job #{job.Id} stopped after {job.Attempts} attempt(s): {ex.Message}");
        }
    }

    private async Task<AicsArticle> RequireArticleAsync(int id) =>
        await _articleService.GetByIdAsync(id) ?? throw new InvalidOperationException($"Article {id} no longer exists");
}
