using Nop.Core;

namespace Nop.Plugin.Misc.AIContentStudio.Domain;

/// <summary>A candidate subject for an article, discovered by AI, from feeds, or entered by an editor</summary>
public class AicsTopic : BaseEntity
{
    public int ContentTypeId { get; set; }
    public string Title { get; set; }
    public string Angle { get; set; }
    public string PrimaryKeyword { get; set; }
    public string SecondaryKeywords { get; set; }
    public string SearchIntent { get; set; }
    /// <summary>nopCommerce category the topic belongs to (0 = general)</summary>
    public int CategoryId { get; set; }
    /// <summary>0-100: how relevant the topic is to USA Angel's catalog and customers</summary>
    public int RelevanceScore { get; set; }
    /// <summary>0-100: estimated search interest / timeliness</summary>
    public int InterestScore { get; set; }
    public int StatusId { get; set; }
    public string Origin { get; set; }
    /// <summary>Normalized key used to stop the same topic being proposed twice</summary>
    public string Fingerprint { get; set; }
    public string Rationale { get; set; }
    public string RejectionReason { get; set; }
    public int? ReviewedByCustomerId { get; set; }
    public DateTime CreatedOnUtc { get; set; }
    public DateTime UpdatedOnUtc { get; set; }

    public ContentType ContentType { get => (ContentType)ContentTypeId; set => ContentTypeId = (int)value; }
    public TopicStatus Status { get => (TopicStatus)StatusId; set => StatusId = (int)value; }
}

/// <summary>A configured research input: RSS/Atom feed, or a trusted / blocked domain</summary>
public class AicsSourceFeed : BaseEntity
{
    public string Name { get; set; }
    /// <summary>Feed URL; for domain-only entries, https://domain/</summary>
    public string Url { get; set; }
    public bool IsFeed { get; set; }
    public int TrustLevelId { get; set; }
    /// <summary>Optional category the feed is most relevant to (0 = all)</summary>
    public int CategoryId { get; set; }
    public bool UseForNews { get; set; }
    public bool UseForBlog { get; set; }
    public bool Enabled { get; set; }
    public DateTime? LastFetchedUtc { get; set; }
    public string LastError { get; set; }
    public DateTime CreatedOnUtc { get; set; }

    public FeedTrustLevel TrustLevel { get => (FeedTrustLevel)TrustLevelId; set => TrustLevelId = (int)value; }
}

/// <summary>One external reference (news story, announcement, documentation page)</summary>
public class AicsSource : BaseEntity
{
    public string Url { get; set; }
    /// <summary>SHA-256 of the normalized URL, for de-duplication</summary>
    public string UrlHash { get; set; }
    public string Title { get; set; }
    public string Publisher { get; set; }
    public DateTime? PublishedOnUtc { get; set; }
    public DateTime RetrievedOnUtc { get; set; }
    /// <summary>Short excerpt (at most a few sentences) kept for the editor; full text is never stored</summary>
    public string Excerpt { get; set; }
    public int SourceTypeId { get; set; }
    public int SourceFeedId { get; set; }
    /// <summary>True once the URL was fetched and answered with a real page</summary>
    public bool IsVerified { get; set; }
    public int CredibilityScore { get; set; }
    public string VerificationNote { get; set; }

    public SourceType SourceType { get => (SourceType)SourceTypeId; set => SourceTypeId = (int)value; }
}

/// <summary>A generated (or editor-written) article and everything known about it before and after publishing</summary>
public class AicsArticle : BaseEntity
{
    public int TopicId { get; set; }
    public int ContentTypeId { get; set; }
    public int ArticleKindId { get; set; }
    public int StatusId { get; set; }
    public int StoreId { get; set; }
    public int LanguageId { get; set; }
    public int CategoryId { get; set; }

    public string Title { get; set; }
    public string MetaTitle { get; set; }
    public string MetaDescription { get; set; }
    public string Slug { get; set; }
    public string PrimaryKeyword { get; set; }
    public string SecondaryKeywords { get; set; }
    public string SearchIntent { get; set; }
    public string Summary { get; set; }
    /// <summary>Body as stored for editing: sanitized HTML with {{product:ID}} style link tokens</summary>
    public string BodyHtml { get; set; }
    /// <summary>JSON array of {q,a}</summary>
    public string FaqJson { get; set; }
    public string Tags { get; set; }
    public string CallToAction { get; set; }
    public string AuthorName { get; set; }
    /// <summary>Comma separated product ids the article recommends</summary>
    public string RelatedProductIds { get; set; }
    public string ImagePrompt { get; set; }
    public int FeaturedPictureId { get; set; }
    public string FeaturedImageAlt { get; set; }

    public int QualityScore { get; set; }
    public int FactCheckScore { get; set; }
    public int OriginalityScore { get; set; }
    public int SeoScore { get; set; }
    /// <summary>JSON ValidationReport</summary>
    public string ValidationReportJson { get; set; }
    public bool PassedValidation { get; set; }
    public string HoldReason { get; set; }

    public DateTime? ScheduledForUtc { get; set; }
    public DateTime? PublishedOnUtc { get; set; }
    public int BlogPostId { get; set; }
    public int NewsItemId { get; set; }
    public string ContentHash { get; set; }
    public int CurrentVersion { get; set; }
    public string AiProvidersUsed { get; set; }
    public decimal GenerationCostUsd { get; set; }
    public DateTime CreatedOnUtc { get; set; }
    public DateTime UpdatedOnUtc { get; set; }

