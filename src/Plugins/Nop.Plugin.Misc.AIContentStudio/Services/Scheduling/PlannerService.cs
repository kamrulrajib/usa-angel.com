using System.Globalization;
using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Ai;
using Nop.Plugin.Misc.AIContentStudio.Services.Analytics;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;
using Nop.Plugin.Misc.AIContentStudio.Services.Publishing;
using Nop.Plugin.Misc.AIContentStudio.Services.Research;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Scheduling;

/// <summary>
/// Runs every few minutes (on one server at a time). Keeps the content calendar filled, picks a topic for each slot
/// with balanced category rotation, queues writing ahead of time, and queues publishing when a slot is due.
/// It only plans and queues; all slow work happens in jobs.
/// </summary>
public class PlannerService
{
    private readonly AiUsageService _usageService;
    private readonly AutomationLogService _log;
    private readonly CatalogContextService _catalog;
    private readonly IRepository<AicsArticle> _articleRepository;
    private readonly IRepository<AicsScheduleSlot> _slotRepository;
    private readonly IRepository<AicsTopic> _topicRepository;
    private readonly JobQueueService _queue;
    private readonly PerformanceService _performance;

    private readonly NewsPublisher _newsPublisher;

    public PlannerService(AiUsageService usageService,
        AutomationLogService log,
        CatalogContextService catalog,
        IRepository<AicsArticle> articleRepository,
        IRepository<AicsScheduleSlot> slotRepository,
        IRepository<AicsTopic> topicRepository,
        JobQueueService queue,
        NewsPublisher newsPublisher,
        PerformanceService performance)
    {
        _newsPublisher = newsPublisher;
        _usageService = usageService;
        _log = log;
        _catalog = catalog;
        _articleRepository = articleRepository;
        _slotRepository = slotRepository;
        _topicRepository = topicRepository;
        _queue = queue;
        _performance = performance;
    }

    public static readonly ContentType[] ScheduledTypes = { ContentType.BlogPost, ContentType.News, ContentType.BuyingGuide };

    public static int WeeklyQuota(AiContentStudioSettings s, ContentType type) => type switch
    {
        ContentType.BlogPost => s.BlogPostsPerWeek,
        ContentType.News => s.PublishNews ? s.NewsPostsPerWeek : 0,
        ContentType.BuyingGuide => s.BuyingGuidesPerWeek,
        _ => 0
    };

    /// <summary>
    /// How many articles one full week of the calendar can hold with the configured days, times and minimum gap,
    /// next to how many the weekly quotas ask for
    /// </summary>
    public static (int Capacity, int Requested) WeeklyCapacity(AiContentStudioSettings settings)
    {
        //a fixed reference week (Monday 2026-01-05) in UTC: only the shape of the grid matters here
        var monday = new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc);
        var grid = BuildGrid(settings, TimeZoneInfo.Utc, monday, monday.AddDays(7));
        var minGap = TimeSpan.FromHours(Math.Max(0, settings.MinHoursBetweenPosts));
        var taken = new List<DateTime>();
        foreach (var point in grid.OrderBy(p => p))
        {
            if (taken.All(t => (point - t).Duration() >= minGap))
                taken.Add(point);
        }

