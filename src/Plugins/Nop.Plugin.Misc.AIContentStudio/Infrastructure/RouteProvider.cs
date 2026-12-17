using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Nop.Web.Framework;
using Nop.Web.Framework.Mvc.Routing;

namespace Nop.Plugin.Misc.AIContentStudio.Infrastructure;

public class RouteProvider : IRouteProvider
{
    public void RegisterRoutes(IEndpointRouteBuilder endpointRouteBuilder)
    {
        void Admin(string name, string pattern, string action) =>
            endpointRouteBuilder.MapControllerRoute(name, pattern, new { controller = "AiContentStudio", action, area = AreaNames.ADMIN });

        Admin(AiContentStudioDefaults.Routes.Dashboard, "Admin/AIContentStudio", "Dashboard");
        Admin(AiContentStudioDefaults.Routes.Topics, "Admin/AIContentStudio/Topics", "Topics");
        Admin(AiContentStudioDefaults.Routes.Articles, "Admin/AIContentStudio/Articles", "Articles");
        Admin(AiContentStudioDefaults.Routes.ArticleEdit, "Admin/AIContentStudio/Articles/{id:min(1)}", "ArticleEdit");
        Admin(AiContentStudioDefaults.Routes.Calendar, "Admin/AIContentStudio/Calendar", "Calendar");
        Admin(AiContentStudioDefaults.Routes.Sources, "Admin/AIContentStudio/Sources", "Sources");
        Admin(AiContentStudioDefaults.Routes.Jobs, "Admin/AIContentStudio/Jobs", "Jobs");
        Admin(AiContentStudioDefaults.Routes.Analytics, "Admin/AIContentStudio/Analytics", "Analytics");
        Admin(AiContentStudioDefaults.Routes.Configure, "Admin/AIContentStudio/Settings", "Configure");

        endpointRouteBuilder.MapControllerRoute(AiContentStudioDefaults.Routes.Track, "aics/track",
            new { controller = "AiContentStudioTracking", action = "Track" });
    }

    //registered before nopCommerce's generic "{area}/{controller}/{action}/{id?}" route, which would otherwise
    //match Admin/AIContentStudio/Articles/{id} as the list action
    public int Priority => 100;
}
