using Nop.Core.Domain.Blogs;
using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;
using Nop.Plugin.Misc.AIContentStudio.Services.Content;
using Nop.Plugin.Misc.AIContentStudio.Services.Research;
using Nop.Services.Blogs;
using Nop.Services.Media;
using Nop.Services.Seo;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Publishing;

/// <summary>
/// Turns a studio article into a live nopCommerce blog post or news item. Uses the platform's own services
/// (IBlogService, the News plugin, IUrlRecordService), so caching, sitemaps, RSS and SEO URLs behave exactly
/// as for hand-written posts.
/// </summary>
public class PublishingService
{
    private readonly ArticleService _articleService;
    private readonly AutomationLogService _log;
    private readonly CatalogContextService _catalog;
    private readonly IBlogService _blogService;
    private readonly IPictureService _pictureService;
    private readonly IRepository<AicsScheduleSlot> _slotRepository;
    private readonly IUrlRecordService _urlRecordService;
    private readonly NewsPublisher _newsPublisher;

    public PublishingService(ArticleService articleService,
        AutomationLogService log,
        CatalogContextService catalog,
        IBlogService blogService,
        IPictureService pictureService,
        IRepository<AicsScheduleSlot> slotRepository,
        IUrlRecordService urlRecordService,
        NewsPublisher newsPublisher)
    {
        _articleService = articleService;
        _log = log;
        _catalog = catalog;
        _blogService = blogService;
        _pictureService = pictureService;
        _slotRepository = slotRepository;
        _urlRecordService = urlRecordService;
        _newsPublisher = newsPublisher;
    }

    /// <summary>
    /// Publishes the article. Automation may only publish articles that passed validation and are Scheduled/Approved;
    /// a person with publish permission (<paramref name="customerId"/> &gt; 0) may override a hold explicitly.
    /// </summary>
    public async Task PublishAsync(AiContentStudioSettings settings, AicsArticle article, int customerId, bool overrideHold = false)
    {
        var automated = customerId == 0;
        if (automated && (!article.PassedValidation || article.Status is not (ArticleStatus.Scheduled or ArticleStatus.Approved)))
            throw new InvalidOperationException($"Article {article.Id} is {article.Status} and did not pass validation; automation will not publish it.");
        if (!automated && !article.PassedValidation && !overrideHold)
            throw new InvalidOperationException("This article has not passed validation. Use 'Publish anyway' to override after reviewing it.");
        if (string.IsNullOrWhiteSpace(article.BodyHtml))
            throw new InvalidOperationException("The article has no body.");

        var html = await RenderAsync(settings, article);
        var keywords = string.Join(", ", new[] { article.PrimaryKeyword, article.SecondaryKeywords }.Where(k => !string.IsNullOrWhiteSpace(k)));
        var publishedOn = DateTime.UtcNow;

        if (article.IsNews)
        {
            if (!settings.PublishNews || !await _newsPublisher.IsAvailableAsync())
                throw new InvalidOperationException("News publishing is off or the News plugin (Misc.News) is not installed.");

            var (newsId, newsSeName) = await _newsPublisher.SaveAsync(article.NewsItemId, new NewsPublisher.NewsContent(
                ResolveLanguage(settings, article), article.Title, article.Summary, html, article.MetaTitle, article.MetaDescription,
                keywords, article.Slug, settings.AllowCommentsOnPosts, publishedOn));
            article.NewsItemId = newsId;
            article.Slug = newsSeName;
        }
        else
        {
            var post = article.BlogPostId > 0 ? await _blogService.GetBlogPostByIdAsync(article.BlogPostId) : null;
            if (post is null)
            {
                //a retry after a crash must not create a second copy
                var recent = await _blogService.GetAllBlogPostsAsync(0, 0, publishedOn.AddDays(-2), null, 0, 20, true, article.Title);
                post = recent.FirstOrDefault(p => p.Title == article.Title);
            }

            var isNew = post is null;
            post ??= new BlogPost { CreatedOnUtc = publishedOn };
            post.LanguageId = ResolveLanguage(settings, article);
            post.Title = article.Title;
            post.Body = html;
            post.BodyOverview = article.Summary;
            post.AllowComments = settings.AllowCommentsOnPosts;
            post.Tags = article.Tags;
            post.StartDateUtc = isNew ? publishedOn : post.StartDateUtc ?? publishedOn;
            post.EndDateUtc = null;
            post.MetaTitle = article.MetaTitle;
            post.MetaDescription = article.MetaDescription;
            post.MetaKeywords = keywords;
            post.IncludeInSitemap = true;
            post.LimitedToStores = false;

            if (isNew)
                await _blogService.InsertBlogPostAsync(post);
            else
                await _blogService.UpdateBlogPostAsync(post);

            //record the link immediately so a crash below cannot lead to a duplicate post
            article.BlogPostId = post.Id;
            await _articleService.UpdateAsync(article);

            var seName = await _urlRecordService.ValidateSeNameAsync(post, article.Slug, post.Title, true);
            await _urlRecordService.SaveSlugAsync(post, seName, 0);
            article.Slug = seName;
        }

        var wasPublished = article.Status == ArticleStatus.Published;
        article.Status = ArticleStatus.Published;
        article.PublishedOnUtc ??= publishedOn;
        article.ScheduledForUtc ??= publishedOn;
        await _articleService.UpdateAsync(article);

        var slot = _slotRepository.Table.FirstOrDefault(s => s.ArticleId == article.Id);
        if (slot is not null)
        {
            slot.Status = SlotStatus.Published;
            await _slotRepository.UpdateAsync(slot, false);
        }

        await _log.AuditAsync(nameof(AicsArticle), article.Id, ApprovalAction.Published, customerId,
            wasPublished ? "Republished after changes" : automated ? "Published automatically" : overrideHold && !article.PassedValidation ? "Published with hold overridden" : "Published");
        await _log.InfoAsync("Publishing", $"Published \"{article.Title}\"", article.Id);
    }

