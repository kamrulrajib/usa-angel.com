using FluentMigrator.Builders.Create.Table;
using Nop.Data.Mapping.Builders;
using Nop.Plugin.Misc.AIContentStudio.Domain;

namespace Nop.Plugin.Misc.AIContentStudio.Data;

// Columns not listed here are mapped automatically by nopCommerce (strings become nvarchar(max) NULL).
// Columns that are indexed or short get explicit lengths.

public class AicsTopicBuilder : NopEntityBuilder<AicsTopic>
{
    public override void MapEntity(CreateTableExpressionBuilder table) => table
        .WithColumn(nameof(AicsTopic.Title)).AsString(400).NotNullable()
        .WithColumn(nameof(AicsTopic.PrimaryKeyword)).AsString(200).Nullable()
        .WithColumn(nameof(AicsTopic.SearchIntent)).AsString(100).Nullable()
        .WithColumn(nameof(AicsTopic.Origin)).AsString(100).Nullable()
        .WithColumn(nameof(AicsTopic.Fingerprint)).AsString(200).NotNullable().Indexed();
}

public class AicsSourceFeedBuilder : NopEntityBuilder<AicsSourceFeed>
{
    public override void MapEntity(CreateTableExpressionBuilder table) => table
        .WithColumn(nameof(AicsSourceFeed.Name)).AsString(200).NotNullable()
        .WithColumn(nameof(AicsSourceFeed.Url)).AsString(1000).NotNullable();
}

public class AicsSourceBuilder : NopEntityBuilder<AicsSource>
{
    public override void MapEntity(CreateTableExpressionBuilder table) => table
        .WithColumn(nameof(AicsSource.Url)).AsString(2000).NotNullable()
        .WithColumn(nameof(AicsSource.UrlHash)).AsString(64).NotNullable().Unique()
        .WithColumn(nameof(AicsSource.Title)).AsString(500).Nullable()
        .WithColumn(nameof(AicsSource.Publisher)).AsString(200).Nullable()
        .WithColumn(nameof(AicsSource.Excerpt)).AsString(1000).Nullable();
}

public class AicsArticleBuilder : NopEntityBuilder<AicsArticle>
{
    public override void MapEntity(CreateTableExpressionBuilder table) => table
        .WithColumn(nameof(AicsArticle.Title)).AsString(400).Nullable()
        .WithColumn(nameof(AicsArticle.MetaTitle)).AsString(400).Nullable()
        .WithColumn(nameof(AicsArticle.MetaDescription)).AsString(1000).Nullable()
        .WithColumn(nameof(AicsArticle.Slug)).AsString(400).Nullable()
        .WithColumn(nameof(AicsArticle.PrimaryKeyword)).AsString(200).Nullable()
        .WithColumn(nameof(AicsArticle.ContentHash)).AsString(64).Nullable()
        .WithColumn(nameof(AicsArticle.StatusId)).AsInt32().NotNullable().Indexed()
        .WithColumn(nameof(AicsArticle.BlogPostId)).AsInt32().NotNullable().Indexed()
        .WithColumn(nameof(AicsArticle.NewsItemId)).AsInt32().NotNullable().Indexed()
        .WithColumn(nameof(AicsArticle.GenerationCostUsd)).AsDecimal(18, 4).NotNullable();
}

public class AicsArticleSourceBuilder : NopEntityBuilder<AicsArticleSource>
{
    public override void MapEntity(CreateTableExpressionBuilder table) => table
        .WithColumn(nameof(AicsArticleSource.ArticleId)).AsInt32().NotNullable().Indexed();
}

public class AicsArticleVersionBuilder : NopEntityBuilder<AicsArticleVersion>
{
    public override void MapEntity(CreateTableExpressionBuilder table) => table
        .WithColumn(nameof(AicsArticleVersion.ArticleId)).AsInt32().NotNullable().Indexed()
        .WithColumn(nameof(AicsArticleVersion.Title)).AsString(400).Nullable()
        .WithColumn(nameof(AicsArticleVersion.ChangeNote)).AsString(500).Nullable();
}

public class AicsJobBuilder : NopEntityBuilder<AicsJob>
{
    public override void MapEntity(CreateTableExpressionBuilder table) => table
        .WithColumn(nameof(AicsJob.StatusId)).AsInt32().NotNullable().Indexed()
        .WithColumn(nameof(AicsJob.DedupKey)).AsString(200).Nullable().Indexed()
        .WithColumn(nameof(AicsJob.LockedBy)).AsString(200).Nullable();
}

public class AicsScheduleSlotBuilder : NopEntityBuilder<AicsScheduleSlot>
{
    public override void MapEntity(CreateTableExpressionBuilder table) => table
        .WithColumn(nameof(AicsScheduleSlot.PlannedForUtc)).AsDateTime2().NotNullable().Indexed()
        .WithColumn(nameof(AicsScheduleSlot.Note)).AsString(500).Nullable();
}

public class AicsAiUsageBuilder : NopEntityBuilder<AicsAiUsage>
{
    public override void MapEntity(CreateTableExpressionBuilder table) => table
        .WithColumn(nameof(AicsAiUsage.Model)).AsString(100).Nullable()
        .WithColumn(nameof(AicsAiUsage.EstimatedCostUsd)).AsDecimal(18, 6).NotNullable()
        .WithColumn(nameof(AicsAiUsage.CreatedOnUtc)).AsDateTime2().NotNullable().Indexed();
}

public class AicsAutomationLogBuilder : NopEntityBuilder<AicsAutomationLog>
{
    public override void MapEntity(CreateTableExpressionBuilder table) => table
        .WithColumn(nameof(AicsAutomationLog.Category)).AsString(100).Nullable()
        .WithColumn(nameof(AicsAutomationLog.Message)).AsString(1000).Nullable()
        .WithColumn(nameof(AicsAutomationLog.CreatedOnUtc)).AsDateTime2().NotNullable().Indexed();
}

public class AicsApprovalBuilder : NopEntityBuilder<AicsApproval>
{
    public override void MapEntity(CreateTableExpressionBuilder table) => table
        .WithColumn(nameof(AicsApproval.EntityName)).AsString(50).NotNullable()
        .WithColumn(nameof(AicsApproval.Comment)).AsString(2000).Nullable();
}

public class AicsArticlePerformanceBuilder : NopEntityBuilder<AicsArticlePerformance>
{
    public override void MapEntity(CreateTableExpressionBuilder table) => table
        .WithColumn(nameof(AicsArticlePerformance.ArticleId)).AsInt32().NotNullable().Indexed()
        .WithColumn(nameof(AicsArticlePerformance.DateUtc)).AsDateTime2().NotNullable().Indexed()
        .WithColumn(nameof(AicsArticlePerformance.AveragePosition)).AsDecimal(9, 2).NotNullable();
}