        var requested = ScheduledTypes.Sum(t => WeeklyQuota(settings, t));
        return (taken.Count, requested);
    }

    public static TimeZoneInfo GetTimeZone(AiContentStudioSettings settings)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZoneId ?? "UTC"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
        catch (InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    public async Task RunAsync(AiContentStudioSettings settings)
    {
        var recovered = await _queue.RecoverExpiredAsync();
        if (recovered > 0)
            await _log.WarningAsync("Scheduler", $"Recovered {recovered} interrupted job(s)");

        //no news is planned or written while the News plugin is missing (this copy of the settings is not saved)
        if (settings.PublishNews && !await _newsPublisher.IsAvailableAsync())
            settings.PublishNews = false;

        await QueueHousekeepingAsync(settings);

        //pause is a full stop; otherwise articles an editor approved for a date are published even while automation is off
        if (settings.AutomationPaused)
            return;

        await QueuePublishingAsync(settings);

        if (!settings.AutomationEnabled)
            return;

        await EnsureSlotsAsync(settings);
        await SkipMissedSlotsAsync(settings);

        try
        {
            await _usageService.EnsureWithinBudgetAsync(settings, 0);
        }
        catch (BudgetExceededException ex)
        {
            //publishing already-written articles continues; no new AI work is started
            await _log.WarningAsync("Budget", ex.Message);
            return;
        }

        await QueueTopicDiscoveryAsync(settings);
        if (settings.AutoGenerate)
            await QueueGenerationAsync(settings);
    }

    private async Task QueueHousekeepingAsync(AiContentStudioSettings settings)
    {
        //while automation is off or paused nothing is queued on a timer (the worker would not run it anyway);
        //editors can still fetch feeds and sync analytics by hand
        if (!settings.AutomationEnabled || settings.AutomationPaused)
            return;

        var now = DateTime.UtcNow;
        if (settings.AutoResearch)
            await _queue.EnqueueAsync(JobType.FetchFeeds, new JobPayload(), $"feeds-{now:yyyyMMdd}-{now.Hour / 2}");

        await _queue.EnqueueAsync(JobType.SyncPerformance, new JobPayload(), $"perf-{now:yyyyMMdd}", now.Date.AddHours(5) > now ? now.Date.AddHours(5) : now);
    }

    /// <summary>Adds calendar slots so each week of the planning horizon has its configured number of articles</summary>
    public async Task EnsureSlotsAsync(AiContentStudioSettings settings)
    {
        var tz = GetTimeZone(settings);
        var nowUtc = DateTime.UtcNow;
        var horizonUtc = nowUtc.AddDays(Math.Clamp(settings.PlanningHorizonDays, 7, 60));
        var grid = BuildGrid(settings, tz, nowUtc.AddHours(1), horizonUtc);
        if (grid.Count == 0)
            return;

        var slots = await _slotRepository.Table
            .Where(s => s.PlannedForUtc >= nowUtc.AddDays(-7) && s.PlannedForUtc < horizonUtc.AddDays(7) && s.StatusId != (int)SlotStatus.Skipped)
            .ToListAsync();
        var minGap = TimeSpan.FromHours(Math.Max(0, settings.MinHoursBetweenPosts));

        foreach (var week in grid.GroupBy(g => WeekKey(TimeZoneInfo.ConvertTimeFromUtc(g, tz))))
        {
            var weekPoints = week.ToList();
            var weekStart = weekPoints.Min();
            var weekSlots = slots.Where(s => WeekKey(TimeZoneInfo.ConvertTimeFromUtc(s.PlannedForUtc, tz)) == week.Key).ToList();

            //spread types: news first (timeliness), then guides, then blog posts
            foreach (var type in new[] { ContentType.News, ContentType.BuyingGuide, ContentType.BlogPost })
            {
                var needed = WeeklyQuota(settings, type) - weekSlots.Count(s => s.ContentType == type);
                for (var i = 0; i < needed; i++)
                {
                    var free = weekPoints.Where(p => weekSlots.All(s => (s.PlannedForUtc - p).Duration() >= minGap)).ToList();
                    if (free.Count == 0)
                        break;

                    //pick the free time furthest from every existing slot, for an even spread through the week
                    var pick = free.OrderByDescending(p => weekSlots.Count == 0 ? (p - weekStart).TotalHours * -1 : weekSlots.Min(s => (s.PlannedForUtc - p).Duration().TotalHours)).First();
                    var slot = new AicsScheduleSlot
                    {
                        ContentType = type,
                        PlannedForUtc = pick,
                        Status = SlotStatus.Planned,
                        CreatedOnUtc = nowUtc
                    };
                    await _slotRepository.InsertAsync(slot, false);
                    weekSlots.Add(slot);
                    slots.Add(slot);
                }
            }
        }
    }

    /// <summary>All allowed publishing moments (UTC) between two instants, from the configured local days and times</summary>
    public static List<DateTime> BuildGrid(AiContentStudioSettings settings, TimeZoneInfo tz, DateTime fromUtc, DateTime toUtc)
    {
        var days = (settings.PublishingDays ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Length >= 3 ? d[..3].ToLowerInvariant() : d.ToLowerInvariant()).ToHashSet();
        var times = (settings.PublishingTimes ?? "09:00").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => TimeSpan.TryParseExact(t, @"hh\:mm", CultureInfo.InvariantCulture, out var ts) || TimeSpan.TryParse(t, CultureInfo.InvariantCulture, out ts) ? ts : (TimeSpan?)null)
            .Where(t => t.HasValue).Select(t => t.Value).OrderBy(t => t).ToList();
        if (times.Count == 0)
            times.Add(TimeSpan.FromHours(9));

        var result = new List<DateTime>();
        var localStart = TimeZoneInfo.ConvertTimeFromUtc(fromUtc, tz).Date;
        var localEnd = TimeZoneInfo.ConvertTimeFromUtc(toUtc, tz).Date;
        for (var day = localStart; day <= localEnd; day = day.AddDays(1))
        {
            if (days.Count > 0 && !days.Contains(day.DayOfWeek.ToString()[..3].ToLowerInvariant()))
                continue;

            foreach (var time in times)
            {
                var local = DateTime.SpecifyKind(day.Add(time), DateTimeKind.Unspecified);
                if (tz.IsInvalidTime(local))
                    continue;
                var utc = TimeZoneInfo.ConvertTimeToUtc(local, tz);
                if (utc >= fromUtc && utc < toUtc)
                    result.Add(utc);
            }
        }

        return result;
    }

    private static string WeekKey(DateTime local) => $"{ISOWeek.GetYear(local)}-{ISOWeek.GetWeekOfYear(local)}";

    private async Task SkipMissedSlotsAsync(AiContentStudioSettings settings)
    {
        var cutoff = DateTime.UtcNow.AddHours(-24);
        var missed = await _slotRepository.Table
            .Where(s => s.PlannedForUtc < cutoff && (s.StatusId == (int)SlotStatus.Planned || s.StatusId == (int)SlotStatus.Generating) && s.ArticleId == 0)
            .ToListAsync();
        foreach (var slot in missed)
        {
            slot.Status = SlotStatus.Skipped;
            slot.Note = "No article was ready for this slot";
            await _slotRepository.UpdateAsync(slot, false);
        }
    }

    /// <summary>Queues publishing of approved / scheduled articles whose time has come, keeping posts spaced out</summary>
    private async Task QueuePublishingAsync(AiContentStudioSettings settings)
    {
        var now = DateTime.UtcNow;
        var due = await _articleRepository.Table
            .Where(a => (a.StatusId == (int)ArticleStatus.Scheduled || a.StatusId == (int)ArticleStatus.Approved)
                        && a.PassedValidation && a.ScheduledForUtc != null && a.ScheduledForUtc <= now)
            .OrderBy(a => a.ScheduledForUtc)
            .ToListAsync();
        if (due.Count == 0)
            return;

        var lastPublished = await _articleRepository.Table.Where(a => a.PublishedOnUtc != null).OrderByDescending(a => a.PublishedOnUtc).Select(a => a.PublishedOnUtc).FirstOrDefaultAsync();
        var minGap = TimeSpan.FromHours(Math.Max(0, settings.MinHoursBetweenPosts));

        foreach (var article in due)
        {
            //articles scheduled by the AI itself only go out while autonomous automation is running
            var approvedByEditor = article.Status == ArticleStatus.Approved;
            if (!approvedByEditor && (!settings.AutomationEnabled || settings.PublishingMode != PublishingMode.Autonomous || !settings.AutoPublish))
                continue;

            //spacing applies to automatic publishing; a time an editor chose is honoured
            if (!approvedByEditor && lastPublished.HasValue && now - lastPublished.Value < minGap)
                continue;

            //an editor's approval counts as a manual request, so the worker runs it even while automation is off
            await _queue.EnqueueAsync(JobType.PublishArticle, new JobPayload { ArticleId = article.Id }, $"publish-{article.Id}",
                priority: approvedByEditor ? JobQueueService.ManualPriority : 10);
            if (!approvedByEditor)
                lastPublished = now;
        }
    }

    /// <summary>Keeps a small stock of approved topics for each scheduled content type</summary>
    private async Task QueueTopicDiscoveryAsync(AiContentStudioSettings settings)
    {
        if (!settings.AutoResearch)
            return;

        var horizon = DateTime.UtcNow.AddDays(Math.Clamp(settings.PlanningHorizonDays, 7, 60));
        foreach (var type in ScheduledTypes.Where(t => WeeklyQuota(settings, t) > 0))
        {
            var openSlots = await _slotRepository.Table.CountAsync(s => s.ContentTypeId == (int)type && s.StatusId == (int)SlotStatus.Planned && s.PlannedForUtc < horizon);
            var topicTypes = TopicTypesFor(type);
            var stock = await _topicRepository.Table.CountAsync(t => topicTypes.Contains(t.ContentTypeId)
                && (t.StatusId == (int)TopicStatus.Approved || (settings.RequireTopicApproval && t.StatusId == (int)TopicStatus.Discovered)));

            if (stock >= openSlots + 2)
                continue;

            //news is researched fresh each day; evergreen topics at most twice a day
            var now = DateTime.UtcNow;
            var key = type == ContentType.News ? $"discover-{type}-{now:yyyyMMdd}" : $"discover-{type}-{now:yyyyMMdd}-{now.Hour / 12}";
            await _queue.EnqueueAsync(JobType.DiscoverTopics, new JobPayload { ContentType = type, Count = Math.Clamp(openSlots + 4, 5, 15) }, key);
        }
    }

    public static int[] TopicTypesFor(ContentType slotType) => slotType == ContentType.BuyingGuide
        ? new[] { (int)ContentType.BuyingGuide, (int)ContentType.Comparison }
        : new[] { (int)slotType };

    /// <summary>For each slot entering its lead time, picks the best topic (balanced across categories) and queues writing</summary>
    private async Task QueueGenerationAsync(AiContentStudioSettings settings)
    {
        var now = DateTime.UtcNow;
        var lead = TimeSpan.FromHours(Math.Max(1, settings.GenerationLeadHours));
        //news goes stale: write it at most 12 hours ahead
        var newsLead = TimeSpan.FromHours(Math.Min(12, Math.Max(1, settings.GenerationLeadHours)));

        var slots = await _slotRepository.Table
            .Where(s => s.StatusId == (int)SlotStatus.Planned && s.ArticleId == 0 && s.PlannedForUtc > now && s.PlannedForUtc <= now.Add(lead))
            .OrderBy(s => s.PlannedForUtc)
            .ToListAsync();

        foreach (var slot in slots)
        {
            if (slot.ContentType == ContentType.News && slot.PlannedForUtc > now.Add(newsLead))
                continue;

            var topic = await PickTopicAsync(settings, slot);
            if (topic is null)
                continue;

            topic.Status = TopicStatus.InProgress;
            topic.UpdatedOnUtc = now;
            await _topicRepository.UpdateAsync(topic, false);

            slot.Status = SlotStatus.Generating;
            slot.CategoryId = topic.CategoryId;
            await _slotRepository.UpdateAsync(slot, false);

            await _queue.EnqueueAsync(JobType.GenerateArticle, new JobPayload { TopicId = topic.Id, SlotId = slot.Id, ContentType = topic.ContentType },
                $"generate-slot-{slot.Id}", priority: 5);
        }
    }

    private async Task<AicsTopic> PickTopicAsync(AiContentStudioSettings settings, AicsScheduleSlot slot)
    {
        var types = TopicTypesFor(slot.ContentType);
        var candidates = await _topicRepository.Table
            .Where(t => types.Contains(t.ContentTypeId) && t.StatusId == (int)TopicStatus.Approved)
            .OrderByDescending(t => t.RelevanceScore + t.InterestScore)
            .Take(50)
            .ToListAsync();
        if (candidates.Count == 0)
            return null;

        //news topics older than the news window are stale
        if (slot.ContentType == ContentType.News)
            candidates = candidates.Where(t => t.CreatedOnUtc > DateTime.UtcNow.AddDays(-Math.Max(1, settings.MaxNewsAgeDays / 2))).ToList();

        var weights = await GetCategoryWeightsAsync(settings);
        var recent = await _articleRepository.Table
            .Where(a => a.CreatedOnUtc > DateTime.UtcNow.AddDays(-31) && a.StatusId != (int)ArticleStatus.Failed)
            .Select(a => new { a.CategoryId, a.CreatedOnUtc })
            .ToListAsync();

        return candidates
            .Where(t => t.CategoryId == 0 || recent.Count(r => r.CategoryId == t.CategoryId) < Math.Max(1, settings.MaxArticlesPerCategoryPerMonth))
            .Where(t => t.CategoryId == 0 || !recent.Any(r => r.CategoryId == t.CategoryId && r.CreatedOnUtc > DateTime.UtcNow.AddDays(-Math.Max(0, settings.MinDaysBetweenSameCategory))))
            .OrderByDescending(t => (t.RelevanceScore + t.InterestScore) * weights.GetValueOrDefault(t.CategoryId, 1.0)
                                    / (1 + recent.Count(r => r.CategoryId == t.CategoryId)))
            .FirstOrDefault();
    }

    /// <summary>
    /// Category weight for rotation: larger categories and priority categories get more turns, categories whose articles
    /// performed well get a modest boost, and excluded categories get none.
    /// </summary>
    public async Task<Dictionary<int, double>> GetCategoryWeightsAsync(AiContentStudioSettings settings)
    {
        var excluded = ResearchService.ParseIds(settings.ExcludedCategoryIds);
        var priority = ResearchService.ParseIds(settings.PriorityCategoryIds);
        var performance = await _performance.GetCategoryPerformanceIndexAsync(90);

        var weights = new Dictionary<int, double>();
        foreach (var category in await _catalog.GetCategoriesAsync(settings.StoreId))
        {
            if (excluded.Contains(category.Id) || category.ProductCount == 0)
            {
                weights[category.Id] = 0;
                continue;
            }

            var weight = 1 + Math.Log10(1 + category.ProductCount);
            if (priority.Contains(category.Id))
                weight *= 2;
            weight *= Math.Clamp(performance.GetValueOrDefault(category.Id, 1.0), 0.7, 1.5);
            weights[category.Id] = weight;
        }

        return weights;
    }
}
