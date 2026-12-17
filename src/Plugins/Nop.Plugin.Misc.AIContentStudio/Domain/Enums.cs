namespace Nop.Plugin.Misc.AIContentStudio.Domain;

/// <summary>What kind of piece an article or topic is</summary>
public enum ContentType
{
    BlogPost = 10,
    BuyingGuide = 20,
    Comparison = 30,
    News = 40
}

/// <summary>Editorial nature of a news piece; shown to readers so reporting, summary and opinion are never mixed up</summary>
public enum ArticleKind
{
    Informational = 0,
    FactualSummary = 10,
    Analysis = 20,
    Commentary = 30
}

public enum TopicStatus
{
    Discovered = 0,
    Approved = 10,
    Rejected = 20,
    InProgress = 30,
    Used = 40
}

public enum ArticleStatus
{
    Generating = 0,
    Draft = 10,
    PendingReview = 20,
    /// <summary>Failed an automatic check; never published without a person releasing it</summary>
    Held = 25,
    Approved = 30,
    Scheduled = 40,
    Published = 50,
    Archived = 60,
    Failed = 70
}

public enum JobType
{
    DiscoverTopics = 10,
    FetchFeeds = 20,
    GenerateArticle = 30,
    GenerateImage = 40,
    ValidateArticle = 50,
    PublishArticle = 60,
    SyncPerformance = 70
}

public enum JobStatus
{
    Queued = 0,
    Running = 10,
    Succeeded = 20,
    Failed = 30,
    DeadLetter = 40,
    Cancelled = 50
}

public enum AiTask
{
    Research = 10,
    Writing = 20,
    Editing = 30,
    Seo = 40,
    Evaluation = 50,
    Image = 60
}

public enum AiProviderType
{
    OpenAi = 10,
    Gemini = 20
}

public enum SourceType
{
    RssFeed = 10,
    WebSearch = 20,
    Manufacturer = 30,
    OfficialAnnouncement = 40,
    Manual = 50
}

public enum FeedTrustLevel
{
    Blocked = 0,
    Standard = 10,
    Trusted = 20,
    Official = 30
}

public enum PublishingMode
{
    /// <summary>Every article waits for a person to approve it</summary>
    ReviewAndApproval = 10,
    /// <summary>Articles that pass every check are scheduled without a person; the rest are held</summary>
    Autonomous = 20
}

public enum SlotStatus
{
    Planned = 0,
    Generating = 10,
    Filled = 20,
    Published = 30,
    Skipped = 40
}

public enum LogLevelType
{
    Debug = 0,
    Info = 10,
    Warning = 20,
    Error = 30,
    Critical = 40
}

public enum ApprovalAction
{
    Approved = 10,
    Rejected = 20,
    Held = 30,
    Released = 40,
    Edited = 50,
    Scheduled = 60,
    Published = 70,
    Archived = 80,
    Regenerated = 90
}

public enum PerformanceSource
{
    Internal = 10,
    SearchConsole = 20,
    GoogleAnalytics = 30
}
