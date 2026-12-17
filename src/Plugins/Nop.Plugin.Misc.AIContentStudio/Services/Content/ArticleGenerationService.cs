using System.Text.Json;
using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Ai;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;
using Nop.Plugin.Misc.AIContentStudio.Services.Images;
using Nop.Plugin.Misc.AIContentStudio.Services.Research;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Content;

/// <summary>
/// The writing pipeline: research → products and links → write → SEO edit → clean → validate → image → decide status.
/// </summary>
public class ArticleGenerationService
{
    private readonly AiService _aiService;
    private readonly AiUsageService _usageService;
    private readonly ArticleService _articleService;
    private readonly AutomationLogService _log;
    private readonly CatalogContextService _catalog;
    private readonly ContentValidator _validator;
    private readonly ImageService _imageService;
    private readonly NotificationService _notifications;
    private readonly IRepository<AicsScheduleSlot> _slotRepository;
    private readonly IRepository<AicsTopic> _topicRepository;
    private readonly ResearchService _research;
    private readonly SourceService _sourceService;

    public ArticleGenerationService(AiService aiService,
        AiUsageService usageService,
        ArticleService articleService,
        AutomationLogService log,
        CatalogContextService catalog,
        ContentValidator validator,
        ImageService imageService,
        NotificationService notifications,
        IRepository<AicsScheduleSlot> slotRepository,
        IRepository<AicsTopic> topicRepository,
        ResearchService research,
        SourceService sourceService)
    {
        _aiService = aiService;
        _usageService = usageService;
        _articleService = articleService;
        _log = log;
        _catalog = catalog;
        _validator = validator;
        _imageService = imageService;
        _notifications = notifications;
        _slotRepository = slotRepository;
        _topicRepository = topicRepository;
        _research = research;
        _sourceService = sourceService;
    }

    /// <summary>Writes an article for a topic. With a calendar slot, a passing article in autonomous mode is scheduled for it.</summary>
    public async Task<AicsArticle> GenerateFromTopicAsync(AiContentStudioSettings settings, int topicId, int slotId, int jobId, CancellationToken ct)
    {
        var topic = await _topicRepository.GetByIdAsync(topicId) ?? throw new InvalidOperationException($"Topic {topicId} not found");
        var slot = slotId > 0 ? await _slotRepository.GetByIdAsync(slotId) : null;

        topic.Status = TopicStatus.InProgress;
        topic.UpdatedOnUtc = DateTime.UtcNow;
        await _topicRepository.UpdateAsync(topic, false);

        var article = new AicsArticle
        {
            TopicId = topic.Id,
            ContentType = topic.ContentType,
            Status = ArticleStatus.Generating,
            StoreId = settings.StoreId,
            LanguageId = settings.LanguageId,
            CategoryId = topic.CategoryId,
            Title = topic.Title,
            PrimaryKeyword = topic.PrimaryKeyword,
            SecondaryKeywords = topic.SecondaryKeywords,
            SearchIntent = topic.SearchIntent,
            AuthorName = settings.AuthorName
        };
        await _articleService.InsertAsync(article);

        if (slot is not null)
        {
            slot.ArticleId = article.Id;
            slot.Status = SlotStatus.Generating;
            await _slotRepository.UpdateAsync(slot, false);
        }

        try
        {
            var (sources, claims) = await WriteAsync(settings, article, topic, jobId, ct);
            await FinishAsync(settings, article, slot, sources, claims, jobId, ct);

            topic.Status = TopicStatus.Used;
            topic.UpdatedOnUtc = DateTime.UtcNow;
            await _topicRepository.UpdateAsync(topic, false);
            return article;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            article.Status = ArticleStatus.Failed;
            article.HoldReason = AutomationLogService.Truncate(ex.Message, 1000);
            await _articleService.UpdateAsync(article);

            //the topic can be tried again later
            topic.Status = TopicStatus.Approved;
            await _topicRepository.UpdateAsync(topic, false);

            if (slot is not null)
            {
                slot.Status = SlotStatus.Planned;
                slot.ArticleId = 0;
                await _slotRepository.UpdateAsync(slot, false);
            }

            throw;
        }
    }

