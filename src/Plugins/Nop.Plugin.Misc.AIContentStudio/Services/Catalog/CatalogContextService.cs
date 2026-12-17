using Nop.Core.Domain.Catalog;
using Nop.Core.Domain.Stores;
using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Services.Publishing;
using Nop.Services.Blogs;
using Nop.Services.Catalog;
using Nop.Services.Html;
using Nop.Services.Seo;
using Nop.Services.Stores;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Catalog;

public class CategoryInfo
{
    public int Id { get; set; }
    public int ParentId { get; set; }
    public string Name { get; set; }
    public string Path { get; set; }
    public int ProductCount { get; set; }
    public string Url { get; set; }
}

public class ProductInfo
{
    public int Id { get; set; }
    public string Name { get; set; }
    public string ShortDescription { get; set; }
    public string Brand { get; set; }
    public string Url { get; set; }
    public int CategoryId { get; set; }
}

public class ExistingPostInfo
{
    public string Kind { get; set; }
    public int Id { get; set; }
    public string Title { get; set; }
    public string Url { get; set; }
    public string Text { get; set; }
    public DateTime CreatedOnUtc { get; set; }
}

/// <summary>
/// Reads categories, products and existing posts straight from the live nopCommerce database.
/// Nothing about the catalog is hardcoded, so new categories and products are picked up automatically.
/// </summary>
public class CatalogContextService
{
    private readonly IBlogService _blogService;
    private readonly ICategoryService _categoryService;
    private readonly IManufacturerService _manufacturerService;
    private readonly IProductService _productService;
    private readonly IRepository<ProductCategory> _productCategoryRepository;
    private readonly IStoreService _storeService;
    private readonly IUrlRecordService _urlRecordService;
    private readonly IHtmlFormatter _htmlFormatter;

    private readonly NewsPublisher _newsPublisher;

    public CatalogContextService(IBlogService blogService,
        ICategoryService categoryService,
        IManufacturerService manufacturerService,
        IProductService productService,
        IRepository<ProductCategory> productCategoryRepository,
        IStoreService storeService,
        IUrlRecordService urlRecordService,
        IHtmlFormatter htmlFormatter,
        NewsPublisher newsPublisher)
    {
        _newsPublisher = newsPublisher;
        _blogService = blogService;
        _categoryService = categoryService;
        _manufacturerService = manufacturerService;
        _productService = productService;
        _productCategoryRepository = productCategoryRepository;
        _storeService = storeService;
        _urlRecordService = urlRecordService;
        _htmlFormatter = htmlFormatter;
    }

    public async Task<Store> GetStoreAsync(int storeId)
    {
        var store = storeId > 0 ? await _storeService.GetStoreByIdAsync(storeId) : null;
        return store ?? (await _storeService.GetAllStoresAsync()).First();
    }

    public static string StoreBaseUrl(Store store) => (store.Url ?? string.Empty).TrimEnd('/') + "/";

    /// <summary>All published categories with their full path and number of mapped products</summary>
    public async Task<IList<CategoryInfo>> GetCategoriesAsync(int storeId)
    {
        var store = await GetStoreAsync(storeId);
        var categories = await _categoryService.GetAllCategoriesAsync(store.Id);
        var counts = await _productCategoryRepository.Table
            .GroupBy(pc => pc.CategoryId)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CategoryId, x => x.Count);

        var result = new List<CategoryInfo>();
        foreach (var category in categories)
        {
            result.Add(new CategoryInfo
            {
                Id = category.Id,
                ParentId = category.ParentCategoryId,
                Name = category.Name,
                Path = await _categoryService.GetFormattedBreadCrumbAsync(category, categories),
                ProductCount = counts.GetValueOrDefault(category.Id),
                Url = StoreBaseUrl(store) + await _urlRecordService.GetSeNameAsync(category)
            });
        }

