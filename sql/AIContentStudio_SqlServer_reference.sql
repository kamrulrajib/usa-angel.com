/*
  USA Angel AI Content Studio - database schema (Microsoft SQL Server)

  REFERENCE ONLY. You do not need to run this script: the plugin creates exactly these tables itself
  (FluentMigrator migration "Misc.AIContentStudio base schema") when it is installed from
  Admin > Configuration > Local plugins. It is provided so a DBA can review the change before installation.
  The site's SQL login needs CREATE TABLE / CREATE INDEX rights at install time (nopCommerce upgrades need the same).
  Do not pre-create the tables by hand: the migration skips tables that already exist, but nopCommerce then
  records the migration as applied, and future plugin versions assume the exact schema they created.

  - Only NEW tables, all prefixed "Aics". No existing nopCommerce table, column, index or row is changed.
  - Published articles are ordinary rows in the existing BlogPost / News tables and UrlRecord, written through
    nopCommerce's own services. Generated images are ordinary rows in Picture.
  - Generated from the schema the plugin's migration created in a test database; column order may differ
    slightly from what FluentMigrator produces on SQL Server, which does not matter.
  - Uninstall (keeps your published blog/news posts): see the DROP statements at the end.
*/

SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.AicsTopic', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.[AicsTopic] (
      [Id] int IDENTITY(1,1) NOT NULL,
      [Title] nvarchar(400) NOT NULL,
      [PrimaryKeyword] nvarchar(200) NULL,
      [SearchIntent] nvarchar(100) NULL,
      [Origin] nvarchar(100) NULL,
      [Fingerprint] nvarchar(200) NOT NULL,
      [ContentTypeId] int NOT NULL,
      [Angle] nvarchar(max) NULL,
      [SecondaryKeywords] nvarchar(max) NULL,
      [CategoryId] int NOT NULL,
      [RelevanceScore] int NOT NULL,
      [InterestScore] int NOT NULL,
      [StatusId] int NOT NULL,
      [Rationale] nvarchar(max) NULL,
      [RejectionReason] nvarchar(max) NULL,
      [ReviewedByCustomerId] int NULL,
      [CreatedOnUtc] datetime2 NOT NULL,
      [UpdatedOnUtc] datetime2 NOT NULL,
      CONSTRAINT [PK_AicsTopic] PRIMARY KEY CLUSTERED ([Id])
  );

  CREATE NONCLUSTERED INDEX [IX_AicsTopic_Fingerprint] ON dbo.[AicsTopic] ([Fingerprint]);
END;

