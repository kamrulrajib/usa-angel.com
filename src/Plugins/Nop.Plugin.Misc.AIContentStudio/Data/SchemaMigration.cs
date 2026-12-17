using FluentMigrator;
using Nop.Data.Extensions;
using Nop.Data.Migrations;
using Nop.Plugin.Misc.AIContentStudio.Domain;

namespace Nop.Plugin.Misc.AIContentStudio.Data;

/// <summary>
/// Creates the plugin's own tables. It only ever adds tables; it never alters or drops
/// nopCommerce tables. Published content lives in the existing BlogPost and News tables.
/// </summary>
[NopMigration("2026-12-17 00:00:00", "Misc.AIContentStudio base schema", MigrationProcessType.Installation)]
public class SchemaMigration : Migration
{
    public override void Up()
    {
        this.CreateTableIfNotExists<AicsTopic>();
        this.CreateTableIfNotExists<AicsSourceFeed>();
        this.CreateTableIfNotExists<AicsSource>();
        this.CreateTableIfNotExists<AicsArticle>();
        this.CreateTableIfNotExists<AicsArticleSource>();
        this.CreateTableIfNotExists<AicsArticleVersion>();
        this.CreateTableIfNotExists<AicsJob>();
        this.CreateTableIfNotExists<AicsScheduleSlot>();
        this.CreateTableIfNotExists<AicsAiUsage>();
        this.CreateTableIfNotExists<AicsAutomationLog>();
        this.CreateTableIfNotExists<AicsApproval>();
        this.CreateTableIfNotExists<AicsArticlePerformance>();
    }

    /// <summary>Runs on plugin uninstall: drops only this plugin's tables (back up first if history matters)</summary>
    public override void Down()
    {
        this.DeleteTableIfExists<AicsArticlePerformance>();
        this.DeleteTableIfExists<AicsApproval>();
        this.DeleteTableIfExists<AicsAutomationLog>();
        this.DeleteTableIfExists<AicsAiUsage>();
        this.DeleteTableIfExists<AicsScheduleSlot>();
        this.DeleteTableIfExists<AicsJob>();
        this.DeleteTableIfExists<AicsArticleVersion>();
        this.DeleteTableIfExists<AicsArticleSource>();
        this.DeleteTableIfExists<AicsArticle>();
        this.DeleteTableIfExists<AicsSource>();
        this.DeleteTableIfExists<AicsSourceFeed>();
        this.DeleteTableIfExists<AicsTopic>();
    }
}