    public ContentType ContentType { get => (ContentType)ContentTypeId; set => ContentTypeId = (int)value; }
    public ArticleKind ArticleKind { get => (ArticleKind)ArticleKindId; set => ArticleKindId = (int)value; }
    public ArticleStatus Status { get => (ArticleStatus)StatusId; set => StatusId = (int)value; }
    public bool IsNews => ContentType == ContentType.News;
}

/// <summary>Which sources an article cites, in citation order</summary>
public class AicsArticleSource : BaseEntity
{
    public int ArticleId { get; set; }
    public int SourceId { get; set; }
    public int CitationNumber { get; set; }
}

/// <summary>Snapshot of an article taken before every change</summary>
public class AicsArticleVersion : BaseEntity
{
    public int ArticleId { get; set; }
    public int VersionNumber { get; set; }
    public string Title { get; set; }
    public string MetaTitle { get; set; }
    public string MetaDescription { get; set; }
    public string BodyHtml { get; set; }
    public string FaqJson { get; set; }
    public string ChangeNote { get; set; }
    public int? CreatedByCustomerId { get; set; }
    public DateTime CreatedOnUtc { get; set; }
}

/// <summary>Durable background work item; the worker leases it so two servers never run it twice</summary>
public class AicsJob : BaseEntity
{
    public int JobTypeId { get; set; }
    public int StatusId { get; set; }
    public string PayloadJson { get; set; }
    /// <summary>While a job with this key is queued or running, another with the same key is not added</summary>
    public string DedupKey { get; set; }
    public int Priority { get; set; }
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; }
    public DateTime RunAfterUtc { get; set; }
    public string LockedBy { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
    public string LastError { get; set; }
    public int ArticleId { get; set; }
    public DateTime CreatedOnUtc { get; set; }
    public DateTime? StartedOnUtc { get; set; }
    public DateTime? CompletedOnUtc { get; set; }

    public JobType JobType { get => (JobType)JobTypeId; set => JobTypeId = (int)value; }
    public JobStatus Status { get => (JobStatus)StatusId; set => StatusId = (int)value; }
}

/// <summary>A planned publishing slot in the content calendar</summary>
public class AicsScheduleSlot : BaseEntity
{
    public int ContentTypeId { get; set; }
    public DateTime PlannedForUtc { get; set; }
    public int CategoryId { get; set; }
    public int ArticleId { get; set; }
    public int StatusId { get; set; }
    public string Note { get; set; }
    public DateTime CreatedOnUtc { get; set; }

    public ContentType ContentType { get => (ContentType)ContentTypeId; set => ContentTypeId = (int)value; }
    public SlotStatus Status { get => (SlotStatus)StatusId; set => StatusId = (int)value; }
}

/// <summary>One call to an AI provider, with tokens and estimated cost</summary>
public class AicsAiUsage : BaseEntity
{
    public int ProviderId { get; set; }
    public string Model { get; set; }
    public int TaskId { get; set; }
    public int ArticleId { get; set; }
    public int JobId { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int ImageCount { get; set; }
    public decimal EstimatedCostUsd { get; set; }
    public int DurationMs { get; set; }
    public bool Success { get; set; }
    public string Error { get; set; }
    public DateTime CreatedOnUtc { get; set; }

    public AiProviderType Provider { get => (AiProviderType)ProviderId; set => ProviderId = (int)value; }
    public AiTask Task { get => (AiTask)TaskId; set => TaskId = (int)value; }
}

public class AicsAutomationLog : BaseEntity
{
    public int LevelId { get; set; }
    public string Category { get; set; }
    public string Message { get; set; }
    public string Details { get; set; }
    public int ArticleId { get; set; }
    public int JobId { get; set; }
    public DateTime CreatedOnUtc { get; set; }

    public LogLevelType Level { get => (LogLevelType)LevelId; set => LevelId = (int)value; }
}

/// <summary>Audit trail of editorial decisions (who approved, rejected, released, published what)</summary>
public class AicsApproval : BaseEntity
{
    public string EntityName { get; set; }
    public int EntityId { get; set; }
    public int ActionId { get; set; }
    /// <summary>0 when the automation acted</summary>
    public int CustomerId { get; set; }
    public string Comment { get; set; }
    public DateTime CreatedOnUtc { get; set; }

    public ApprovalAction Action { get => (ApprovalAction)ActionId; set => ActionId = (int)value; }
}

/// <summary>Daily performance of one article from one source</summary>
public class AicsArticlePerformance : BaseEntity
{
    public int ArticleId { get; set; }
    public DateTime DateUtc { get; set; }
    public int SourceId { get; set; }
    public int Views { get; set; }
    public int ProductClicks { get; set; }
    public int Impressions { get; set; }
    public int Clicks { get; set; }
    public decimal AveragePosition { get; set; }
    public int Conversions { get; set; }
    /// <summary>Top search queries for the day (GSC), JSON</summary>
    public string TopQueriesJson { get; set; }

    public PerformanceSource Source { get => (PerformanceSource)SourceId; set => SourceId = (int)value; }
}