IF OBJECT_ID(N'dbo.AicsSourceFeed', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.[AicsSourceFeed] (
      [Id] int IDENTITY(1,1) NOT NULL,
      [Name] nvarchar(200) NOT NULL,
      [Url] nvarchar(1000) NOT NULL,
      [IsFeed] bit NOT NULL,
      [TrustLevelId] int NOT NULL,
      [CategoryId] int NOT NULL,
      [UseForNews] bit NOT NULL,
      [UseForBlog] bit NOT NULL,
      [Enabled] bit NOT NULL,
      [LastFetchedUtc] datetime2 NULL,
      [LastError] nvarchar(max) NULL,
      [CreatedOnUtc] datetime2 NOT NULL,
      CONSTRAINT [PK_AicsSourceFeed] PRIMARY KEY CLUSTERED ([Id])
  );
END;

IF OBJECT_ID(N'dbo.AicsSource', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.[AicsSource] (
      [Id] int IDENTITY(1,1) NOT NULL,
      [Url] nvarchar(2000) NOT NULL,
      [UrlHash] nvarchar(64) NOT NULL,
      [Title] nvarchar(500) NULL,
      [Publisher] nvarchar(200) NULL,
      [Excerpt] nvarchar(1000) NULL,
      [PublishedOnUtc] datetime2 NULL,
      [RetrievedOnUtc] datetime2 NOT NULL,
      [SourceTypeId] int NOT NULL,
      [SourceFeedId] int NOT NULL,
      [IsVerified] bit NOT NULL,
      [CredibilityScore] int NOT NULL,
      [VerificationNote] nvarchar(max) NULL,
      CONSTRAINT [PK_AicsSource] PRIMARY KEY CLUSTERED ([Id])
  );

  CREATE UNIQUE NONCLUSTERED INDEX [IX_AicsSource_UrlHash] ON dbo.[AicsSource] ([UrlHash]);
END;

IF OBJECT_ID(N'dbo.AicsArticle', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.[AicsArticle] (
      [Id] int IDENTITY(1,1) NOT NULL,
      [Title] nvarchar(400) NULL,
      [MetaTitle] nvarchar(400) NULL,
      [MetaDescription] nvarchar(1000) NULL,
      [Slug] nvarchar(400) NULL,
      [PrimaryKeyword] nvarchar(200) NULL,
      [ContentHash] nvarchar(64) NULL,
      [StatusId] int NOT NULL,
      [BlogPostId] int NOT NULL,
      [NewsItemId] int NOT NULL,
      [GenerationCostUsd] decimal(18,4) NOT NULL,
      [TopicId] int NOT NULL,
      [ContentTypeId] int NOT NULL,
      [ArticleKindId] int NOT NULL,
      [StoreId] int NOT NULL,
      [LanguageId] int NOT NULL,
      [CategoryId] int NOT NULL,
      [SecondaryKeywords] nvarchar(max) NULL,
      [SearchIntent] nvarchar(max) NULL,
      [Summary] nvarchar(max) NULL,
      [BodyHtml] nvarchar(max) NULL,
      [FaqJson] nvarchar(max) NULL,
      [Tags] nvarchar(max) NULL,
      [CallToAction] nvarchar(max) NULL,
      [AuthorName] nvarchar(max) NULL,
      [RelatedProductIds] nvarchar(max) NULL,
      [ImagePrompt] nvarchar(max) NULL,
      [FeaturedPictureId] int NOT NULL,
      [FeaturedImageAlt] nvarchar(max) NULL,
      [QualityScore] int NOT NULL,
      [FactCheckScore] int NOT NULL,
      [OriginalityScore] int NOT NULL,
      [SeoScore] int NOT NULL,
      [ValidationReportJson] nvarchar(max) NULL,
      [PassedValidation] bit NOT NULL,
      [HoldReason] nvarchar(max) NULL,
      [ScheduledForUtc] datetime2 NULL,
      [PublishedOnUtc] datetime2 NULL,
      [CurrentVersion] int NOT NULL,
      [AiProvidersUsed] nvarchar(max) NULL,
      [CreatedOnUtc] datetime2 NOT NULL,
      [UpdatedOnUtc] datetime2 NOT NULL,
      CONSTRAINT [PK_AicsArticle] PRIMARY KEY CLUSTERED ([Id])
  );

  CREATE NONCLUSTERED INDEX [IX_AicsArticle_BlogPostId] ON dbo.[AicsArticle] ([BlogPostId]);

  CREATE NONCLUSTERED INDEX [IX_AicsArticle_NewsItemId] ON dbo.[AicsArticle] ([NewsItemId]);

  CREATE NONCLUSTERED INDEX [IX_AicsArticle_StatusId] ON dbo.[AicsArticle] ([StatusId]);
END;

IF OBJECT_ID(N'dbo.AicsArticleSource', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.[AicsArticleSource] (
      [Id] int IDENTITY(1,1) NOT NULL,
      [ArticleId] int NOT NULL,
      [SourceId] int NOT NULL,
      [CitationNumber] int NOT NULL,
      CONSTRAINT [PK_AicsArticleSource] PRIMARY KEY CLUSTERED ([Id])
  );

  CREATE NONCLUSTERED INDEX [IX_AicsArticleSource_ArticleId] ON dbo.[AicsArticleSource] ([ArticleId]);
END;

IF OBJECT_ID(N'dbo.AicsArticleVersion', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.[AicsArticleVersion] (
      [Id] int IDENTITY(1,1) NOT NULL,
      [ArticleId] int NOT NULL,
      [Title] nvarchar(400) NULL,
      [ChangeNote] nvarchar(500) NULL,
      [VersionNumber] int NOT NULL,
      [MetaTitle] nvarchar(max) NULL,
      [MetaDescription] nvarchar(max) NULL,
      [BodyHtml] nvarchar(max) NULL,
      [FaqJson] nvarchar(max) NULL,
      [CreatedByCustomerId] int NULL,
      [CreatedOnUtc] datetime2 NOT NULL,
      CONSTRAINT [PK_AicsArticleVersion] PRIMARY KEY CLUSTERED ([Id])
  );

  CREATE NONCLUSTERED INDEX [IX_AicsArticleVersion_ArticleId] ON dbo.[AicsArticleVersion] ([ArticleId]);
END;

IF OBJECT_ID(N'dbo.AicsJob', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.[AicsJob] (
      [Id] int IDENTITY(1,1) NOT NULL,
      [StatusId] int NOT NULL,
      [DedupKey] nvarchar(200) NULL,
      [LockedBy] nvarchar(200) NULL,
      [JobTypeId] int NOT NULL,
      [PayloadJson] nvarchar(max) NULL,
      [Priority] int NOT NULL,
      [Attempts] int NOT NULL,
      [MaxAttempts] int NOT NULL,
      [RunAfterUtc] datetime2 NOT NULL,
      [LockedUntilUtc] datetime2 NULL,
      [LastError] nvarchar(max) NULL,
      [ArticleId] int NOT NULL,
      [CreatedOnUtc] datetime2 NOT NULL,
      [StartedOnUtc] datetime2 NULL,
      [CompletedOnUtc] datetime2 NULL,
      CONSTRAINT [PK_AicsJob] PRIMARY KEY CLUSTERED ([Id])
  );

  CREATE NONCLUSTERED INDEX [IX_AicsJob_DedupKey] ON dbo.[AicsJob] ([DedupKey]);

  CREATE NONCLUSTERED INDEX [IX_AicsJob_StatusId] ON dbo.[AicsJob] ([StatusId]);
END;

IF OBJECT_ID(N'dbo.AicsScheduleSlot', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.[AicsScheduleSlot] (
      [Id] int IDENTITY(1,1) NOT NULL,
      [PlannedForUtc] datetime2 NOT NULL,
      [Note] nvarchar(500) NULL,
      [ContentTypeId] int NOT NULL,
      [CategoryId] int NOT NULL,
      [ArticleId] int NOT NULL,
      [StatusId] int NOT NULL,
      [CreatedOnUtc] datetime2 NOT NULL,
      CONSTRAINT [PK_AicsScheduleSlot] PRIMARY KEY CLUSTERED ([Id])
  );

  CREATE NONCLUSTERED INDEX [IX_AicsScheduleSlot_PlannedForUtc] ON dbo.[AicsScheduleSlot] ([PlannedForUtc]);
END;

IF OBJECT_ID(N'dbo.AicsAiUsage', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.[AicsAiUsage] (
      [Id] int IDENTITY(1,1) NOT NULL,
      [Model] nvarchar(100) NULL,
      [EstimatedCostUsd] decimal(18,6) NOT NULL,
      [CreatedOnUtc] datetime2 NOT NULL,
      [ProviderId] int NOT NULL,
      [TaskId] int NOT NULL,
      [ArticleId] int NOT NULL,
      [JobId] int NOT NULL,
      [InputTokens] int NOT NULL,
      [OutputTokens] int NOT NULL,
      [ImageCount] int NOT NULL,
      [DurationMs] int NOT NULL,
      [Success] bit NOT NULL,
      [Error] nvarchar(max) NULL,
      CONSTRAINT [PK_AicsAiUsage] PRIMARY KEY CLUSTERED ([Id])
  );

  CREATE NONCLUSTERED INDEX [IX_AicsAiUsage_CreatedOnUtc] ON dbo.[AicsAiUsage] ([CreatedOnUtc]);
END;

IF OBJECT_ID(N'dbo.AicsAutomationLog', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.[AicsAutomationLog] (
      [Id] int IDENTITY(1,1) NOT NULL,
      [Category] nvarchar(100) NULL,
      [Message] nvarchar(1000) NULL,
      [CreatedOnUtc] datetime2 NOT NULL,
      [LevelId] int NOT NULL,
      [Details] nvarchar(max) NULL,
      [ArticleId] int NOT NULL,
      [JobId] int NOT NULL,
      CONSTRAINT [PK_AicsAutomationLog] PRIMARY KEY CLUSTERED ([Id])
  );

  CREATE NONCLUSTERED INDEX [IX_AicsAutomationLog_CreatedOnUtc] ON dbo.[AicsAutomationLog] ([CreatedOnUtc]);
END;

IF OBJECT_ID(N'dbo.AicsApproval', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.[AicsApproval] (
      [Id] int IDENTITY(1,1) NOT NULL,
      [EntityName] nvarchar(50) NOT NULL,
      [Comment] nvarchar(2000) NULL,
      [EntityId] int NOT NULL,
      [ActionId] int NOT NULL,
      [CustomerId] int NOT NULL,
      [CreatedOnUtc] datetime2 NOT NULL,
      CONSTRAINT [PK_AicsApproval] PRIMARY KEY CLUSTERED ([Id])
  );
END;

IF OBJECT_ID(N'dbo.AicsArticlePerformance', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.[AicsArticlePerformance] (
      [Id] int IDENTITY(1,1) NOT NULL,
      [ArticleId] int NOT NULL,
      [DateUtc] datetime2 NOT NULL,
      [AveragePosition] decimal(9,2) NOT NULL,
      [SourceId] int NOT NULL,
      [Views] int NOT NULL,
      [ProductClicks] int NOT NULL,
      [Impressions] int NOT NULL,
      [Clicks] int NOT NULL,
      [Conversions] int NOT NULL,
      [TopQueriesJson] nvarchar(max) NULL,
      CONSTRAINT [PK_AicsArticlePerformance] PRIMARY KEY CLUSTERED ([Id])
  );

  CREATE NONCLUSTERED INDEX [IX_AicsArticlePerformance_ArticleId] ON dbo.[AicsArticlePerformance] ([ArticleId]);

  CREATE NONCLUSTERED INDEX [IX_AicsArticlePerformance_DateUtc] ON dbo.[AicsArticlePerformance] ([DateUtc]);
END;


COMMIT TRANSACTION;
GO

/*
  Removal, only after uninstalling the plugin (Admin > Configuration > Local plugins).
  This deletes the studio's own history (topics, drafts, sources, logs, cost records).
  Blog and news posts that were published stay on the site.

DROP TABLE IF EXISTS dbo.[AicsArticlePerformance], dbo.[AicsApproval], dbo.[AicsAutomationLog], dbo.[AicsAiUsage],
  dbo.[AicsScheduleSlot], dbo.[AicsJob], dbo.[AicsArticleVersion], dbo.[AicsArticleSource], dbo.[AicsArticle],
  dbo.[AicsSource], dbo.[AicsSourceFeed], dbo.[AicsTopic];
*/
