using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Nop.Core;
using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Admin.Models;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Ai;
using Nop.Plugin.Misc.AIContentStudio.Services.Analytics;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;
using Nop.Plugin.Misc.AIContentStudio.Services.Content;
using Nop.Plugin.Misc.AIContentStudio.Services.Publishing;
using Nop.Plugin.Misc.AIContentStudio.Services.Research;
using Nop.Plugin.Misc.AIContentStudio.Services.Scheduling;
using Nop.Services.Blogs;
using Nop.Services.Configuration;
using Nop.Services.Localization;
using Nop.Services.Logging;
using Nop.Services.Media;
using Nop.Services.Messages;
using Nop.Services.Security;
using Nop.Services.Stores;
using Nop.Web.Framework;
using Nop.Web.Framework.Controllers;
using Nop.Web.Framework.Mvc.Filters;

namespace Nop.Plugin.Misc.AIContentStudio.Admin.Controllers;

/// <summary>
/// AI Content Studio admin. Every action checks a studio permission; every POST is antiforgery-protected.
/// Slow work (research, writing, images, publishing) is never done here: actions only queue jobs for the background worker.
/// </summary>
[Area(AreaNames.ADMIN)]
[AutoValidateAntiforgeryToken]
[ValidateIpAddress]
[AuthorizeAdmin]
public class AiContentStudioController : BasePluginController
{
    private const string V = "~/Plugins/Misc.AIContentStudio/Views/Admin/";

    private readonly AiService _aiService;
    private readonly AiUsageService _usageService;
    private readonly ArticleService _articleService;
    private readonly AutomationLogService _log;
    private readonly CatalogContextService _catalog;
    private readonly CredentialService _credentials;
    private readonly GoogleApiClient _google;
    private readonly IBlogService _blogService;
    private readonly ICustomerActivityService _activityService;
    private readonly ILanguageService _languageService;
    private readonly INotificationService _notificationService;
    private readonly IPermissionService _permissionService;
    private readonly IPictureService _pictureService;
    private readonly IRepository<AicsAiUsage> _usageRepository;
    private readonly IRepository<AicsApproval> _approvalRepository;
    private readonly IRepository<AicsAutomationLog> _logRepository;
    private readonly IRepository<AicsScheduleSlot> _slotRepository;
    private readonly IRepository<AicsSource> _sourceRepository;
    private readonly IRepository<AicsSourceFeed> _feedRepository;
    private readonly IRepository<AicsTopic> _topicRepository;
    private readonly ISettingService _settingService;
    private readonly IStoreService _storeService;
    private readonly IWorkContext _workContext;
    private readonly JobQueueService _queue;
    private readonly NewsPublisher _newsPublisher;
    private readonly PerformanceService _performance;
    private readonly PlannerService _planner;
    private readonly PublishingService _publishing;

    public AiContentStudioController(AiService aiService,
        AiUsageService usageService,
        ArticleService articleService,
        AutomationLogService log,
        CatalogContextService catalog,
        CredentialService credentials,
        GoogleApiClient google,
        IBlogService blogService,
        ICustomerActivityService activityService,
        ILanguageService languageService,
        INotificationService notificationService,
        IPermissionService permissionService,
        IPictureService pictureService,
        IRepository<AicsAiUsage> usageRepository,
        IRepository<AicsApproval> approvalRepository,
        IRepository<AicsAutomationLog> logRepository,
        IRepository<AicsScheduleSlot> slotRepository,
        IRepository<AicsSource> sourceRepository,
        IRepository<AicsSourceFeed> feedRepository,
        IRepository<AicsTopic> topicRepository,
        ISettingService settingService,
        IStoreService storeService,
        IWorkContext workContext,
        JobQueueService queue,
        NewsPublisher newsPublisher,
        PerformanceService performance,
        PlannerService planner,
        PublishingService publishing)
    {
        _aiService = aiService;
        _usageService = usageService;
        _articleService = articleService;
        _log = log;
        _catalog = catalog;
        _credentials = credentials;
        _google = google;
        _blogService = blogService;
        _activityService = activityService;
        _languageService = languageService;
        _notificationService = notificationService;
        _permissionService = permissionService;
        _pictureService = pictureService;
        _usageRepository = usageRepository;
        _approvalRepository = approvalRepository;
        _logRepository = logRepository;
        _slotRepository = slotRepository;
        _sourceRepository = sourceRepository;
        _feedRepository = feedRepository;
        _topicRepository = topicRepository;
        _settingService = settingService;
        _storeService = storeService;
        _workContext = workContext;
        _queue = queue;
        _newsPublisher = newsPublisher;
        _performance = performance;
        _planner = planner;
        _publishing = publishing;
    }

    #region Helpers

    private Task<AiContentStudioSettings> SettingsAsync() => _settingService.LoadSettingAsync<AiContentStudioSettings>();

    private async Task<int> CustomerIdAsync() => (await _workContext.GetCurrentCustomerAsync()).Id;

