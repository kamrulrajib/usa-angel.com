using Nop.Core.Configuration;
using Nop.Plugin.Misc.AIContentStudio.Domain;

namespace Nop.Plugin.Misc.AIContentStudio;

/// <summary>
/// All plugin settings (stored in the nopCommerce Setting table).
/// API keys and service account JSON are stored encrypted with the store's encryption key.
/// </summary>
public class AiContentStudioSettings : ISettings
{
    #region Providers

    public string OpenAiApiKeyEncrypted { get; set; }
    public string OpenAiBaseUrl { get; set; } = "https://api.openai.com/v1";
    public string OpenAiTextModel { get; set; } = "gpt-5";
    public string OpenAiFastModel { get; set; } = "gpt-5-mini";
    public string OpenAiImageModel { get; set; } = "gpt-image-1";

    public string GeminiApiKeyEncrypted { get; set; }
    public string GeminiBaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta";
    public string GeminiTextModel { get; set; } = "gemini-2.5-pro";
    public string GeminiFastModel { get; set; } = "gemini-2.5-flash";
    public string GeminiImageModel { get; set; } = "imagen-4.0-generate-001";

    /// <summary>Provider per task; the other provider is the fallback when <see cref="EnableProviderFallback"/> is on</summary>
    public AiProviderType ResearchProvider { get; set; } = AiProviderType.Gemini;
    public AiProviderType WritingProvider { get; set; } = AiProviderType.OpenAi;
    public AiProviderType EditingProvider { get; set; } = AiProviderType.OpenAi;
    public AiProviderType SeoProvider { get; set; } = AiProviderType.OpenAi;
    /// <summary>Evaluation on a different provider than writing gives an independent second opinion</summary>
    public AiProviderType EvaluationProvider { get; set; } = AiProviderType.Gemini;
    public AiProviderType ImageProvider { get; set; } = AiProviderType.OpenAi;
    public bool EnableProviderFallback { get; set; } = true;

    public int RequestTimeoutSeconds { get; set; } = 180;
    public int MaxRetries { get; set; } = 3;
    public int MaxOutputTokensPerCall { get; set; } = 12000;

    /// <summary>
    /// Price list used to estimate cost, one line per model: model=inputUsdPer1M,outputUsdPer1M[,usdPerImage].
    /// Prices change: keep these in line with the providers' current price pages.
    /// </summary>
    public string ModelPricing { get; set; } =
        "gpt-5=1.25,10\ngpt-5-mini=0.25,2\ngpt-image-1=0,0,0.08\ngemini-2.5-pro=1.25,10\ngemini-2.5-flash=0.30,2.5\nimagen-4.0-generate-001=0,0,0.04";

    #endregion

    #region Budget

    public decimal MonthlyBudgetUsd { get; set; } = 100m;
    public decimal DailyBudgetUsd { get; set; } = 10m;
    public decimal MaxCostPerArticleUsd { get; set; } = 2m;

    #endregion

    #region Automation

    /// <summary>Master switch. Off = nothing runs in the background.</summary>
    public bool AutomationEnabled { get; set; }
    /// <summary>Paused keeps settings but stops picking up new work; running jobs finish</summary>
    public bool AutomationPaused { get; set; }
    public PublishingMode PublishingMode { get; set; } = PublishingMode.ReviewAndApproval;
    public bool AutoResearch { get; set; } = true;
    public bool AutoGenerate { get; set; } = true;
    public bool AutoSeoOptimize { get; set; } = true;
    public bool AutoGenerateImages { get; set; } = true;
    /// <summary>Only applies in autonomous mode; in review mode publishing always waits for approval</summary>
    public bool AutoPublish { get; set; } = true;
    /// <summary>Topics discovered by AI need a person to approve them before articles are written</summary>
    public bool RequireTopicApproval { get; set; }

    #endregion

    #region Calendar