    public async Task UnpublishAsync(AicsArticle article, int customerId, string reason)
    {
        if (article.BlogPostId > 0 && await _blogService.GetBlogPostByIdAsync(article.BlogPostId) is { } post)
        {
            //ending the post's availability hides it everywhere without deleting it
            post.EndDateUtc = DateTime.UtcNow;
            await _blogService.UpdateBlogPostAsync(post);
        }

        if (article.NewsItemId > 0)
            await _newsPublisher.UnpublishAsync(article.NewsItemId);

        await _articleService.ChangeStatusAsync(article, ArticleStatus.Archived, ApprovalAction.Archived, customerId, reason);
    }

    private static int ResolveLanguage(AiContentStudioSettings settings, AicsArticle article) =>
        article.LanguageId > 0 ? article.LanguageId : settings.LanguageId;

    /// <summary>Final HTML with live product/category/post URLs, citations, FAQ and sources</summary>
    public async Task<string> RenderAsync(AiContentStudioSettings settings, AicsArticle article)
    {
        var store = await _catalog.GetStoreAsync(settings.StoreId);
        var tokens = HtmlContentProcessor.FindTokens(article.BodyHtml).ToList();

        var productUrls = (await _catalog.GetProductsByIdsAsync(tokens.Where(t => t.Kind == "product").Select(t => t.Id), store.Id))
            .ToDictionary(p => p.Id, p => p.Url);

        var categoryUrls = new Dictionary<int, string>();
        foreach (var id in tokens.Where(t => t.Kind == "category").Select(t => t.Id).Distinct())
            if (await _catalog.GetCategoryAsync(id, store.Id) is { } c)
                categoryUrls[id] = c.Url;

        var postUrls = new Dictionary<int, string>();
        foreach (var id in tokens.Where(t => t.Kind == "post").Select(t => t.Id).Distinct())
            if (await _blogService.GetBlogPostByIdAsync(id) is { } p && _blogService.BlogPostIsAvailable(p))
                postUrls[id] = CatalogContextService.StoreBaseUrl(store) + await _urlRecordService.GetSeNameAsync(p);

        string imageUrl = null;
        if (article.FeaturedPictureId > 0)
            imageUrl = await _pictureService.GetPictureUrlAsync(article.FeaturedPictureId, 1200, false, CatalogContextService.StoreBaseUrl(store));

        return HtmlContentProcessor.RenderForPublishing(new HtmlContentProcessor.RenderContext
        {
            Article = article,
            Sources = await _articleService.GetSourcesAsync(article.Id),
            ProductUrls = productUrls,
            CategoryUrls = categoryUrls,
            PostUrls = postUrls,
            FeaturedImageUrl = imageUrl,
            EmbedFeaturedImage = settings.EmbedFeaturedImageInBody,
            UtmCampaignPrefix = settings.UtmCampaignPrefix,
            DisclosureText = settings.DisclosureText
        });
    }
}
