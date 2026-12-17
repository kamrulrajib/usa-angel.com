using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nop.Core.Infrastructure;
using Nop.Plugin.Misc.AIContentStudio.Services.Ai;
using Nop.Plugin.Misc.AIContentStudio.Services.Analytics;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;
using Nop.Plugin.Misc.AIContentStudio.Services.Content;
using Nop.Plugin.Misc.AIContentStudio.Services.Images;
using Nop.Plugin.Misc.AIContentStudio.Services.Publishing;
using Nop.Plugin.Misc.AIContentStudio.Services.Research;
using Nop.Plugin.Misc.AIContentStudio.Services.Scheduling;
using Nop.Web.Framework.Infrastructure.Extensions;

namespace Nop.Plugin.Misc.AIContentStudio.Infrastructure;

public class NopStartup : INopStartup
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        //AI provider calls: uses the store's configured outbound proxy, if any
        services.AddHttpClient(AiContentStudioDefaults.HttpClientName).WithProxy();

        //research fetches: redirects are followed manually so every hop is checked (SSRF protection)
        services.AddHttpClient(AiContentStudioDefaults.ResearchHttpClientName, client => client.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            });

        services.AddScoped<CredentialService>();
        services.AddScoped<AutomationLogService>();
        services.AddScoped<NotificationService>();

        //AI providers: add a new vendor by registering another IAiProvider
        services.AddScoped<IAiProvider, OpenAiProvider>();
        services.AddScoped<IAiProvider, GeminiProvider>();
        services.AddScoped<AiUsageService>();
        services.AddScoped<AiService>();

        services.AddScoped<SafeWebFetcher>();
        services.AddScoped<SourceService>();
        services.AddScoped<ResearchService>();
        services.AddScoped<CatalogContextService>();

        services.AddScoped<ArticleService>();
        services.AddScoped<ContentValidator>();
        services.AddScoped<ArticleGenerationService>();
        services.AddScoped<ImageService>();

        services.AddScoped<NewsPublisher>();
        services.AddScoped<PublishingService>();

        services.AddScoped<GoogleApiClient>();
        services.AddScoped<PerformanceService>();

        services.AddScoped<JobQueueService>();
        services.AddScoped<JobExecutor>();
        services.AddScoped<PlannerService>();
        services.AddHostedService<ContentWorkerHostedService>();
    }

    public void Configure(IApplicationBuilder application)
    {
    }

    public int Order => 3100;
}