    public int BlogPostsPerWeek { get; set; } = 3;
    public int NewsPostsPerWeek { get; set; } = 2;
    public int BuyingGuidesPerWeek { get; set; } = 1;
    /// <summary>Comma separated: Mon,Tue,Wed,Thu,Fri,Sat,Sun</summary>
    public string PublishingDays { get; set; } = "Mon,Tue,Wed,Thu,Fri";
    /// <summary>Local publishing times, HH:mm, comma separated</summary>
    public string PublishingTimes { get; set; } = "09:00,14:00";
    public string TimeZoneId { get; set; } = "Eastern Standard Time";
    /// <summary>How many days ahead the calendar is planned</summary>
    public int PlanningHorizonDays { get; set; } = 14;
    /// <summary>How long before a slot the article is written (time for review)</summary>
    public int GenerationLeadHours { get; set; } = 48;
    public int MaxArticlesPerCategoryPerMonth { get; set; } = 4;
    /// <summary>Minimum hours between two published articles</summary>
    public int MinHoursBetweenPosts { get; set; } = 4;
    /// <summary>Do not publish two articles from the same category within this many days</summary>
    public int MinDaysBetweenSameCategory { get; set; } = 5;
    /// <summary>Comma separated category ids to leave out of rotation</summary>
    public string ExcludedCategoryIds { get; set; }
    /// <summary>Comma separated category ids that get double weight in rotation</summary>
    public string PriorityCategoryIds { get; set; }

    #endregion

    #region Quality

    public int MinQualityScore { get; set; } = 75;
    public int MinFactCheckScore { get; set; } = 85;
    public int MinOriginalityScore { get; set; } = 80;
    public int MinSeoScore { get; set; } = 70;
    public int MinWordCountBlog { get; set; } = 900;
    public int MinWordCountNews { get; set; } = 350;
    public int MinVerifiedSourcesNews { get; set; } = 2;
    /// <summary>News sources older than this are not used</summary>
    public int MaxNewsAgeDays { get; set; } = 10;
    /// <summary>Shingle similarity above this (0-1) against any existing post counts as a duplicate</summary>
    public double DuplicateSimilarityThreshold { get; set; } = 0.35;
    public int MaxProductLinksPerArticle { get; set; } = 6;
    public string AuthorName { get; set; } = "USA Angel Editorial Team";
    /// <summary>Shown under every AI assisted article</summary>
    public string DisclosureText { get; set; } = "This article was prepared with AI assistance and reviewed against the sources listed below.";
    public string BrandVoice { get; set; } = "Helpful, plain-spoken and trustworthy. Write for US shoppers. No hype, no fake urgency, no superlatives that cannot be backed up.";

    #endregion

    #region Images

    public int ImageWidth { get; set; } = 1536;
    public int ImageHeight { get; set; } = 1024;
    public int ImageQuality { get; set; } = 82;
    public int MaxInlineImagesPerArticle { get; set; } = 1;
    public string ImageStyle { get; set; } = "Realistic professional editorial photograph, natural light, uncluttered background, no text, no logos, no brand names, no watermarks.";

    #endregion

    #region Publishing

    public int StoreId { get; set; }
    public int LanguageId { get; set; }
    public bool PublishNews { get; set; } = true;
    public bool AllowCommentsOnPosts { get; set; }
    public bool EmbedFeaturedImageInBody { get; set; } = true;
    public bool ShowProductCardsWidget { get; set; } = true;
    public bool OutputStructuredData { get; set; } = true;
    public string UtmCampaignPrefix { get; set; } = "aics";

    #endregion

    #region Notifications

    public string NotificationEmails { get; set; }
    public bool NotifyOnCriticalFailure { get; set; } = true;
    public bool NotifyOnPendingReview { get; set; } = true;

    #endregion

    #region Google

    public string SearchConsoleSiteUrl { get; set; }
    public string Ga4PropertyId { get; set; }
    /// <summary>Google service account JSON key, encrypted</summary>
    public string GoogleServiceAccountJsonEncrypted { get; set; }
    public bool UseGeminiSearchGrounding { get; set; } = true;
    public bool UseOpenAiWebSearch { get; set; } = true;

    #endregion

    #region Worker

    public int WorkerPollSeconds { get; set; } = 20;
    public int WorkerConcurrency { get; set; } = 1;
    public int JobLeaseMinutes { get; set; } = 20;
    public int LogRetentionDays { get; set; } = 90;

    #endregion
}
