using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Ai;
using Nop.Plugin.Misc.AIContentStudio.Services.Analytics;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;
using Nop.Plugin.Misc.AIContentStudio.Services.Content;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Research;

/// <summary>Discovers topics from the live catalog, approved feeds and search data, and gathers verified sources for articles</summary>
public class ResearchService
{
    private readonly AiService _aiService;
    private readonly AutomationLogService _log;
    private readonly CatalogContextService _catalog;
    private readonly PerformanceService _performance;
    private readonly IRepository<AicsTopic> _topicRepository;
    private readonly SourceService _sourceService;

    public ResearchService(AiService aiService,
        AutomationLogService log,
        CatalogContextService catalog,
        PerformanceService performance,
        IRepository<AicsTopic> topicRepository,
        SourceService sourceService)
    {
        _aiService = aiService;
        _log = log;
        _catalog = catalog;
        _performance = performance;
        _topicRepository = topicRepository;
        _sourceService = sourceService;
    }

    /// <summary>Asks the research model for new topics and stores those that are not duplicates</summary>
    public async Task<IList<AicsTopic>> DiscoverTopicsAsync(AiContentStudioSettings settings, ContentType type, int count, int categoryId, int jobId, CancellationToken ct)
    {
        var categories = (await _catalog.GetCategoriesAsync(settings.StoreId))
            .Where(c => c.ProductCount > 0 && !ParseIds(settings.ExcludedCategoryIds).Contains(c.Id))
            .ToList();
        if (categoryId > 0)
            categories = categories.Where(c => c.Id == categoryId || c.ParentId == categoryId).ToList();
        if (categories.Count == 0)
            throw new InvalidOperationException("No published categories with products were found to plan topics for.");

        var isNews = type == ContentType.News;
        var headlines = await _sourceService.GetRecentFeedItemsAsync(isNews ? settings.MaxNewsAgeDays : 30, isNews, isNews ? 60 : 25);
        if (isNews && headlines.Count == 0 && !settings.UseGeminiSearchGrounding && !settings.UseOpenAiWebSearch)
            throw new InvalidOperationException("News discovery needs at least one enabled news feed or web search enabled.");

        var existingTitles = (await _topicRepository.Table.OrderByDescending(t => t.Id).Take(400).Select(t => t.Title).ToListAsync())
            .Concat((await _catalog.GetExistingPostsAsync(settings.StoreId, settings.LanguageId, false)).Select(p => p.Title))
            .ToList();

        var prompt = ContentPrompts.DiscoverTopics(type, count, categories, existingTitles, headlines,
            await _performance.GetTopQueriesAsync(30, 40), await _performance.GetTopArticleTitlesAsync(90, 10));

        //for news without enough feed items, let the provider search the web for current developments
        var useSearch = isNews && headlines.Count < 5 && (settings.UseGeminiSearchGrounding || settings.UseOpenAiWebSearch);
        var (proposals, _) = await _aiService.GenerateJsonAsync<TopicProposalList>(new AiTextRequest
        {
            Task = AiTask.Research,
            SystemPrompt = ContentPrompts.SystemPrompt(settings),
            UserPrompt = prompt,
            UseWebSearch = useSearch,
            JobId = jobId
        }, settings, ct);

        var validCategoryIds = categories.Select(c => c.Id).ToHashSet();
        var created = new List<AicsTopic>();
        foreach (var p in proposals.Topics ?? new List<TopicProposal>())
        {
            if (string.IsNullOrWhiteSpace(p.Title))
                continue;

            var fingerprint = TextSimilarity.Fingerprint(p.Title);
            if (string.IsNullOrEmpty(fingerprint) || await _topicRepository.Table.AnyAsync(t => t.Fingerprint == fingerprint))
                continue;
            if (existingTitles.Any(t => TextSimilarity.TitleSimilarity(t, p.Title) >= 0.6))
                continue;

            var topicType = isNews ? ContentType.News : ContentPrompts.ParseContentType(p.ContentType, type);
            var headlineNote = p.HeadlineNumbers?.Count > 0
                ? "\nBased on: " + string.Join("; ", p.HeadlineNumbers.Where(n => n >= 1 && n <= headlines.Count).Select(n => headlines[n - 1].Url))
                : string.Empty;

            var topic = new AicsTopic
            {
                ContentType = topicType,
                Title = AutomationLogService.Truncate(p.Title.Trim(), 400),
                Angle = p.Angle,
                PrimaryKeyword = AutomationLogService.Truncate(p.PrimaryKeyword, 200),
                SecondaryKeywords = string.Join(", ", p.SecondaryKeywords ?? new List<string>()),
                SearchIntent = AutomationLogService.Truncate(p.SearchIntent, 100),
                CategoryId = validCategoryIds.Contains(p.CategoryId) ? p.CategoryId : categoryId,
                RelevanceScore = Math.Clamp(p.Relevance, 0, 100),
                InterestScore = Math.Clamp(p.Interest, 0, 100),
                Rationale = (p.Rationale ?? string.Empty) + headlineNote,
                Origin = useSearch ? "AI + web search" : headlines.Count > 0 ? "AI + feeds" : "AI + catalog",
                Fingerprint = fingerprint,
                Status = settings.RequireTopicApproval ? TopicStatus.Discovered : TopicStatus.Approved,
                CreatedOnUtc = DateTime.UtcNow,
                UpdatedOnUtc = DateTime.UtcNow
            };
            await _topicRepository.InsertAsync(topic, false);
            created.Add(topic);
        }

        await _log.InfoAsync("Research", $"Discovered {created.Count} new {ContentPrompts.ContentTypeCode(type)} topics", jobId: jobId);
        return created;
    }