        return result;
    }

    public async Task<CategoryInfo> GetCategoryAsync(int categoryId, int storeId) =>
        categoryId == 0 ? null : (await GetCategoriesAsync(storeId)).FirstOrDefault(c => c.Id == categoryId);

    /// <summary>
    /// Published, individually visible products in the category (and its subcategories) that match the keywords.
    /// Falls back to the category's top products when no keyword matches.
    /// </summary>
    public async Task<IList<ProductInfo>> FindProductsAsync(int categoryId, IEnumerable<string> keywords, int storeId, int max)
    {
        var store = await GetStoreAsync(storeId);
        var categoryIds = new List<int>();
        if (categoryId > 0)
        {
            categoryIds.Add(categoryId);
            categoryIds.AddRange(await _categoryService.GetChildCategoryIdsAsync(categoryId, store.Id));
        }

        var found = new Dictionary<int, Product>();
        foreach (var keyword in (keywords ?? Enumerable.Empty<string>()).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase).Take(6))
        {
            var matches = await _productService.SearchProductsAsync(pageSize: max, categoryIds: categoryIds.Count > 0 ? categoryIds : null,
                storeId: store.Id, visibleIndividuallyOnly: true, keywords: keyword.Trim(), searchDescriptions: false, orderBy: ProductSortingEnum.Position);
            foreach (var p in matches)
                found.TryAdd(p.Id, p);
            if (found.Count >= max)
                break;
        }

        if (found.Count < max && categoryIds.Count > 0)
        {
            var top = await _productService.SearchProductsAsync(pageSize: max, categoryIds: categoryIds, storeId: store.Id,
                visibleIndividuallyOnly: true, orderBy: ProductSortingEnum.Position);
            foreach (var p in top)
            {
                if (found.Count >= max)
                    break;
                found.TryAdd(p.Id, p);
            }
        }

        var result = new List<ProductInfo>();
        foreach (var product in found.Values.Take(max))
            result.Add(await ToInfoAsync(product, store, categoryId));

        return result;
    }

    public async Task<IList<ProductInfo>> GetProductsByIdsAsync(IEnumerable<int> ids, int storeId)
    {
        var store = await GetStoreAsync(storeId);
        var products = await _productService.GetProductsByIdsAsync(ids.Distinct().ToArray());
        var result = new List<ProductInfo>();
        foreach (var product in products.Where(p => p.Published && !p.Deleted))
            result.Add(await ToInfoAsync(product, store, 0));
        return result;
    }

    private async Task<ProductInfo> ToInfoAsync(Product product, Store store, int categoryId)
    {
        var manufacturer = (await _manufacturerService.GetProductManufacturersByProductIdAsync(product.Id)).FirstOrDefault();
        var brand = manufacturer is null ? null : (await _manufacturerService.GetManufacturerByIdAsync(manufacturer.ManufacturerId))?.Name;
        var shortDescription = _htmlFormatter.StripTags(product.ShortDescription ?? string.Empty);

        return new ProductInfo
        {
            Id = product.Id,
            Name = product.Name,
            ShortDescription = shortDescription.Length > 300 ? shortDescription[..300] : shortDescription,
            Brand = brand,
            CategoryId = categoryId,
            Url = StoreBaseUrl(store) + await _urlRecordService.GetSeNameAsync(product)
        };
    }

    /// <summary>Existing blog posts (all of them, including ones not written by the studio) for linking and duplicate checks</summary>
    /// <summary>The store's existing blog posts and News plugin items (including hidden ones)</summary>
    public async Task<IList<ExistingPostInfo>> GetExistingPostsAsync(int storeId, int languageId, bool includeText)
    {
        var store = await GetStoreAsync(storeId);
        var posts = await _blogService.GetAllBlogPostsAsync(store.Id, languageId, showHidden: true);
        var result = new List<ExistingPostInfo>();
        foreach (var post in posts)
        {
            result.Add(new ExistingPostInfo
            {
                Kind = "blog",
                Id = post.Id,
                Title = post.Title,
                CreatedOnUtc = post.StartDateUtc ?? post.CreatedOnUtc,
                Url = StoreBaseUrl(store) + await _urlRecordService.GetSeNameAsync(post),
                Text = includeText ? _htmlFormatter.StripTags(post.Body ?? string.Empty) : null
            });
        }

        result.AddRange(await _newsPublisher.GetExistingAsync(store.Id, StoreBaseUrl(store), languageId,
            includeText ? html => _htmlFormatter.StripTags(html ?? string.Empty) : null));

        return result;
    }
}
