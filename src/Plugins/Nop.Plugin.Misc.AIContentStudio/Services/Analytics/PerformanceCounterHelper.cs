using LinqToDB;
using Nop.Plugin.Misc.AIContentStudio.Domain;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Analytics;

/// <summary>Atomic counter increments (kept apart because the LinqToDB namespace clashes with nopCommerce's LINQ extensions)</summary>
internal static class PerformanceCounterHelper
{
    public static Task<int> IncrementAsync(IQueryable<AicsArticlePerformance> table, int articleId, DateTime day, bool productClick) =>
        productClick
            ? table.Where(p => p.ArticleId == articleId && p.DateUtc == day && p.SourceId == (int)PerformanceSource.Internal)
                .Set(p => p.ProductClicks, p => p.ProductClicks + 1).UpdateAsync()
            : table.Where(p => p.ArticleId == articleId && p.DateUtc == day && p.SourceId == (int)PerformanceSource.Internal)
                .Set(p => p.Views, p => p.Views + 1).UpdateAsync();
}