    private async Task<Func<DateTime?, string>> LocalFormatterAsync()
    {
        var tz = PlannerService.GetTimeZone(await SettingsAsync());
        return utc => utc.HasValue ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc), tz).ToString("ddd MMM d, yyyy h:mm tt", CultureInfo.InvariantCulture) : "—";
    }

    private async Task<DateTime?> ParseLocalAsync(string local)
    {
        if (string.IsNullOrWhiteSpace(local) || !DateTime.TryParse(local, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            return null;
        var tz = PlannerService.GetTimeZone(await SettingsAsync());
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), tz);
    }

    private async Task<Dictionary<int, string>> CategoryNamesAsync()
    {
        var settings = await SettingsAsync();
        return (await _catalog.GetCategoriesAsync(settings.StoreId)).ToDictionary(c => c.Id, c => c.Path);
    }

    private async Task<IList<SelectListItem>> CategoryItemsAsync(int selected = 0)
    {
        var items = (await CategoryNamesAsync()).OrderBy(c => c.Value)
            .Select(c => new SelectListItem(c.Value, c.Key.ToString(), c.Key == selected)).ToList();
        items.Insert(0, new SelectListItem("(General / no category)", "0", selected == 0));
        return items;
    }

    private Task<AicsJob> EnqueueManualAsync(JobType type, JobPayload payload, string dedupKey = null) =>
        _queue.EnqueueAsync(type, payload, dedupKey, priority: JobQueueService.ManualPriority);

    private async Task<bool> CanAsync(string permission) => await _permissionService.AuthorizeAsync(permission);

    #endregion

    #region Dashboard

    [CheckPermission(AiContentStudioDefaults.Permissions.VIEW)]
    public async Task<IActionResult> Dashboard()
    {
        var settings = await SettingsAsync();
        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        var model = new DashboardModel
        {
            BlogCounts = await _articleService.CountByStatusAsync(false),
            NewsCounts = await _articleService.CountByStatusAsync(true),
            TotalBlogPostsOnSite = (await _blogService.GetAllBlogPostsAsync(showHidden: true, pageSize: 1)).TotalCount,
            TopicsAwaitingApproval = await _topicRepository.Table.CountAsync(t => t.StatusId == (int)TopicStatus.Discovered),
            SpendToday = await _usageService.GetSpendAsync(now.Date),
            SpendThisMonth = await _usageService.GetSpendAsync(monthStart),
            DailyBudget = settings.DailyBudgetUsd,
            MonthlyBudget = settings.MonthlyBudgetUsd,
            JobCounts = await _queue.CountByStatusAsync(),
            AutomationEnabled = settings.AutomationEnabled,
            AutomationPaused = settings.AutomationPaused,
            Mode = settings.PublishingMode,
            ProviderConfigured = _aiService.AnyProviderConfigured(settings),
            NewsPluginAvailable = await _newsPublisher.IsAvailableAsync(),
            UpcomingSlots = await _slotRepository.Table.Where(s => s.PlannedForUtc >= now && s.StatusId != (int)SlotStatus.Skipped).OrderBy(s => s.PlannedForUtc).Take(10).ToListAsync(),
            PendingArticles = (await _articleService.SearchAsync(status: ArticleStatus.PendingReview, pageSize: 10)).ToList()
                .Concat(await _articleService.SearchAsync(status: ArticleStatus.Held, pageSize: 10)).ToList(),
            RecentLogs = await _logRepository.Table.OrderByDescending(l => l.Id).Take(15).ToListAsync(),
            RecentActivity = await _approvalRepository.Table.OrderByDescending(a => a.Id).Take(10).ToListAsync(),
            TopArticles = (await _performance.GetSummariesAsync(30)).Take(5).ToList(),
            FormatLocal = await LocalFormatterAsync()
        };

        return View(V + "Dashboard.cshtml", model);
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.SETTINGS)]
    public async Task<IActionResult> Automation(string command)
    {
        var settings = await SettingsAsync();
        switch (command)
        {
            case "start":
                if (!_aiService.AnyProviderConfigured(settings))
                {
                    _notificationService.ErrorNotification("Add an OpenAI or Gemini API key before starting automation.");
                    return RedirectToRoute(AiContentStudioDefaults.Routes.Dashboard);
                }
                settings.AutomationEnabled = true;
                settings.AutomationPaused = false;
                break;
            case "pause":
                settings.AutomationPaused = true;
                break;
            case "resume":
                settings.AutomationPaused = false;
                break;
            case "stop":
                settings.AutomationEnabled = false;
                settings.AutomationPaused = false;
                break;
        }

        await _settingService.SaveSettingAsync(settings);
        await _activityService.InsertActivityAsync("EditSettings", $"AI Content Studio automation: {command}");
        await _log.InfoAsync("Automation", $"Automation {command} by customer #{await CustomerIdAsync()}");
        _notificationService.SuccessNotification($"Automation: {command}");
        return RedirectToRoute(AiContentStudioDefaults.Routes.Dashboard);
    }

    #endregion

    #region Topics

    [CheckPermission(AiContentStudioDefaults.Permissions.VIEW)]
    public async Task<IActionResult> Topics(TopicStatus? status, ContentType? type, int page = 1)
    {
        var query = _topicRepository.Table;
        if (status.HasValue)
            query = query.Where(t => t.StatusId == (int)status.Value);
        if (type.HasValue)
            query = query.Where(t => t.ContentTypeId == (int)type.Value);

        var model = new TopicListModel
        {
            Status = status,
            Type = type,
            Topics = await query.OrderByDescending(t => t.Id).ToPagedListAsync(Math.Max(0, page - 1), 30),
            CategoryNames = await CategoryNamesAsync(),
            Categories = await CategoryItemsAsync()
        };
        return View(V + "Topics.cshtml", model);
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.MANAGE_CONTENT)]
    public async Task<IActionResult> TopicDecision(int id, string decision, string reason)
    {
        var topic = await _topicRepository.GetByIdAsync(id);
        if (topic is null)
            return RedirectToRoute(AiContentStudioDefaults.Routes.Topics);

        var approve = decision == "approve";
        topic.Status = approve ? TopicStatus.Approved : TopicStatus.Rejected;
        topic.RejectionReason = approve ? null : reason;
        topic.ReviewedByCustomerId = await CustomerIdAsync();
        topic.UpdatedOnUtc = DateTime.UtcNow;
        await _topicRepository.UpdateAsync(topic, false);
        await _log.AuditAsync(nameof(AicsTopic), topic.Id, approve ? ApprovalAction.Approved : ApprovalAction.Rejected, topic.ReviewedByCustomerId.Value, reason);

        return RedirectToRoute(AiContentStudioDefaults.Routes.Topics, new { status = (int)TopicStatus.Discovered });
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.MANAGE_CONTENT)]
    public async Task<IActionResult> TopicCreate(string title, ContentType type, int categoryId, string primaryKeyword, string angle)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            _notificationService.ErrorNotification("Enter a title.");
            return RedirectToRoute(AiContentStudioDefaults.Routes.Topics);
        }

        await _topicRepository.InsertAsync(new AicsTopic
        {
            Title = AutomationLogService.Truncate(title.Trim(), 400),
            ContentType = type,
            CategoryId = categoryId,
            PrimaryKeyword = AutomationLogService.Truncate(string.IsNullOrWhiteSpace(primaryKeyword) ? title.Trim() : primaryKeyword.Trim(), 200),
            Angle = angle,
            SearchIntent = type == ContentType.BlogPost ? "informational" : "commercial",
            RelevanceScore = 80,
            InterestScore = 50,
            Origin = "Editor",
            Fingerprint = TextSimilarity.Fingerprint(title) is { Length: > 0 } f ? f : Guid.NewGuid().ToString("N"),
            Status = TopicStatus.Approved,
            ReviewedByCustomerId = await CustomerIdAsync(),
            CreatedOnUtc = DateTime.UtcNow,
            UpdatedOnUtc = DateTime.UtcNow
        }, false);

        _notificationService.SuccessNotification("Topic added.");
        return RedirectToRoute(AiContentStudioDefaults.Routes.Topics);
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.MANAGE_CONTENT)]
    public async Task<IActionResult> DiscoverTopics(ContentType type, int categoryId, int count = 8)
    {
        await EnqueueManualAsync(JobType.DiscoverTopics, new JobPayload { ContentType = type, CategoryId = categoryId, Count = Math.Clamp(count, 3, 20) },
            $"manual-discover-{type}-{categoryId}");
        _notificationService.SuccessNotification("Topic research queued. New topics appear here in a few minutes.");
        return RedirectToRoute(AiContentStudioDefaults.Routes.Topics);
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.MANAGE_CONTENT)]
    public async Task<IActionResult> GenerateFromTopic(int id)
    {
        var topic = await _topicRepository.GetByIdAsync(id);
        if (topic is null || topic.Status is TopicStatus.InProgress or TopicStatus.Used)
        {
            _notificationService.WarningNotification("This topic is already being written or was used.");
            return RedirectToRoute(AiContentStudioDefaults.Routes.Topics);
        }

        topic.Status = TopicStatus.InProgress;
        await _topicRepository.UpdateAsync(topic, false);
        await EnqueueManualAsync(JobType.GenerateArticle, new JobPayload { TopicId = id, ContentType = topic.ContentType, CustomerId = await CustomerIdAsync() }, $"generate-topic-{id}");
        _notificationService.SuccessNotification("Writing queued. The article appears in the studio when research, writing and checks are done.");
        return RedirectToRoute(AiContentStudioDefaults.Routes.Articles);
    }

    #endregion

    #region Articles

    [CheckPermission(AiContentStudioDefaults.Permissions.VIEW)]
    public async Task<IActionResult> Articles(bool? news, ArticleStatus? status, string search, int page = 1)
    {
        var model = new ArticleListModel
        {
            News = news,
            Status = status,
            Search = search,
            Articles = await _articleService.SearchAsync(news, status, search, 0, Math.Max(0, page - 1), 25),
            CategoryNames = await CategoryNamesAsync(),
            FormatLocal = await LocalFormatterAsync()
        };
        return View(V + "Articles.cshtml", model);
    }

    [CheckPermission(AiContentStudioDefaults.Permissions.VIEW)]
    public async Task<IActionResult> ArticleEdit(int id)
    {
        var article = await _articleService.GetByIdAsync(id);
        if (article is null)
            return RedirectToRoute(AiContentStudioDefaults.Routes.Articles);

        return View(V + "ArticleEdit.cshtml", await PrepareEditModelAsync(article));
    }

    private async Task<ArticleEditModel> PrepareEditModelAsync(AicsArticle article)
    {
        var settings = await SettingsAsync();
        var tz = PlannerService.GetTimeZone(settings);
        var store = await _catalog.GetStoreAsync(settings.StoreId);

        var model = new ArticleEditModel
        {
            Id = article.Id,
            Title = article.Title,
            MetaTitle = article.MetaTitle,
            MetaDescription = article.MetaDescription,
            Slug = article.Slug,
            PrimaryKeyword = article.PrimaryKeyword,
            SecondaryKeywords = article.SecondaryKeywords,
            SearchIntent = article.SearchIntent,
            Summary = article.Summary,
            BodyHtml = article.BodyHtml,
            FaqJson = article.FaqJson,
            Tags = article.Tags,
            CallToAction = article.CallToAction,
            FeaturedImageAlt = article.FeaturedImageAlt,
            CategoryId = article.CategoryId,
            ArticleKind = article.ArticleKind,
            RelatedProductIds = article.RelatedProductIds,
            ScheduledForLocal = article.ScheduledForUtc.HasValue
                ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(article.ScheduledForUtc.Value, DateTimeKind.Utc), tz).ToString("yyyy-MM-ddTHH:mm")
                : null,
            Article = article,
            Report = ContentValidator.ReadReport(article.ValidationReportJson),
            Sources = await _articleService.GetSourcesAsync(article.Id),
            Versions = await _articleService.GetVersionsAsync(article.Id),
            History = await _approvalRepository.Table.Where(a => a.EntityName == nameof(AicsArticle) && a.EntityId == article.Id).OrderByDescending(a => a.Id).ToListAsync(),
            Categories = await CategoryItemsAsync(article.CategoryId),
            LinkedProducts = await _catalog.GetProductsByIdsAsync(ResearchService.ParseIds(article.RelatedProductIds), settings.StoreId),
            FormatLocal = await LocalFormatterAsync(),
            CanEdit = await CanAsync(AiContentStudioDefaults.Permissions.MANAGE_CONTENT),
            CanPublish = await CanAsync(AiContentStudioDefaults.Permissions.PUBLISH)
        };

        if (article.FeaturedPictureId > 0)
            model.FeaturedImageUrl = await _pictureService.GetPictureUrlAsync(article.FeaturedPictureId, 600);

        if (!string.IsNullOrEmpty(article.BodyHtml))
        {
            try { model.PreviewHtml = await _publishing.RenderAsync(settings, article); }
            catch (Exception ex) { model.PreviewHtml = $"<p>Preview unavailable: {System.Net.WebUtility.HtmlEncode(ex.Message)}</p>"; }
        }

        if (article.Status == ArticleStatus.Published && !string.IsNullOrEmpty(article.Slug))
            model.LiveUrl = CatalogContextService.StoreBaseUrl(store) + article.Slug;

        return model;
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.MANAGE_CONTENT)]
    public async Task<IActionResult> ArticleEdit(ArticleEditModel model, bool republish = false)
    {
        var article = await _articleService.GetByIdAsync(model.Id);
        if (article is null)
            return RedirectToRoute(AiContentStudioDefaults.Routes.Articles);

        var settings = await SettingsAsync();
        var customerId = await CustomerIdAsync();

        //editors may write links as [[product:ID|text]]; everything else is sanitized
        article.Title = AutomationLogService.Truncate(model.Title?.Trim(), 400);
        article.MetaTitle = AutomationLogService.Truncate(model.MetaTitle?.Trim(), 400);
        article.MetaDescription = AutomationLogService.Truncate(model.MetaDescription?.Trim(), 1000);
        article.Slug = AutomationLogService.Truncate(HtmlContentProcessor.Slugify(string.IsNullOrWhiteSpace(model.Slug) ? model.Title : model.Slug), 400);
        article.PrimaryKeyword = AutomationLogService.Truncate(model.PrimaryKeyword, 200);
        article.SecondaryKeywords = model.SecondaryKeywords;
        article.SearchIntent = model.SearchIntent;
        article.Summary = HtmlContentProcessor.ToPlainText(model.Summary);
        article.BodyHtml = HtmlContentProcessor.Sanitize(model.BodyHtml);
        article.FaqJson = NormalizeFaq(model.FaqJson);
        article.Tags = model.Tags;
        article.CallToAction = HtmlContentProcessor.ToPlainText(model.CallToAction);
        article.FeaturedImageAlt = AutomationLogService.Truncate(model.FeaturedImageAlt, 400);
        article.CategoryId = model.CategoryId;
        article.ArticleKind = model.ArticleKind;
        article.RelatedProductIds = string.Join(",", ResearchService.ParseIds(model.RelatedProductIds)
            .Union(HtmlContentProcessor.FindTokens(article.BodyHtml).Where(t => t.Kind == "product").Select(t => t.Id)));
        article.ScheduledForUtc = await ParseLocalAsync(model.ScheduledForLocal) ?? article.ScheduledForUtc;

        //an edit must be checked again before automation may publish it
        article.PassedValidation = false;
        if (article.Status is ArticleStatus.Scheduled)
            article.Status = ArticleStatus.PendingReview;

        await _articleService.UpdateAsync(article, "Edited by editor", customerId);
        await _log.AuditAsync(nameof(AicsArticle), article.Id, ApprovalAction.Edited, customerId);
        await EnqueueManualAsync(JobType.ValidateArticle, new JobPayload { ArticleId = article.Id, CustomerId = customerId }, $"validate-{article.Id}");

        if (republish && article.Status == ArticleStatus.Published && await CanAsync(AiContentStudioDefaults.Permissions.PUBLISH))
        {
            //the live copy is updated now; the re-check runs in the background and will flag problems
            await _publishing.PublishAsync(settings, article, customerId, overrideHold: true);
            _notificationService.SuccessNotification("Saved and republished. Checks are running again in the background.");
        }
        else
            _notificationService.SuccessNotification("Saved. Checks are running again in the background; refresh in a minute for the new report.");

        return RedirectToRoute(AiContentStudioDefaults.Routes.ArticleEdit, new { id = article.Id });
    }

    private static string NormalizeFaq(string json)
    {
        var items = HtmlContentProcessor.ParseFaq(json);
        return JsonSerializer.Serialize(items.Select(i => new FaqItem
        {
            Question = HtmlContentProcessor.ToPlainText(i.Question),
            Answer = HtmlContentProcessor.ToPlainText(i.Answer)
        }));
    }

    /// <summary>Editorial actions on an article</summary>
    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.MANAGE_CONTENT)]
    public async Task<IActionResult> ArticleAction(int id, string command, string comment, string scheduledForLocal, string instructions, int versionId = 0)
    {
        var article = await _articleService.GetByIdAsync(id);
        if (article is null)
            return RedirectToRoute(AiContentStudioDefaults.Routes.Articles);

        var settings = await SettingsAsync();
        var customerId = await CustomerIdAsync();
        var canPublish = await CanAsync(AiContentStudioDefaults.Permissions.PUBLISH);

        try
        {
            switch (command)
            {
                case "approve":
                    if (!canPublish)
                        return AccessDeniedView();
                    if (!article.PassedValidation)
                    {
                        _notificationService.ErrorNotification("This article has not passed its checks. Fix and re-check it, or use 'Publish now anyway'.");
                        break;
                    }
                    article.ScheduledForUtc = await ParseLocalAsync(scheduledForLocal) ?? article.ScheduledForUtc ?? DateTime.UtcNow;
                    await _articleService.ChangeStatusAsync(article, ArticleStatus.Approved, ApprovalAction.Approved, customerId, comment);
                    _notificationService.SuccessNotification($"Approved. It will be published at {(await LocalFormatterAsync())(article.ScheduledForUtc)}.");
                    break;

                case "publish":
                case "publish-override":
                    if (!canPublish)
                        return AccessDeniedView();
                    await EnqueueManualAsync(JobType.PublishArticle, new JobPayload { ArticleId = id, CustomerId = customerId, OverrideHold = command == "publish-override" }, $"publish-{id}");
                    if (command == "publish-override")
                        await _log.AuditAsync(nameof(AicsArticle), id, ApprovalAction.Released, customerId, $"Hold overridden: {comment}");
                    _notificationService.SuccessNotification("Publishing queued; it will be live within a minute.");
                    break;

                case "hold":
                    await _articleService.ChangeStatusAsync(article, ArticleStatus.Held, ApprovalAction.Held, customerId, comment);
                    break;

                case "reject":
                    await _articleService.ChangeStatusAsync(article, ArticleStatus.Archived, ApprovalAction.Rejected, customerId, comment);
                    break;

                case "unpublish":
                    if (!canPublish)
                        return AccessDeniedView();
                    await _publishing.UnpublishAsync(article, customerId, comment);
                    _notificationService.SuccessNotification("Removed from the site (the post is kept, hidden).");
                    break;

                case "revalidate":
                    await EnqueueManualAsync(JobType.ValidateArticle, new JobPayload { ArticleId = id, CustomerId = customerId }, $"validate-{id}");
                    _notificationService.SuccessNotification("Re-check queued.");
                    break;

                case "rewrite":
                    if (string.IsNullOrWhiteSpace(instructions))
                    {
                        _notificationService.ErrorNotification("Tell the AI what to change.");
                        break;
                    }
                    await EnqueueManualAsync(JobType.ValidateArticle, new JobPayload { ArticleId = id, CustomerId = customerId, Instructions = instructions.Trim() }, $"rewrite-{id}");
                    _notificationService.SuccessNotification("Rewrite queued. The previous text is kept as a version.");
                    break;

                case "image":
                    await EnqueueManualAsync(JobType.GenerateImage, new JobPayload { ArticleId = id, CustomerId = customerId }, $"image-{id}");
                    _notificationService.SuccessNotification("New featured image queued.");
                    break;

                case "restore":
                    var version = await _articleService.GetVersionByIdAsync(versionId);
                    if (version?.ArticleId == id)
                    {
                        article.Title = version.Title;
                        article.MetaTitle = version.MetaTitle;
                        article.MetaDescription = version.MetaDescription;
                        article.BodyHtml = version.BodyHtml;
                        article.FaqJson = version.FaqJson;
                        article.PassedValidation = false;
                        await _articleService.UpdateAsync(article, $"Restored version {version.VersionNumber}", customerId);
                        await EnqueueManualAsync(JobType.ValidateArticle, new JobPayload { ArticleId = id, CustomerId = customerId }, $"validate-{id}");
                        _notificationService.SuccessNotification($"Version {version.VersionNumber} restored; checks are running again.");
                    }
                    break;
            }
        }
        catch (InvalidOperationException ex)
        {
            _notificationService.ErrorNotification(ex.Message);
        }

        return RedirectToRoute(AiContentStudioDefaults.Routes.ArticleEdit, new { id });
    }

    #endregion

    #region Calendar

    [CheckPermission(AiContentStudioDefaults.Permissions.VIEW)]
    public async Task<IActionResult> Calendar(string month)
    {
        var settings = await SettingsAsync();
        var tz = PlannerService.GetTimeZone(settings);
        var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);
        var start = DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)
            ? m : new DateTime(nowLocal.Year, nowLocal.Month, 1);
        var fromUtc = TimeZoneInfo.ConvertTimeToUtc(start, tz);
        var toUtc = TimeZoneInfo.ConvertTimeToUtc(start.AddMonths(1), tz);

        var slots = await _slotRepository.Table.Where(s => s.PlannedForUtc >= fromUtc && s.PlannedForUtc < toUtc).ToListAsync();
        var articles = await _articleService.GetInRangeAsync(fromUtc, toUtc);
        var names = await CategoryNamesAsync();

        var entries = new List<CalendarEntry>();
        foreach (var article in articles)
        {
            var when = article.PublishedOnUtc ?? article.ScheduledForUtc ?? article.CreatedOnUtc;
            entries.Add(new CalendarEntry
            {
                ArticleId = article.Id,
                SlotId = slots.FirstOrDefault(s => s.ArticleId == article.Id)?.Id ?? 0,
                Local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(when, DateTimeKind.Utc), tz),
                Type = article.ContentType,
                Title = article.Title,
                Status = article.Status.ToString(),
                CategoryId = article.CategoryId
            });
        }

        foreach (var slot in slots.Where(s => s.ArticleId == 0 || articles.All(a => a.Id != s.ArticleId)))
        {
            entries.Add(new CalendarEntry
            {
                SlotId = slot.Id,
                Local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(slot.PlannedForUtc, DateTimeKind.Utc), tz),
                Type = slot.ContentType,
                Title = slot.Status == SlotStatus.Skipped ? $"(skipped) {slot.Note}" : "Open slot",
                Status = $"Slot: {slot.Status}",
                CategoryId = slot.CategoryId
            });
        }

        var model = new CalendarModel
        {
            MonthStartLocal = start,
            Entries = entries.OrderBy(e => e.Local).ToList(),
            CategoryNames = names,
            TimeZoneName = tz.DisplayName,
            CategoryDistribution = entries.Where(e => e.ArticleId > 0)
                .GroupBy(e => names.GetValueOrDefault(e.CategoryId, "General"))
                .ToDictionary(g => g.Key, g => g.Count())
        };
        return View(V + "Calendar.cshtml", model);
    }

    /// <summary>Drag-and-drop rescheduling: moves an article (or an empty slot) to another day, keeping its time of day</summary>
    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.MANAGE_CONTENT)]
    public async Task<IActionResult> Reschedule(int articleId, int slotId, string date)
    {
        var settings = await SettingsAsync();
        var tz = PlannerService.GetTimeZone(settings);
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return Json(new { success = false, message = "Invalid date" });

        var slot = slotId > 0 ? await _slotRepository.GetByIdAsync(slotId) : null;
        var article = articleId > 0 ? await _articleService.GetByIdAsync(articleId) : null;
        if (article?.Status == ArticleStatus.Published)
            return Json(new { success = false, message = "Published articles cannot be moved" });

        var currentUtc = article?.ScheduledForUtc ?? slot?.PlannedForUtc ?? DateTime.UtcNow;
        var timeOfDay = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(currentUtc, DateTimeKind.Utc), tz).TimeOfDay;
        var newUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(day.Add(timeOfDay), DateTimeKind.Unspecified), tz);
        if (newUtc < DateTime.UtcNow)
            return Json(new { success = false, message = "Cannot schedule in the past" });

        if (article is not null)
        {
            article.ScheduledForUtc = newUtc;
            await _articleService.UpdateAsync(article);
            await _log.AuditAsync(nameof(AicsArticle), article.Id, ApprovalAction.Scheduled, await CustomerIdAsync(), $"Rescheduled to {date}");
        }

        if (slot is not null)
        {
            slot.PlannedForUtc = newUtc;
            await _slotRepository.UpdateAsync(slot, false);
        }

        return Json(new { success = true });
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.MANAGE_CONTENT)]
    public async Task<IActionResult> SlotCommand(int slotId, string command, ContentType type, string dateLocal)
    {
        if (command == "add")
        {
            var utc = await ParseLocalAsync(dateLocal);
            if (utc is null || utc < DateTime.UtcNow)
                _notificationService.ErrorNotification("Pick a future date and time.");
            else
                await _slotRepository.InsertAsync(new AicsScheduleSlot { ContentType = type, PlannedForUtc = utc.Value, Status = SlotStatus.Planned, CreatedOnUtc = DateTime.UtcNow }, false);
        }
        else if (command == "skip" && await _slotRepository.GetByIdAsync(slotId) is { } slot && slot.ArticleId == 0)
        {
            slot.Status = SlotStatus.Skipped;
            slot.Note = "Skipped by editor";
            await _slotRepository.UpdateAsync(slot, false);
        }
        else if (command == "plan")
        {
            await _planner.EnsureSlotsAsync(await SettingsAsync());
            _notificationService.SuccessNotification("Calendar filled for the planning horizon.");
        }

        return RedirectToRoute(AiContentStudioDefaults.Routes.Calendar);
    }

    #endregion

    #region Sources

    [CheckPermission(AiContentStudioDefaults.Permissions.VIEW)]
    public async Task<IActionResult> Sources()
    {
        var feeds = await _feedRepository.Table.OrderBy(f => f.Name).ToListAsync();
        var model = new SourcesModel
        {
            Feeds = feeds,
            FeedNames = feeds.ToDictionary(f => f.Id, f => f.Name),
            RecentSources = await _sourceRepository.Table.OrderByDescending(s => s.Id).Take(50).ToListAsync(),
            Categories = await CategoryItemsAsync()
        };
        return View(V + "Sources.cshtml", model);
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.SETTINGS)]
    public async Task<IActionResult> FeedSave(int id, string name, string url, bool isFeed, FeedTrustLevel trustLevel, int categoryId, bool useForNews, bool useForBlog, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(name) || !Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            _notificationService.ErrorNotification("Enter a name and a full http(s) URL.");
            return RedirectToRoute(AiContentStudioDefaults.Routes.Sources);
        }

        var feed = id > 0 ? await _feedRepository.GetByIdAsync(id) : null;
        var isNew = feed is null;
        feed ??= new AicsSourceFeed { CreatedOnUtc = DateTime.UtcNow };
        feed.Name = AutomationLogService.Truncate(name.Trim(), 200);
        feed.Url = uri.ToString();
        feed.IsFeed = isFeed;
        feed.TrustLevel = trustLevel;
        feed.CategoryId = categoryId;
        feed.UseForNews = useForNews;
        feed.UseForBlog = useForBlog;
        feed.Enabled = enabled;

        if (isNew)
            await _feedRepository.InsertAsync(feed, false);
        else
            await _feedRepository.UpdateAsync(feed, false);

        _notificationService.SuccessNotification("Saved.");
        return RedirectToRoute(AiContentStudioDefaults.Routes.Sources);
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.SETTINGS)]
    public async Task<IActionResult> FeedDelete(int id)
    {
        if (await _feedRepository.GetByIdAsync(id) is { } feed)
            await _feedRepository.DeleteAsync(feed, false);
        return RedirectToRoute(AiContentStudioDefaults.Routes.Sources);
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.MANAGE_CONTENT)]
    public async Task<IActionResult> FetchFeedsNow()
    {
        await EnqueueManualAsync(JobType.FetchFeeds, new JobPayload(), "manual-feeds");
        _notificationService.SuccessNotification("Feed refresh queued.");
        return RedirectToRoute(AiContentStudioDefaults.Routes.Sources);
    }

    #endregion

    #region Jobs and logs

    [CheckPermission(AiContentStudioDefaults.Permissions.VIEW)]
    public async Task<IActionResult> Jobs(JobStatus? status, LogLevelType? minLevel, int page = 1)
    {
        var logs = _logRepository.Table;
        if (minLevel.HasValue)
            logs = logs.Where(l => l.LevelId >= (int)minLevel.Value);

        var model = new JobsModel
        {
            Status = status,
            MinLevel = minLevel,
            Jobs = await _queue.SearchAsync(status, Math.Max(0, page - 1), 30),
            Logs = await logs.OrderByDescending(l => l.Id).Take(100).ToListAsync()
        };
        return View(V + "Jobs.cshtml", model);
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.MANAGE_CONTENT)]
    public async Task<IActionResult> JobCommand(int id, string command)
    {
        var done = command == "retry" ? await _queue.RetryAsync(id) : await _queue.CancelAsync(id);
        if (done)
            _notificationService.SuccessNotification(command == "retry" ? "Job queued again." : "Job cancelled.");
        else
            _notificationService.WarningNotification("The job could not be changed in its current state.");
        return RedirectToRoute(AiContentStudioDefaults.Routes.Jobs);
    }

    #endregion

    #region Analytics

    [CheckPermission(AiContentStudioDefaults.Permissions.VIEW)]
    public async Task<IActionResult> Analytics(int days = 30)
    {
        days = Math.Clamp(days, 7, 365);
        var settings = await SettingsAsync();
        var names = await CategoryNamesAsync();
        var summaries = await _performance.GetSummariesAsync(days);
        var since = DateTime.UtcNow.AddDays(-days);

        var usage = await _usageRepository.Table.Where(u => u.CreatedOnUtc >= since).ToListAsync();

        var model = new AnalyticsModel
        {
            Days = days,
            Articles = summaries,
            Categories = summaries.GroupBy(s => s.CategoryId)
                .Select(g => (names.GetValueOrDefault(g.Key, "General"), g.Count(), g.Sum(s => s.Views), g.Sum(s => s.Clicks), g.Sum(s => s.ProductClicks), g.Sum(s => s.Conversions)))
                .OrderByDescending(x => x.Item3).ToList(),
            Usage = usage.GroupBy(u => (u.Provider, u.Model, u.Task))
                .Select(g => (g.Key.Provider.ToString(), g.Key.Model, g.Key.Task.ToString(), g.Count(), g.Count(u => !u.Success), (long)g.Sum(u => u.InputTokens + u.OutputTokens), g.Sum(u => u.EstimatedCostUsd)))
                .OrderByDescending(x => x.Item7).ToList(),
            SearchConsoleConfigured = _google.IsSearchConsoleConfigured(settings),
            AnalyticsConfigured = _google.IsAnalyticsConfigured(settings),
            TopQueries = await _performance.GetTopQueriesAsync(days, 30)
        };
        return View(V + "Analytics.cshtml", model);
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.MANAGE_CONTENT)]
    public async Task<IActionResult> SyncAnalyticsNow()
    {
        await EnqueueManualAsync(JobType.SyncPerformance, new JobPayload(), "manual-perf");
        _notificationService.SuccessNotification("Analytics sync queued.");
        return RedirectToRoute(AiContentStudioDefaults.Routes.Analytics);
    }

    #endregion

    #region Settings

    [CheckPermission(AiContentStudioDefaults.Permissions.SETTINGS)]
    public async Task<IActionResult> Configure()
    {
        var settings = await SettingsAsync();
        return View(V + "Configure.cshtml", await PrepareConfigurationAsync(settings));
    }

    private async Task<ConfigurationModel> PrepareConfigurationAsync(AiContentStudioSettings settings) => new()
    {
        Settings = settings,
        OpenAiKeySaved = !string.IsNullOrEmpty(settings.OpenAiApiKeyEncrypted),
        GeminiKeySaved = !string.IsNullOrEmpty(settings.GeminiApiKeyEncrypted),
        GoogleKeySaved = !string.IsNullOrEmpty(settings.GoogleServiceAccountJsonEncrypted),
        NewsPluginAvailable = await _newsPublisher.IsAvailableAsync(),
        Stores = (await _storeService.GetAllStoresAsync()).Select(s => new SelectListItem(s.Name, s.Id.ToString(), s.Id == settings.StoreId)).ToList(),
        Languages = (await _languageService.GetAllLanguagesAsync(true)).Select(l => new SelectListItem(l.Name, l.Id.ToString(), l.Id == settings.LanguageId)).ToList(),
        TimeZones = TimeZoneItems(settings)
    };

    /// <summary>
    /// The server's time zones, always including and selecting the configured one: Windows and Linux use different ids
    /// ("Eastern Standard Time" / "America/New_York"), and an unselected list would silently save its first entry
    /// </summary>
    private static List<SelectListItem> TimeZoneItems(AiContentStudioSettings settings)
    {
        var configured = PlannerService.GetTimeZone(settings);
        var items = TimeZoneInfo.GetSystemTimeZones()
            .Select(t => new SelectListItem(t.DisplayName, t.Id, t.Id == settings.TimeZoneId))
            .ToList();
        if (!items.Any(i => i.Selected))
        {
            var match = items.FirstOrDefault(i => i.Value == configured.Id)
                ?? items.FirstOrDefault(i => TimeZoneInfo.TryConvertWindowsIdToIanaId(settings.TimeZoneId ?? string.Empty, out var iana) && i.Value == iana);
            //asp-for selects by value, so the matching entry carries the configured id
            if (match is not null)
            {
                match.Value = settings.TimeZoneId;
                match.Selected = true;
            }
            else
                items.Insert(0, new SelectListItem(configured.DisplayName, settings.TimeZoneId ?? configured.Id, true));
        }

        return items;
    }

    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.SETTINGS)]
    public async Task<IActionResult> Configure(ConfigurationModel model)
    {
        var current = await SettingsAsync();
        //bind posted values onto a copy of the saved settings so fields missing from the form keep their saved values
        var settings = await SettingsAsync();
        await TryUpdateModelAsync(settings, "Settings");

        //secrets never come from the bound settings object: only from the dedicated write-only fields
        settings.OpenAiApiKeyEncrypted = model.ClearOpenAiApiKey ? null : !string.IsNullOrWhiteSpace(model.OpenAiApiKey) ? _credentials.Protect(model.OpenAiApiKey) : current.OpenAiApiKeyEncrypted;
        settings.GeminiApiKeyEncrypted = model.ClearGeminiApiKey ? null : !string.IsNullOrWhiteSpace(model.GeminiApiKey) ? _credentials.Protect(model.GeminiApiKey) : current.GeminiApiKeyEncrypted;
        if (model.ClearGoogleServiceAccountJson)
            settings.GoogleServiceAccountJsonEncrypted = null;
        else if (!string.IsNullOrWhiteSpace(model.GoogleServiceAccountJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(model.GoogleServiceAccountJson);
                if (!doc.RootElement.TryGetProperty("private_key", out _) || !doc.RootElement.TryGetProperty("client_email", out _))
                    throw new JsonException();
                settings.GoogleServiceAccountJsonEncrypted = _credentials.Protect(model.GoogleServiceAccountJson);
            }
            catch (JsonException)
            {
                _notificationService.ErrorNotification("The Google service account key must be the JSON key file of a service account.");
                settings.GoogleServiceAccountJsonEncrypted = current.GoogleServiceAccountJsonEncrypted;
            }
        }
        else
            settings.GoogleServiceAccountJsonEncrypted = current.GoogleServiceAccountJsonEncrypted;

        //automation state is changed only from the dashboard buttons
        settings.AutomationEnabled = current.AutomationEnabled;
        settings.AutomationPaused = current.AutomationPaused;

        //sanity limits
        settings.MinQualityScore = Math.Clamp(settings.MinQualityScore, 0, 100);
        settings.MinFactCheckScore = Math.Clamp(settings.MinFactCheckScore, 0, 100);
        settings.MinOriginalityScore = Math.Clamp(settings.MinOriginalityScore, 0, 100);
        settings.MinSeoScore = Math.Clamp(settings.MinSeoScore, 0, 100);
        settings.BlogPostsPerWeek = Math.Clamp(settings.BlogPostsPerWeek, 0, 35);
        settings.NewsPostsPerWeek = Math.Clamp(settings.NewsPostsPerWeek, 0, 35);
        settings.BuyingGuidesPerWeek = Math.Clamp(settings.BuyingGuidesPerWeek, 0, 14);
        settings.MinVerifiedSourcesNews = Math.Max(1, settings.MinVerifiedSourcesNews);
        settings.DuplicateSimilarityThreshold = Math.Clamp(settings.DuplicateSimilarityThreshold, 0.05, 0.9);
        settings.MonthlyBudgetUsd = Math.Max(0, settings.MonthlyBudgetUsd);
        settings.DailyBudgetUsd = Math.Max(0, settings.DailyBudgetUsd);

        await _settingService.SaveSettingAsync(settings);
        await _activityService.InsertActivityAsync("EditSettings", "AI Content Studio settings changed");
        await _log.InfoAsync("Settings", $"Settings changed by customer #{await CustomerIdAsync()}");
        _notificationService.SuccessNotification("Settings saved.");
        var (capacity, requested) = PlannerService.WeeklyCapacity(settings);
        if (requested > capacity)
            _notificationService.WarningNotification($"The calendar can hold {capacity} articles a week with these publishing days, times and minimum gap, " +
                $"but the weekly targets add up to {requested}. Add publishing times or days, or lower the targets or the minimum gap; otherwise blog posts are planned last and some will not get a slot.");
        return RedirectToRoute(AiContentStudioDefaults.Routes.Configure);
    }

    /// <summary>Sends a tiny request to a provider to confirm the key and model work</summary>
    [HttpPost]
    [CheckPermission(AiContentStudioDefaults.Permissions.SETTINGS)]
    public async Task<IActionResult> TestProvider(AiProviderType provider)
    {
        var settings = await SettingsAsync();
        settings.EnableProviderFallback = false;
        settings.WritingProvider = provider;
        settings.MaxRetries = 1;
        try
        {
            var result = await _aiService.GenerateTextAsync(new AiTextRequest
            {
                Task = AiTask.Writing,
                UseFastModel = true,
                MaxOutputTokens = 2000,
                SystemPrompt = "Reply with the single word OK.",
                UserPrompt = "Connection test."
            }, settings);
            _notificationService.SuccessNotification($"{provider} works ({result.Model}): {AutomationLogService.Truncate(result.Text, 50)}");
        }
        catch (Exception ex) when (ex is AiProviderException or BudgetExceededException)
        {
            _notificationService.ErrorNotification($"{provider} test failed: {ex.Message}");
        }

        return RedirectToRoute(AiContentStudioDefaults.Routes.Configure);
    }

    #endregion
}
