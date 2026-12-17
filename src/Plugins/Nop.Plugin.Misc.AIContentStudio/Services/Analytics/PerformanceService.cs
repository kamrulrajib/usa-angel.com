using System.Text.Json;
using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Analytics;

public class ArticlePerformanceSummary
{
    public int ArticleId { get; set; }
    public string Title { get; set; }
    public int CategoryId { get; set; }
    public DateTime? PublishedOnUtc { get; set; }
    public int Views { get; set; }
    public int ProductClicks { get; set; }
    public int Impressions { get; set; }
    public int Clicks { get; set; }
    public decimal AveragePosition { get; set; }
    public int Conversions { get; set; }
}

/// <summary>
/// Article performance from three places: the studio's own view and product-click counters, Google Search Console
/// and GA4. The planner uses it to favour categories and topics that readers respond to.
/// </summary>
public class PerformanceService
{
    private readonly AutomationLogService _log;
    private readonly CatalogContextService _catalog;
    private readonly GoogleApiClient _google;
    private readonly IRepository<AicsArticle> _articleRepository;
    private readonly IRepository<AicsArticlePerformance> _performanceRepository;

    public PerformanceService(AutomationLogService log,
        CatalogContextService catalog,
        GoogleApiClient google,
        IRepository<AicsArticle> articleRepository,
        IRepository<AicsArticlePerformance> performanceRepository)
    {
        _log = log;
        _catalog = catalog;
        _google = google;
        _articleRepository = articleRepository;
        _performanceRepository = performanceRepository;
    }

    public async Task RecordAsync(int articleId, bool productClick)
    {
        var day = DateTime.UtcNow.Date;
        if (await PerformanceCounterHelper.IncrementAsync(_performanceRepository.Table, articleId, day, productClick) > 0)
            return;

        await _performanceRepository.InsertAsync(new AicsArticlePerformance
        {
            ArticleId = articleId,
            DateUtc = day,
            Source = PerformanceSource.Internal,
            Views = productClick ? 0 : 1,
            ProductClicks = productClick ? 1 : 0
        }, false);
    }

    public async Task<IList<ArticlePerformanceSummary>> GetSummariesAsync(int days)
    {
        var since = DateTime.UtcNow.Date.AddDays(-days);
        var rows = await _performanceRepository.Table.Where(p => p.DateUtc >= since).ToListAsync();
        var articleIds = rows.Select(r => r.ArticleId).Distinct().ToList();
        var articles = await _articleRepository.Table.Where(a => a.StatusId == (int)ArticleStatus.Published || articleIds.Contains(a.Id)).ToListAsync();

        return articles.Select(a =>
        {
            var mine = rows.Where(r => r.ArticleId == a.Id).ToList();
            var gsc = mine.Where(r => r.Source == PerformanceSource.SearchConsole).ToList();
            var ga = mine.Where(r => r.Source == PerformanceSource.GoogleAnalytics).ToList();
            var own = mine.Where(r => r.Source == PerformanceSource.Internal).ToList();
            var impressions = gsc.Sum(r => r.Impressions);
            return new ArticlePerformanceSummary
            {
                ArticleId = a.Id,
                Title = a.Title,
                CategoryId = a.CategoryId,
                PublishedOnUtc = a.PublishedOnUtc,
                //GA4 views are preferred when available; otherwise the studio's own counter
                Views = ga.Count > 0 ? ga.Sum(r => r.Views) : own.Sum(r => r.Views),
                ProductClicks = own.Sum(r => r.ProductClicks),
                Impressions = impressions,
                Clicks = gsc.Sum(r => r.Clicks),
                AveragePosition = impressions == 0 ? 0 : Math.Round(gsc.Sum(r => r.AveragePosition * r.Impressions) / impressions, 1),
                Conversions = ga.Sum(r => r.Conversions)
            };
        }).OrderByDescending(s => s.Clicks + s.Views / 10 + s.ProductClicks).ToList();
    }

    public async Task<IList<string>> GetTopArticleTitlesAsync(int days, int max) =>
        (await GetSummariesAsync(days)).Where(s => s.Views + s.Clicks > 0).Take(max).Select(s => s.Title).ToList();

