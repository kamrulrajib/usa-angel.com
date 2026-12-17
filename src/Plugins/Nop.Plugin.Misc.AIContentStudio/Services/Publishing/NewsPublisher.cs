using Microsoft.Extensions.DependencyInjection;
using Nop.Plugin.Misc.News.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;
using Nop.Plugin.Misc.News.Services;
using Nop.Services.Plugins;
using Nop.Services.Seo;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Publishing;

/// <summary>
/// Publishes to the News plugin that ships with nopCommerce 5.00 (news is no longer part of the core).
/// All News plugin types are touched only inside this class, so the studio keeps working for blog posts
/// when the News plugin is not installed.
/// </summary>
public class NewsPublisher
{
    private readonly IPluginService _pluginService;
    private readonly IServiceProvider _serviceProvider;
    private readonly IUrlRecordService _urlRecordService;

    public NewsPublisher(IPluginService pluginService, IServiceProvider serviceProvider, IUrlRecordService urlRecordService)
    {
        _pluginService = pluginService;
        _serviceProvider = serviceProvider;
        _urlRecordService = urlRecordService;
    }

    public async Task<bool> IsAvailableAsync()
    {
        try
        {
            var descriptor = await _pluginService.GetPluginDescriptorBySystemNameAsync<IPlugin>(AiContentStudioDefaults.NewsPluginSystemName);
            return descriptor?.Installed == true && GetNewsService() is not null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or TypeLoadException or FileLoadException)
        {
            return false;
        }
    }

    private object GetNewsService() => _serviceProvider.GetService(typeof(NewsService));

    /// <summary>Existing news items (all of them, including hidden), for duplicate checks, topic research and internal links</summary>
    public async Task<IList<ExistingPostInfo>> GetExistingAsync(int storeId, string storeUrl, int languageId, Func<string, string> toText)
    {
        var result = new List<ExistingPostInfo>();
        if (!await IsAvailableAsync() || GetNewsService() is not NewsService service)
            return result;

        foreach (var item in await service.GetAllNewsAsync(languageId, storeId, showHidden: true))
        {
            result.Add(new ExistingPostInfo
            {
                Kind = "news",
                Id = item.Id,
                Title = item.Title,
                CreatedOnUtc = item.StartDateUtc ?? item.CreatedOnUtc,
                Url = storeUrl + await _urlRecordService.GetSeNameAsync(item),
                Text = toText?.Invoke($"{item.Short} {item.Full}")
            });
        }

        return result;
    }

    public record NewsContent(int LanguageId, string Title, string Short, string Full, string MetaTitle, string MetaDescription,
        string MetaKeywords, string Slug, bool AllowComments, DateTime StartDateUtc);

    /// <summary>Creates or updates the news item and returns its id and URL slug</summary>
    public async Task<(int Id, string SeName)> SaveAsync(int existingId, NewsContent content)
    {
        var service = (NewsService)GetNewsService() ?? throw new InvalidOperationException("The News plugin (Misc.News) is not installed");

        var item = existingId > 0 ? await service.GetNewsByIdAsync(existingId) : null;
        if (item is null)
        {
            //a retry after a crash must not create a second copy: adopt an item with the same title created recently
            var recent = await service.GetAllNewsAsync(content.LanguageId, 0, 0, 20, showHidden: true, title: content.Title);
            item = recent.FirstOrDefault(n => n.Title == content.Title && n.CreatedOnUtc > DateTime.UtcNow.AddDays(-2));
        }

        var isNew = item is null;
        item ??= new NewsItem { CreatedOnUtc = DateTime.UtcNow };
        item.LanguageId = content.LanguageId;
        item.Title = content.Title;
        item.Short = content.Short;
        item.Full = content.Full;
        item.Published = true;
        item.StartDateUtc = content.StartDateUtc;
        item.EndDateUtc = null;
        item.AllowComments = content.AllowComments;
        item.MetaTitle = content.MetaTitle;
        item.MetaDescription = content.MetaDescription;
        item.MetaKeywords = content.MetaKeywords;
        item.LimitedToStores = false;

        if (isNew)
            await service.InsertNewsAsync(item);
        else
            await service.UpdateNewsAsync(item);

        var seName = await _urlRecordService.ValidateSeNameAsync(item, content.Slug, item.Title, true);
        await _urlRecordService.SaveSlugAsync(item, seName, 0);
        return (item.Id, seName);
    }

    public async Task UnpublishAsync(int newsItemId)
    {
        if (GetNewsService() is not NewsService service)
            return;

        var item = await service.GetNewsByIdAsync(newsItemId);
        if (item is null)
            return;

        item.Published = false;
        await service.UpdateNewsAsync(item);
    }
}