    /// <summary>Researches and writes; returns the research (held in memory only) for validation</summary>
    private async Task<(IList<ResearchedSource> Sources, IList<FactualClaim> Claims)> WriteAsync(AiContentStudioSettings settings, AicsArticle article, AicsTopic topic, int jobId, CancellationToken ct)
    {
        var isNews = topic.ContentType == ContentType.News;
        var sources = await _research.GatherSourcesAsync(settings, topic, article.Id, jobId, ct);
        if (isNews && sources.Count < settings.MinVerifiedSourcesNews)
            throw new InvalidOperationException($"Only {sources.Count} verifiable source(s) found for this news topic (need {settings.MinVerifiedSourcesNews}); not writing it.");

        var category = await _catalog.GetCategoryAsync(topic.CategoryId, settings.StoreId);
        var keywords = new[] { topic.PrimaryKeyword }.Concat((topic.SecondaryKeywords ?? string.Empty).Split(',')).Select(k => k.Trim()).ToList();
        var products = await _catalog.FindProductsAsync(topic.CategoryId, keywords, settings.StoreId, isNews ? 3 : 12);
        //[[post:ID]] link tokens resolve to blog posts, so only blog posts are offered as link targets
        var related = (await _catalog.GetExistingPostsAsync(settings.StoreId, settings.LanguageId, false))
            .Where(p => p.Kind == "blog")
            .Select(p => (Post: p, Score: TextSimilarity.TitleSimilarity(p.Title, topic.Title + " " + topic.PrimaryKeyword)))
            .Where(x => x.Score >= 0.12)
            .OrderByDescending(x => x.Score)
            .Take(5)
            .Select(x => x.Post)
            .ToList();

        var minWords = isNews ? settings.MinWordCountNews : settings.MinWordCountBlog;
        var (generated, raw) = await _aiService.GenerateJsonAsync<GeneratedArticle>(new AiTextRequest
        {
            Task = AiTask.Writing,
            SystemPrompt = ContentPrompts.SystemPrompt(settings),
            UserPrompt = ContentPrompts.WriteArticle(topic, topic.ContentType, category, sources, products, related, settings, minWords),
            ArticleId = article.Id,
            JobId = jobId
        }, settings, ct);
        var providers = new List<string> { $"write:{raw.Provider}/{raw.Model}" };

        if (settings.AutoSeoOptimize && !string.IsNullOrWhiteSpace(generated.BodyHtml))
        {
            try
            {
                var (edited, seoRaw) = await _aiService.GenerateJsonAsync<GeneratedArticle>(new AiTextRequest
                {
                    Task = AiTask.Seo,
                    SystemPrompt = ContentPrompts.SystemPrompt(settings),
                    UserPrompt = ContentPrompts.EditForSeo(generated, topic.PrimaryKeyword),
                    ArticleId = article.Id,
                    JobId = jobId
                }, settings, ct);

                //accept the edit only if it kept the substance (length and citations)
                if (!string.IsNullOrWhiteSpace(edited.BodyHtml)
                    && TextSimilarity.WordCount(edited.BodyHtml) >= TextSimilarity.WordCount(generated.BodyHtml) * 0.85
                    && HtmlContentProcessor.FindCitations(edited.BodyHtml).Distinct().Count() >= HtmlContentProcessor.FindCitations(generated.BodyHtml).Distinct().Count())
                {
                    edited.Claims = generated.Claims;
                    generated = edited;
                    providers.Add($"seo:{seoRaw.Provider}/{seoRaw.Model}");
                }
            }
            catch (AiProviderException ex)
            {
                await _log.WarningAsync("Generation", $"SEO pass skipped: {ex.Message}", articleId: article.Id, jobId: jobId);
            }
        }

        var productIds = products.Select(p => p.Id).ToHashSet();
        var categoryIds = category is null ? new HashSet<int>() : new HashSet<int> { category.Id };
        Apply(article, generated, sources.Count, productIds, categoryIds, related.Select(p => p.Id).ToHashSet(), settings);
        article.AiProvidersUsed = string.Join(", ", providers);

        await _articleService.UpdateAsync(article);
        await _articleService.SetSourcesAsync(article.Id, sources.Select(s => s.Source).ToList());

        return (sources, generated.Claims ?? new List<FactualClaim>());
    }

