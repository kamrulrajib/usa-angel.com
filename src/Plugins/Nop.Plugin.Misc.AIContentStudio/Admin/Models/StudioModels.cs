using Microsoft.AspNetCore.Mvc.Rendering;
using Nop.Core;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Analytics;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;
using Nop.Plugin.Misc.AIContentStudio.Services.Content;

namespace Nop.Plugin.Misc.AIContentStudio.Admin.Models;

public class DashboardModel
{
    public Dictionary<ArticleStatus, int> BlogCounts { get; set; } = new();
    public Dictionary<ArticleStatus, int> NewsCounts { get; set; } = new();
    public int TotalBlogPostsOnSite { get; set; }
    public int TopicsAwaitingApproval { get; set; }
    public decimal SpendToday { get; set; }
    public decimal SpendThisMonth { get; set; }
    public decimal DailyBudget { get; set; }
    public decimal MonthlyBudget { get; set; }
    public Dictionary<JobStatus, int> JobCounts { get; set; } = new();
    public bool AutomationEnabled { get; set; }
    public bool AutomationPaused { get; set; }
    public PublishingMode Mode { get; set; }
    public bool ProviderConfigured { get; set; }
    public bool NewsPluginAvailable { get; set; }
    public IList<AicsScheduleSlot> UpcomingSlots { get; set; } = new List<AicsScheduleSlot>();
    public IList<AicsArticle> PendingArticles { get; set; } = new List<AicsArticle>();
    public IList<AicsAutomationLog> RecentLogs { get; set; } = new List<AicsAutomationLog>();
    public IList<AicsApproval> RecentActivity { get; set; } = new List<AicsApproval>();
    public IList<ArticlePerformanceSummary> TopArticles { get; set; } = new List<ArticlePerformanceSummary>();
    public Func<DateTime?, string> FormatLocal { get; set; }

    public int Count(bool news, ArticleStatus status) => (news ? NewsCounts : BlogCounts).GetValueOrDefault(status);
}

public class TopicListModel
{
    public IPagedList<AicsTopic> Topics { get; set; }
    public TopicStatus? Status { get; set; }
    public ContentType? Type { get; set; }
    public Dictionary<int, string> CategoryNames { get; set; } = new();
    public IList<SelectListItem> Categories { get; set; } = new List<SelectListItem>();
}

public class ArticleListModel
{
    public IPagedList<AicsArticle> Articles { get; set; }
    public bool? News { get; set; }
    public ArticleStatus? Status { get; set; }
    public string Search { get; set; }
    public Dictionary<int, string> CategoryNames { get; set; } = new();
    public Func<DateTime?, string> FormatLocal { get; set; }
}

public class ArticleEditModel
{
    public int Id { get; set; }
    public string Title { get; set; }
    public string MetaTitle { get; set; }
    public string MetaDescription { get; set; }
    public string Slug { get; set; }
    public string PrimaryKeyword { get; set; }
    public string SecondaryKeywords { get; set; }
    public string SearchIntent { get; set; }
    public string Summary { get; set; }
    public string BodyHtml { get; set; }
    public string FaqJson { get; set; }
    public string Tags { get; set; }
    public string CallToAction { get; set; }
    public string FeaturedImageAlt { get; set; }
    public int CategoryId { get; set; }
    public ArticleKind ArticleKind { get; set; }
    /// <summary>Local time in the studio's time zone, yyyy-MM-ddTHH:mm</summary>
    public string ScheduledForLocal { get; set; }
    public string RelatedProductIds { get; set; }

    //read-only
    public AicsArticle Article { get; set; }
    public ValidationReport Report { get; set; }
    public IList<AicsSource> Sources { get; set; } = new List<AicsSource>();
    public IList<AicsArticleVersion> Versions { get; set; } = new List<AicsArticleVersion>();
    public IList<AicsApproval> History { get; set; } = new List<AicsApproval>();
    public string FeaturedImageUrl { get; set; }
    public string PreviewHtml { get; set; }
    public string LiveUrl { get; set; }
    public IList<SelectListItem> Categories { get; set; } = new List<SelectListItem>();
    public IList<ProductInfo> LinkedProducts { get; set; } = new List<ProductInfo>();
    public Func<DateTime?, string> FormatLocal { get; set; }
    public bool CanPublish { get; set; }
    public bool CanEdit { get; set; }
}

public class CalendarModel
{
    public DateTime MonthStartLocal { get; set; }
    public IList<CalendarEntry> Entries { get; set; } = new List<CalendarEntry>();
    public Dictionary<int, string> CategoryNames { get; set; } = new();
    public string TimeZoneName { get; set; }
    public Dictionary<string, int> CategoryDistribution { get; set; } = new();
}

public class CalendarEntry
{
    public int SlotId { get; set; }
    public int ArticleId { get; set; }
    public DateTime Local { get; set; }
    public ContentType Type { get; set; }
    public string Title { get; set; }
    public string Status { get; set; }
    public int CategoryId { get; set; }
}

public class SourcesModel
{
    public IList<AicsSourceFeed> Feeds { get; set; } = new List<AicsSourceFeed>();
    public IList<AicsSource> RecentSources { get; set; } = new List<AicsSource>();
    public IList<SelectListItem> Categories { get; set; } = new List<SelectListItem>();
    public Dictionary<int, string> FeedNames { get; set; } = new();
}

public class JobsModel
{
    public IPagedList<AicsJob> Jobs { get; set; }
    public JobStatus? Status { get; set; }
    public IList<AicsAutomationLog> Logs { get; set; } = new List<AicsAutomationLog>();
    public LogLevelType? MinLevel { get; set; }
}

public class AnalyticsModel
{
    public int Days { get; set; }
    public IList<ArticlePerformanceSummary> Articles { get; set; } = new List<ArticlePerformanceSummary>();
    public IList<(string Category, int Articles, int Views, int Clicks, int ProductClicks, int Conversions)> Categories { get; set; } = new List<(string, int, int, int, int, int)>();
    public IList<(string Provider, string Model, string Task, int Calls, int Failures, long Tokens, decimal Cost)> Usage { get; set; } = new List<(string, string, string, int, int, long, decimal)>();
    public bool SearchConsoleConfigured { get; set; }
    public bool AnalyticsConfigured { get; set; }
    public IList<string> TopQueries { get; set; } = new List<string>();
}

public class ConfigurationModel
{
    public AiContentStudioSettings Settings { get; set; }

    //secrets are write-only: blank keeps the saved value
    public string OpenAiApiKey { get; set; }
    public bool ClearOpenAiApiKey { get; set; }
    public string GeminiApiKey { get; set; }
    public bool ClearGeminiApiKey { get; set; }
    public string GoogleServiceAccountJson { get; set; }
    public bool ClearGoogleServiceAccountJson { get; set; }

    public bool OpenAiKeySaved { get; set; }
    public bool GeminiKeySaved { get; set; }
    public bool GoogleKeySaved { get; set; }
    public bool NewsPluginAvailable { get; set; }
    public IList<SelectListItem> Stores { get; set; } = new List<SelectListItem>();
    public IList<SelectListItem> Languages { get; set; } = new List<SelectListItem>();
    public IList<SelectListItem> TimeZones { get; set; } = new List<SelectListItem>();
}
