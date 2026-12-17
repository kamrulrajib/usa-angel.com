using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Nop.Core;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;
using Nop.Plugin.Misc.AIContentStudio.Services.Content;
using Nop.Services.Catalog;
using Nop.Services.Configuration;
using Nop.Services.Helpers;
using Nop.Services.Media;
using Nop.Services.Security;
using Nop.Services.Stores;
using Nop.Web.Factories;
using Nop.Web.Framework.Components;
using Nop.Web.Framework.Mvc.Routing;
using Nop.Web.Models.Blogs;

namespace Nop.Plugin.Misc.AIContentStudio.Components;

/// <summary>Finds the studio article behind the blog post or news item being viewed (from the route), if any</summary>
public static class ArticleRouteResolver
{
    public static async Task<AicsArticle> ResolveAsync(ViewComponent component, ArticleService articleService)
    {
        var values = component.HttpContext?.Request.RouteValues;
        if (values is null)
            return null;

        var controller = values.GetValueOrDefault("controller") as string;
        var action = values.GetValueOrDefault("action") as string;

        if (controller == "Blog" && action == "BlogPost" && int.TryParse(values.GetValueOrDefault(NopRoutingDefaults.RouteValue.BlogPostId)?.ToString(), out var blogPostId))
            return await articleService.GetByBlogPostIdAsync(blogPostId);

        if (controller == "News" && action == "NewsItem" && int.TryParse(values.GetValueOrDefault("newsItemId")?.ToString(), out var newsItemId))
            return await articleService.GetByNewsItemIdAsync(newsItemId);

        return null;
    }
}

/// <summary>
/// Adds BlogPosting / NewsArticle, BreadcrumbList and FAQPage structured data (JSON-LD) to studio articles.
/// Rendered in the head_html_tag widget zone.
/// </summary>
public class AicsStructuredDataViewComponent : NopViewComponent
{
    private readonly ArticleService _articleService;
    private readonly IPictureService _pictureService;
    private readonly ISettingService _settingService;
    private readonly IStoreContext _storeContext;
    private readonly IWebHelper _webHelper;

    public AicsStructuredDataViewComponent(ArticleService articleService, IPictureService pictureService,
        ISettingService settingService, IStoreContext storeContext, IWebHelper webHelper)
    {
        _articleService = articleService;
        _pictureService = pictureService;
        _settingService = settingService;
        _storeContext = storeContext;
        _webHelper = webHelper;
    }

    public async Task<IViewComponentResult> InvokeAsync(string widgetZone, object additionalData)
    {
        var settings = await _settingService.LoadSettingAsync<AiContentStudioSettings>();
        if (!settings.OutputStructuredData)
            return Content(string.Empty);

        var article = await ArticleRouteResolver.ResolveAsync(this, _articleService);
        if (article is null || article.Status != ArticleStatus.Published)
            return Content(string.Empty);

        var store = await _storeContext.GetCurrentStoreAsync();
        var baseUrl = CatalogContextService.StoreBaseUrl(store);
        var pageUrl = _webHelper.GetThisPageUrl(false);
        var organization = new JsonObject { ["@type"] = "Organization", ["name"] = store.Name, ["url"] = baseUrl };

        var main = new JsonObject
        {
            ["@type"] = article.IsNews ? "NewsArticle" : "BlogPosting",
            ["headline"] = article.Title,
            ["description"] = article.MetaDescription,
            ["mainEntityOfPage"] = new JsonObject { ["@type"] = "WebPage", ["@id"] = pageUrl },
            ["datePublished"] = article.PublishedOnUtc?.ToString("o"),
            ["dateModified"] = article.UpdatedOnUtc.ToString("o"),
            ["author"] = new JsonObject { ["@type"] = "Organization", ["name"] = article.AuthorName ?? settings.AuthorName, ["url"] = baseUrl },
            ["publisher"] = organization,
            ["inLanguage"] = "en-US"
        };
        if (!string.IsNullOrWhiteSpace(article.Tags))
            main["keywords"] = article.Tags;
        if (article.FeaturedPictureId > 0)
            main["image"] = new JsonArray(await _pictureService.GetPictureUrlAsync(article.FeaturedPictureId, 1200, false, baseUrl));

        var section = article.IsNews ? ("News", baseUrl + "news") : ("Blog", baseUrl + "blog");
        var graph = new JsonArray
        {
            main,
            new JsonObject
            {
                ["@type"] = "BreadcrumbList",
                ["itemListElement"] = new JsonArray
                {
                    new JsonObject { ["@type"] = "ListItem", ["position"] = 1, ["name"] = "Home", ["item"] = baseUrl },
                    new JsonObject { ["@type"] = "ListItem", ["position"] = 2, ["name"] = section.Item1, ["item"] = section.Item2 },
                    new JsonObject { ["@type"] = "ListItem", ["position"] = 3, ["name"] = article.Title, ["item"] = pageUrl }
                }
            }
        };

        var faq = HtmlContentProcessor.ParseFaq(article.FaqJson);
        if (faq.Count > 0)
        {
            graph.Add(new JsonObject
            {
                ["@type"] = "FAQPage",
                ["mainEntity"] = new JsonArray(faq.Select(f => (JsonNode)new JsonObject
                {
                    ["@type"] = "Question",
                    ["name"] = f.Question,
                    ["acceptedAnswer"] = new JsonObject { ["@type"] = "Answer", ["text"] = f.Answer }
                }).ToArray())
            });
        }

        var json = new JsonObject { ["@context"] = "https://schema.org", ["@graph"] = graph }
            .ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Default });

        //JavaScriptEncoder.Default escapes <, > and & so the JSON cannot break out of the script element
        return View("~/Plugins/Misc.AIContentStudio/Views/Public/StructuredData.cshtml", json);
    }
}