    private static void Apply(AicsArticle article, GeneratedArticle g, int sourceCount, ISet<int> productIds, ISet<int> categoryIds, ISet<int> postIds, AiContentStudioSettings settings)
    {
        var body = HtmlContentProcessor.Sanitize(g.BodyHtml);
        body = HtmlContentProcessor.RemoveInvalidTokens(body, productIds, categoryIds, postIds, settings.MaxProductLinksPerArticle);
        body = HtmlContentProcessor.RemoveInvalidCitations(body, sourceCount);

        article.Title = AutomationLogService.Truncate(g.Title?.Trim() ?? article.Title, 400);
        article.MetaTitle = AutomationLogService.Truncate(string.IsNullOrWhiteSpace(g.MetaTitle) ? article.Title : g.MetaTitle.Trim(), 400);
        article.MetaDescription = AutomationLogService.Truncate(g.MetaDescription?.Trim(), 1000);
        article.Slug = AutomationLogService.Truncate(HtmlContentProcessor.Slugify(string.IsNullOrWhiteSpace(g.Slug) ? article.Title : g.Slug), 400);
        article.PrimaryKeyword = AutomationLogService.Truncate(string.IsNullOrWhiteSpace(g.PrimaryKeyword) ? article.PrimaryKeyword : g.PrimaryKeyword, 200);
        article.SecondaryKeywords = g.SecondaryKeywords?.Count > 0 ? string.Join(", ", g.SecondaryKeywords) : article.SecondaryKeywords;
        article.SearchIntent = string.IsNullOrWhiteSpace(g.SearchIntent) ? article.SearchIntent : g.SearchIntent;
        article.Summary = HtmlContentProcessor.ToPlainText(g.Summary);
        article.BodyHtml = body;
        article.FaqJson = JsonSerializer.Serialize(g.Faq ?? new List<FaqItem>());
        article.Tags = string.Join(", ", (g.Tags ?? new List<string>()).Select(t => t.Replace(",", " ").Trim()).Where(t => t.Length > 0).Take(8));
        article.CallToAction = HtmlContentProcessor.ToPlainText(g.CallToAction);
        article.ImagePrompt = g.ImagePrompt;
        article.FeaturedImageAlt = AutomationLogService.Truncate(g.ImageAlt, 400);
        article.RelatedProductIds = string.Join(",", HtmlContentProcessor.FindTokens(body).Where(t => t.Kind == "product").Select(t => t.Id).Distinct());
        article.ArticleKind = (g.ArticleKind ?? string.Empty).ToLowerInvariant() switch
        {
            "factual_summary" => ArticleKind.FactualSummary,
            "analysis" => ArticleKind.Analysis,
            "commentary" => ArticleKind.Commentary,
            _ => article.IsNews ? ArticleKind.FactualSummary : ArticleKind.Informational
        };
        article.ContentHash = Research.SourceService.Hash(HtmlContentProcessor.ToPlainText(body));
    }

    /// <summary>Validates, adds the image, and moves the article to Held, PendingReview or Scheduled</summary>
    private const string HeldSlotNotePrefix = "Held draft";

    private async Task FinishAsync(AiContentStudioSettings settings, AicsArticle article, AicsScheduleSlot slot,
        IList<ResearchedSource> sources, IList<FactualClaim> claims, int jobId, CancellationToken ct)
    {
        var report = await _validator.ValidateAsync(settings, article, sources, claims, jobId, ct);
        ContentValidator.ApplyReport(article, report);

        var autonomous = settings.PublishingMode == PublishingMode.Autonomous && settings.AutoPublish;
        if (settings.AutoGenerateImages && article.FeaturedPictureId == 0 && (report.Passed || !autonomous))
        {
            try
            {
                article.FeaturedPictureId = await _imageService.GenerateFeaturedImageAsync(settings, article, jobId, ct);
            }
            catch (Exception ex) when (ex is AiProviderException or BudgetExceededException or InvalidOperationException)
            {
                await _log.WarningAsync("Images", $"Featured image not generated: {ex.Message}", articleId: article.Id, jobId: jobId);
            }
        }

        if (!report.Passed)
        {
            article.Status = ArticleStatus.Held;
            await _log.WarningAsync("Validation", $"Held for review: {article.HoldReason}", articleId: article.Id, jobId: jobId);
            await _notifications.PendingReviewAsync(settings, article.Title, $"Held because: {article.HoldReason}");
        }
        else if (autonomous && slot is not null)
        {
            article.Status = ArticleStatus.Scheduled;
            article.ScheduledForUtc = slot.PlannedForUtc;
            await _log.AuditAsync(nameof(AicsArticle), article.Id, ApprovalAction.Scheduled, 0, "Passed all checks; scheduled automatically");
        }
        else
        {
            article.Status = ArticleStatus.PendingReview;
            article.ScheduledForUtc = slot?.PlannedForUtc;
            await _notifications.PendingReviewAsync(settings, article.Title, "Passed automatic checks; review mode requires approval.");
        }

        article.GenerationCostUsd = await _usageService.GetArticleSpendAsync(article.Id);
        await _articleService.UpdateAsync(article);

        if (slot is not null)
        {
            if (article.Status == ArticleStatus.Held && autonomous)
            {
                //the held draft waits for an editor; the slot gets one replacement attempt so the calendar is not left empty,
                //and is skipped if that is held too (a model that keeps failing must not keep spending the budget)
                if (slot.Note?.StartsWith(HeldSlotNotePrefix, StringComparison.Ordinal) == true)
                {
                    slot.Status = SlotStatus.Skipped;
                    slot.Note = AutomationLogService.Truncate($"Skipped: replacement #{article.Id} was also held. {slot.Note}", 400);
                }
                else
                {
                    slot.Status = SlotStatus.Planned;
                    slot.Note = $"{HeldSlotNotePrefix} #{article.Id}; writing a replacement";
                    slot.ArticleId = 0;
                }
            }
            else
                slot.Status = SlotStatus.Filled;

            await _slotRepository.UpdateAsync(slot, false);
        }

        await _log.InfoAsync("Generation", $"Article \"{article.Title}\" ready: {article.Status}", article.Id, jobId);
    }

