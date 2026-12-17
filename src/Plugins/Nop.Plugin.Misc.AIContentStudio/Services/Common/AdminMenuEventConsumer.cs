using Nop.Services.Events;
using Nop.Services.Plugins;
using Nop.Web.Framework.Events;
using Nop.Web.Framework.Menu;
using Nop.Web.Framework.Mvc.Routing;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Common;

/// <summary>Adds the "AI Content Studio" section to the admin menu, after Content management</summary>
public class AdminMenuEventConsumer : IConsumer<AdminMenuCreatedEvent>
{
    private readonly INopUrlHelper _nopUrlHelper;
    private readonly IPluginService _pluginService;

    public AdminMenuEventConsumer(INopUrlHelper nopUrlHelper, IPluginService pluginService)
    {
        _nopUrlHelper = nopUrlHelper;
        _pluginService = pluginService;
    }

    public async Task HandleEventAsync(AdminMenuCreatedEvent eventMessage)
    {
        var descriptor = await _pluginService.GetPluginDescriptorBySystemNameAsync<IPlugin>(AiContentStudioDefaults.SystemName);
        if (descriptor?.Installed != true)
            return;

        AdminMenuItem Item(string name, string title, string route, string icon, string permission) => new()
        {
            SystemName = $"{AiContentStudioDefaults.MenuSystemName}.{name}",
            Title = title,
            Url = _nopUrlHelper.RouteUrl(route),
            IconClass = icon,
            PermissionNames = new List<string> { permission }
        };

        var root = new AdminMenuItem
        {
            SystemName = AiContentStudioDefaults.MenuSystemName,
            Title = "AI Content Studio",
            IconClass = "fas fa-wand-magic-sparkles",
            PermissionNames = new List<string> { AiContentStudioDefaults.Permissions.VIEW },
            ChildNodes = new List<AdminMenuItem>
            {
                Item("Dashboard", "Dashboard", AiContentStudioDefaults.Routes.Dashboard, "far fa-dot-circle", AiContentStudioDefaults.Permissions.VIEW),
                Item("Topics", "Topic research", AiContentStudioDefaults.Routes.Topics, "far fa-dot-circle", AiContentStudioDefaults.Permissions.VIEW),
                Item("Articles", "Blog & News studio", AiContentStudioDefaults.Routes.Articles, "far fa-dot-circle", AiContentStudioDefaults.Permissions.VIEW),
                Item("Calendar", "Content calendar", AiContentStudioDefaults.Routes.Calendar, "far fa-dot-circle", AiContentStudioDefaults.Permissions.VIEW),
                Item("Sources", "Sources & feeds", AiContentStudioDefaults.Routes.Sources, "far fa-dot-circle", AiContentStudioDefaults.Permissions.VIEW),
                Item("Analytics", "Analytics", AiContentStudioDefaults.Routes.Analytics, "far fa-dot-circle", AiContentStudioDefaults.Permissions.VIEW),
                Item("Jobs", "Jobs & logs", AiContentStudioDefaults.Routes.Jobs, "far fa-dot-circle", AiContentStudioDefaults.Permissions.VIEW),
                Item("Settings", "Settings", AiContentStudioDefaults.Routes.Configure, "far fa-dot-circle", AiContentStudioDefaults.Permissions.SETTINGS)
            }
        };

        if (!eventMessage.RootMenuItem.InsertAfter("Content Management", root))
            eventMessage.RootMenuItem.ChildNodes.Add(root);
    }
}