    public async Task<IList<string>> GetTopQueriesAsync(int days, int max)
    {
        var since = DateTime.UtcNow.Date.AddDays(-days);
        var json = await _performanceRepository.Table
            .Where(p => p.SourceId == (int)PerformanceSource.SearchConsole && p.DateUtc >= since && p.TopQueriesJson != null)
            .Select(p => p.TopQueriesJson)
            .ToListAsync();

        return json.SelectMany(j => JsonSerializer.Deserialize<List<string>>(j) ?? new List<string>())
            .GroupBy(q => q, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Take(max)
            .Select(g => g.Key)
            .ToList();
    }

    /// <summary>Per category: average engagement per article relative to the site average (1.0 = average)</summary>
    public async Task<Dictionary<int, double>> GetCategoryPerformanceIndexAsync(int days)
    {
        var summaries = (await GetSummariesAsync(days)).Where(s => s.PublishedOnUtc.HasValue).ToList();
        if (summaries.Count < 5)
            return new Dictionary<int, double>();

        static double Score(ArticlePerformanceSummary s) => s.Clicks * 3 + s.Views + s.ProductClicks * 5 + s.Conversions * 20;
        var average = summaries.Average(Score);
        if (average <= 0)
            return new Dictionary<int, double>();

        return summaries.GroupBy(s => s.CategoryId).ToDictionary(g => g.Key, g => g.Average(Score) / average);
    }

    /// <summary>Pulls the last days of Search Console and GA4 data for published articles</summary>
    public async Task SyncAsync(AiContentStudioSettings settings, CancellationToken ct)
    {
        var published = await _articleRepository.Table.Where(a => a.StatusId == (int)ArticleStatus.Published && a.Slug != null).ToListAsync();
        if (published.Count == 0)
            return;

        var store = await _catalog.GetStoreAsync(settings.StoreId);
        var baseUrl = CatalogContextService.StoreBaseUrl(store);
        var byPath = published.GroupBy(a => "/" + a.Slug.Trim('/')).ToDictionary(g => g.Key.ToLowerInvariant(), g => g.First());
        AicsArticle Match(string pageOrPath)
        {
            var path = Uri.TryCreate(pageOrPath, UriKind.Absolute, out var uri) ? uri.AbsolutePath : pageOrPath.Split('?')[0];
            return byPath.GetValueOrDefault(path.TrimEnd('/').ToLowerInvariant());
        }

        //Search Console data lags about two days
        var to = DateTime.UtcNow.Date.AddDays(-2);
        var from = to.AddDays(-6);

        if (_google.IsSearchConsoleConfigured(settings))
        {
            try
            {
                var daily = await _google.GetSearchRowsAsync(settings, from, to, false, ct);
                var queries = await _google.GetSearchRowsAsync(settings, from, to, true, ct);
                foreach (var group in daily.Where(r => r.Page.StartsWith(baseUrl, StringComparison.OrdinalIgnoreCase) || r.Page.StartsWith("/")).GroupBy(r => (Article: Match(r.Page), r.Date)))
                {
                    if (group.Key.Article is null)
                        continue;

                    var top = queries.Where(q => Match(q.Page)?.Id == group.Key.Article.Id).OrderByDescending(q => q.Clicks).ThenByDescending(q => q.Impressions).Take(10).Select(q => q.Query).ToList();
                    var impressions = group.Sum(r => r.Impressions);
                    await UpsertAsync(group.Key.Article.Id, group.Key.Date, PerformanceSource.SearchConsole, p =>
                    {
                        p.Impressions = impressions;
                        p.Clicks = group.Sum(r => r.Clicks);
                        p.AveragePosition = impressions == 0 ? 0 : group.Sum(r => r.Position * r.Impressions) / impressions;
                        p.TopQueriesJson = JsonSerializer.Serialize(top);
                    });
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await _log.WarningAsync("Analytics", $"Search Console sync failed: {ex.Message}");
            }
        }

        if (_google.IsAnalyticsConfigured(settings))
        {
            try
            {
                foreach (var row in await _google.GetAnalyticsRowsAsync(settings, DateTime.UtcNow.Date.AddDays(-7), DateTime.UtcNow.Date.AddDays(-1), ct))
                {
                    var article = Match(row.PagePath);
                    if (article is not null)
                        await UpsertAsync(article.Id, row.Date, PerformanceSource.GoogleAnalytics, p =>
                        {
                            p.Views = row.Views;
                            p.Conversions = row.KeyEvents;
                        });
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await _log.WarningAsync("Analytics", $"GA4 sync failed: {ex.Message}");
            }
        }
    }

    private async Task UpsertAsync(int articleId, DateTime date, PerformanceSource source, Action<AicsArticlePerformance> apply)
    {
        var day = date.Date;
        var row = await _performanceRepository.Table.FirstOrDefaultAsync(p => p.ArticleId == articleId && p.DateUtc == day && p.SourceId == (int)source);
        var isNew = row is null;
        row ??= new AicsArticlePerformance { ArticleId = articleId, DateUtc = day, Source = source };
        apply(row);
        if (isNew)
            await _performanceRepository.InsertAsync(row, false);
        else
            await _performanceRepository.UpdateAsync(row, false);
    }
}
