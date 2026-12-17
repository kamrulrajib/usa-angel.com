using Nop.Core.Domain.Cms;
using Nop.Core.Domain.Localization;
using Nop.Plugin.Misc.AIContentStudio.Components;
using Nop.Services.Cms;
using Nop.Services.Common;
using Nop.Services.Configuration;
using Nop.Services.Plugins;
using Nop.Services.Stores;
using Nop.Web.Framework.Infrastructure;
using Nop.Web.Framework.Mvc.Routing;

namespace Nop.Plugin.Misc.AIContentStudio;

/// <summary>
/// AI Content Studio. Installing it only adds this plugin's own tables, settings and permissions;
/// it does not change nopCommerce core files or existing blog/news content.
/// </summary>
public class AiContentStudioPlugin : BasePlugin, IMiscPlugin, IWidgetPlugin
{
    private readonly INopUrlHelper _nopUrlHelper;
    private readonly ISettingService _settingService;
    private readonly IStoreService _storeService;
    private readonly LocalizationSettings _localizationSettings;
    private readonly WidgetSettings _widgetSettings;

    public AiContentStudioPlugin(INopUrlHelper nopUrlHelper,
        ISettingService settingService,
        IStoreService storeService,
        LocalizationSettings localizationSettings,
        WidgetSettings widgetSettings)
    {
        _nopUrlHelper = nopUrlHelper;
        _settingService = settingService;
        _storeService = storeService;
        _localizationSettings = localizationSettings;
        _widgetSettings = widgetSettings;
    }

    public override string GetConfigurationPageUrl() => _nopUrlHelper.RouteUrl(AiContentStudioDefaults.Routes.Configure);

    public override async Task InstallAsync()
    {
        var store = (await _storeService.GetAllStoresAsync()).First();

        //automation starts OFF and in review mode: nothing is generated or published until an administrator turns it on
        await _settingService.SaveSettingAsync(new AiContentStudioSettings
        {
            StoreId = store.Id,
            LanguageId = store.DefaultLanguageId > 0 ? store.DefaultLanguageId : _localizationSettings.DefaultAdminLanguageId,
            AutomationEnabled = false,
            PublishingMode = Domain.PublishingMode.ReviewAndApproval
        });

        if (!_widgetSettings.ActiveWidgetSystemNames.Contains(AiContentStudioDefaults.SystemName))
        {
            _widgetSettings.ActiveWidgetSystemNames.Add(AiContentStudioDefaults.SystemName);
            await _settingService.SaveSettingAsync(_widgetSettings);
        }

        await base.InstallAsync();
    }

    public override async Task UninstallAsync()
    {
        //published blog posts and news items stay where they are; only the studio's own data is removed
        await _settingService.DeleteSettingAsync<AiContentStudioSettings>();

        if (_widgetSettings.ActiveWidgetSystemNames.Contains(AiContentStudioDefaults.SystemName))
        {
            _widgetSettings.ActiveWidgetSystemNames.Remove(AiContentStudioDefaults.SystemName);
            await _settingService.SaveSettingAsync(_widgetSettings);
        }

        await base.UninstallAsync();
    }

    public bool HideInWidgetList => false;

    public Task<IList<string>> GetWidgetZonesAsync() => Task.FromResult<IList<string>>(new List<string>
    {
        PublicWidgetZones.HeadHtmlTag,
        PublicWidgetZones.BlogPostPageBeforeComments,
        PublicWidgetZones.BodyEndHtmlTagBefore
    });

    public Type GetWidgetViewComponent(string widgetZone)
    {
        if (widgetZone == PublicWidgetZones.HeadHtmlTag)
            return typeof(AicsStructuredDataViewComponent);
        if (widgetZone == PublicWidgetZones.BlogPostPageBeforeComments)
            return typeof(AicsProductCardsViewComponent);
        return typeof(AicsTrackingViewComponent);
    }
}