    /// <summary>Rewrites an article following an editor's instructions, then re-validates it</summary>
    public async Task RewriteAsync(AiContentStudioSettings settings, AicsArticle article, string instructions, int customerId, int jobId, CancellationToken ct)
    {
        var current = new GeneratedArticle
        {
            Title = article.Title,
            MetaTitle = article.MetaTitle,
            MetaDescription = article.MetaDescription,
            Slug = article.Slug,
            PrimaryKeyword = article.PrimaryKeyword,
            SecondaryKeywords = (article.SecondaryKeywords ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(),
            SearchIntent = article.SearchIntent,
            Summary = article.Summary,
            BodyHtml = article.BodyHtml,
            Faq = HtmlContentProcessor.ParseFaq(article.FaqJson),
            Tags = (article.Tags ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(),
            CallToAction = article.CallToAction,
            ImagePrompt = article.ImagePrompt,
            ImageAlt = article.FeaturedImageAlt
        };

        var (revised, _) = await _aiService.GenerateJsonAsync<GeneratedArticle>(new AiTextRequest
        {
            Task = AiTask.Editing,
            SystemPrompt = ContentPrompts.SystemPrompt(settings),
            UserPrompt = ContentPrompts.Rewrite(current, instructions),
            ArticleId = article.Id,
            JobId = jobId
        }, settings, ct);

        var sources = await _articleService.GetSourcesAsync(article.Id);
        var productIds = ResearchService.ParseIds(article.RelatedProductIds);
        foreach (var t in HtmlContentProcessor.FindTokens(article.BodyHtml).Where(t => t.Kind == "product"))
            productIds.Add(t.Id);
        var postIds = HtmlContentProcessor.FindTokens(article.BodyHtml).Where(t => t.Kind == "post").Select(t => t.Id).ToHashSet();
        var categoryIds = new HashSet<int> { article.CategoryId };

        var kind = article.ArticleKind;
        Apply(article, revised, sources.Count, productIds, categoryIds, postIds, settings);
        article.ArticleKind = kind;
        await _articleService.UpdateAsync(article, $"AI rewrite: {instructions}", customerId);
        await _log.AuditAsync(nameof(AicsArticle), article.Id, ApprovalAction.Regenerated, customerId, instructions);

        await RevalidateAsync(settings, article, jobId, ct);
    }

    /// <summary>Re-reads the article's sources and runs every check again (used after edits)</summary>
    public async Task<ValidationReport> RevalidateAsync(AiContentStudioSettings settings, AicsArticle article, int jobId, CancellationToken ct)
    {
        var feeds = await _sourceService.GetFeedsAsync();
        var researched = new List<ResearchedSource>();
        foreach (var source in await _articleService.GetSourcesAsync(article.Id))
        {
            var refreshed = await _sourceService.VerifyAsync(source.Url, source.SourceType, feeds, ct, source.SourceFeedId);
            //a source that can no longer be read still counts as cited, but unverified
            researched.Add(refreshed ?? new ResearchedSource { Source = new AicsSource { Id = source.Id, Url = source.Url, Title = source.Title, Publisher = source.Publisher, PublishedOnUtc = source.PublishedOnUtc, IsVerified = false } });
        }

        var report = await _validator.ValidateAsync(settings, article, researched, null, jobId, ct);
        ContentValidator.ApplyReport(article, report);
        if (!report.Passed && article.Status is ArticleStatus.Scheduled or ArticleStatus.Approved or ArticleStatus.PendingReview)
            article.Status = ArticleStatus.Held;
        else if (report.Passed && article.Status == ArticleStatus.Held)
            article.Status = ArticleStatus.PendingReview;

        article.GenerationCostUsd = await _usageService.GetArticleSpendAsync(article.Id);
        await _articleService.UpdateAsync(article);
        return report;
    }

    public async Task RegenerateImageAsync(AiContentStudioSettings settings, AicsArticle article, int jobId, CancellationToken ct)
    {
        article.FeaturedPictureId = await _imageService.GenerateFeaturedImageAsync(settings, article, jobId, ct);
        await _articleService.UpdateAsync(article);
    }
}