/// <summary>
/// "Products mentioned in this article": real product boxes rendered by the theme with live price and availability.
/// Rendered in the blogpost_page_before_comments widget zone.
/// </summary>
public class AicsProductCardsViewComponent : NopViewComponent
{
    private readonly ArticleService _articleService;
    private readonly IAclService _aclService;
    private readonly IProductModelFactory _productModelFactory;
    private readonly IProductService _productService;
    private readonly ISettingService _settingService;
    private readonly IStoreContext _storeContext;
    private readonly IStoreMappingService _storeMappingService;

    public AicsProductCardsViewComponent(ArticleService articleService, IAclService aclService, IProductModelFactory productModelFactory,
        IProductService productService, ISettingService settingService, IStoreContext storeContext, IStoreMappingService storeMappingService)
    {
        _articleService = articleService;
        _aclService = aclService;
        _storeMappingService = storeMappingService;
        _productModelFactory = productModelFactory;
        _productService = productService;
        _settingService = settingService;
        _storeContext = storeContext;
    }

    public async Task<IViewComponentResult> InvokeAsync(string widgetZone, object additionalData)
    {
        var settings = await _settingService.LoadSettingAsync<AiContentStudioSettings>();
        if (!settings.ShowProductCardsWidget || additionalData is not BlogPostModel post)
            return Content(string.Empty);

        var article = await _articleService.GetByBlogPostIdAsync(post.Id);
        if (article is null || string.IsNullOrEmpty(article.RelatedProductIds))
            return Content(string.Empty);

        var ids = Services.Research.ResearchService.ParseIds(article.RelatedProductIds).Take(settings.MaxProductLinksPerArticle).ToArray();
        var store = await _storeContext.GetCurrentStoreAsync();
        var products = (await _productService.GetProductsByIdsAsync(ids))
            .Where(p => p.Published && !p.Deleted && p.VisibleIndividually)
            .ToList();
        //respect ACL, store mapping and availability dates exactly like the catalog does
        var visible = new List<Nop.Core.Domain.Catalog.Product>();
        foreach (var p in products)
            if (_productService.ProductIsAvailable(p) && await _aclService.AuthorizeAsync(p) && await _storeMappingService.AuthorizeAsync(p, store.Id))
                visible.Add(p);

        if (visible.Count == 0)
            return Content(string.Empty);

        var models = (await _productModelFactory.PrepareProductOverviewModelsAsync(visible)).ToList();
        return View("~/Plugins/Misc.AIContentStudio/Views/Public/ProductCards.cshtml", models);
    }
}

/// <summary>Counts article views and clicks on product links (body_end_html_tag_before zone)</summary>
public class AicsTrackingViewComponent : NopViewComponent
{
    private readonly ArticleService _articleService;

    public AicsTrackingViewComponent(ArticleService articleService)
    {
        _articleService = articleService;
    }

    public async Task<IViewComponentResult> InvokeAsync(string widgetZone, object additionalData)
    {
        var article = await ArticleRouteResolver.ResolveAsync(this, _articleService);
        if (article is null || article.Status != ArticleStatus.Published)
            return Content(string.Empty);

        return View("~/Plugins/Misc.AIContentStudio/Views/Public/Tracking.cshtml", article.Id);
    }
}
