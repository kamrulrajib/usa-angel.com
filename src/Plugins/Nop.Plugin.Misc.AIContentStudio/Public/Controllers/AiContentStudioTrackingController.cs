using Microsoft.AspNetCore.Mvc;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Analytics;
using Nop.Plugin.Misc.AIContentStudio.Services.Content;
using Nop.Web.Framework.Controllers;

namespace Nop.Plugin.Misc.AIContentStudio.Public.Controllers;

/// <summary>Receives the view / product-click beacons from article pages. Stores no personal data.</summary>
public class AiContentStudioTrackingController : BasePluginController
{
    private readonly ArticleService _articleService;
    private readonly PerformanceService _performanceService;

    public AiContentStudioTrackingController(ArticleService articleService, PerformanceService performanceService)
    {
        _articleService = articleService;
        _performanceService = performanceService;
    }

    [HttpPost]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> Track([FromForm(Name = "a")] int articleId, [FromForm(Name = "t")] string type)
    {
        //ignore bots and anything that is not a published studio article
        var userAgent = Request.Headers.UserAgent.ToString();
        if (articleId <= 0 || string.IsNullOrEmpty(userAgent) || userAgent.Contains("bot", StringComparison.OrdinalIgnoreCase))
            return NoContent();

        var article = await _articleService.GetByIdAsync(articleId);
        if (article?.Status == ArticleStatus.Published)
            await _performanceService.RecordAsync(article.Id, type == "product");

        return NoContent();
    }
}