    /// <summary>
    /// Collects verified sources for a topic: URLs named in the topic, matching feed items, and pages found by the
    /// provider's web search. Each URL is fetched and checked; unverifiable pages are dropped.
    /// </summary>
    public async Task<IList<ResearchedSource>> GatherSourcesAsync(AiContentStudioSettings settings, AicsTopic topic, int articleId, int jobId, CancellationToken ct)
    {
        var isNews = topic.ContentType == ContentType.News;
        var feeds = await _sourceService.GetFeedsAsync();
        var candidates = new List<(string Url, SourceType Type, int FeedId)>();

        foreach (var url in ExtractUrls(topic.Rationale))
            candidates.Add((url, SourceType.RssFeed, 0));

        var keywords = new[] { topic.PrimaryKeyword }.Concat((topic.SecondaryKeywords ?? string.Empty).Split(','))
            .Select(k => k.Trim().ToLowerInvariant()).Where(k => k.Length > 2).ToList();
        var feedItems = await _sourceService.GetRecentFeedItemsAsync(isNews ? settings.MaxNewsAgeDays : 60, isNews, 200);
        foreach (var item in feedItems.Where(i => keywords.Any(k => (i.Title ?? string.Empty).Contains(k, StringComparison.OrdinalIgnoreCase))).Take(4))
            candidates.Add((item.Url, SourceType.RssFeed, item.SourceFeedId));

        if (settings.UseGeminiSearchGrounding || settings.UseOpenAiWebSearch)
        {
            try
            {
                var category = await _catalog.GetCategoryAsync(topic.CategoryId, settings.StoreId);
                var search = await _aiService.GenerateTextAsync(new AiTextRequest
                {
                    Task = AiTask.Research,
                    SystemPrompt = "You are a careful research assistant. Only report what the pages you found actually say.",
                    UserPrompt = ContentPrompts.FindSources(topic, category, isNews, settings.MaxNewsAgeDays),
                    UseWebSearch = true,
                    UseFastModel = true,
                    ArticleId = articleId,
                    JobId = jobId
                }, settings, ct);

                foreach (var c in search.Citations.Take(8))
                    candidates.Add((c.Url, SourceType.WebSearch, 0));
                //some providers return links in the text rather than as citations
                foreach (var url in ExtractUrls(search.Text).Take(8))
                    candidates.Add((url, SourceType.WebSearch, 0));
            }
            catch (Exception ex) when (ex is AiProviderException or BudgetExceededException)
            {
                await _log.WarningAsync("Research", $"Web search for sources failed: {ex.Message}", articleId: articleId, jobId: jobId);
            }
        }

        var verified = new List<ResearchedSource>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (url, type, feedId) in candidates)
        {
            if (verified.Count >= 6 || !seen.Add(SourceService.NormalizeUrl(url)))
                continue;

            var source = await _sourceService.VerifyAsync(url, type, feeds, ct, feedId);
            if (source is null || verified.Any(v => v.Source.Id == source.Source.Id))
                continue;

            if (isNews && source.Source.PublishedOnUtc is { } published && published < DateTime.UtcNow.AddDays(-settings.MaxNewsAgeDays))
                continue;

            verified.Add(source);
        }

        //most credible and most recent first
        return verified
            .OrderByDescending(v => v.Source.CredibilityScore)
            .ThenByDescending(v => v.Source.PublishedOnUtc ?? DateTime.MinValue)
            .ToList();
    }

    public static ISet<int> ParseIds(string csv) =>
        (csv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var id) ? id : 0).Where(id => id > 0).ToHashSet();

    private static IEnumerable<string> ExtractUrls(string text) =>
        System.Text.RegularExpressions.Regex.Matches(text ?? string.Empty, @"https?://[^\s\)\]\}""'<>,]+")
            .Select(m => m.Value.TrimEnd('.', ';', ':'))
            .Distinct(StringComparer.OrdinalIgnoreCase);
}
