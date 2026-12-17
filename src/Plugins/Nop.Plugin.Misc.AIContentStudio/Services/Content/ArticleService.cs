using Nop.Core;
using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Content;

/// <summary>Storage of studio articles, their citations and their version history</summary>
public class ArticleService
{
    private readonly AutomationLogService _log;
    private readonly IRepository<AicsArticle> _articleRepository;
    private readonly IRepository<AicsArticleSource> _articleSourceRepository;
    private readonly IRepository<AicsArticleVersion> _versionRepository;
    private readonly IRepository<AicsSource> _sourceRepository;

    public ArticleService(AutomationLogService log,
        IRepository<AicsArticle> articleRepository,
        IRepository<AicsArticleSource> articleSourceRepository,
        IRepository<AicsArticleVersion> versionRepository,
        IRepository<AicsSource> sourceRepository)
    {
        _log = log;
        _articleRepository = articleRepository;
        _articleSourceRepository = articleSourceRepository;
        _versionRepository = versionRepository;
        _sourceRepository = sourceRepository;
    }

    public Task<AicsArticle> GetByIdAsync(int id) => _articleRepository.GetByIdAsync(id);

    public async Task<AicsArticle> GetByBlogPostIdAsync(int blogPostId) =>
        blogPostId == 0 ? null : await _articleRepository.Table.FirstOrDefaultAsync(a => a.BlogPostId == blogPostId);

    public async Task<AicsArticle> GetByNewsItemIdAsync(int newsItemId) =>
        newsItemId == 0 ? null : await _articleRepository.Table.FirstOrDefaultAsync(a => a.NewsItemId == newsItemId);

    public async Task<IPagedList<AicsArticle>> SearchAsync(bool? news = null, ArticleStatus? status = null, string text = null,
        int categoryId = 0, int pageIndex = 0, int pageSize = 25)
    {
        var query = _articleRepository.Table;
        if (news == true)
            query = query.Where(a => a.ContentTypeId == (int)ContentType.News);
        else if (news == false)
            query = query.Where(a => a.ContentTypeId != (int)ContentType.News);
        if (status.HasValue)
            query = query.Where(a => a.StatusId == (int)status.Value);
        if (categoryId > 0)
            query = query.Where(a => a.CategoryId == categoryId);
        if (!string.IsNullOrWhiteSpace(text))
            query = query.Where(a => a.Title.Contains(text) || a.PrimaryKeyword.Contains(text));

        return await query.OrderByDescending(a => a.UpdatedOnUtc).ToPagedListAsync(pageIndex, pageSize);
    }

    public async Task<IList<AicsArticle>> GetInRangeAsync(DateTime fromUtc, DateTime toUtc) =>
        await _articleRepository.Table
            .Where(a => (a.ScheduledForUtc >= fromUtc && a.ScheduledForUtc < toUtc) || (a.PublishedOnUtc >= fromUtc && a.PublishedOnUtc < toUtc))
            .ToListAsync();

    public async Task<Dictionary<ArticleStatus, int>> CountByStatusAsync(bool? news = null)
    {
        var query = _articleRepository.Table;
        if (news == true)
            query = query.Where(a => a.ContentTypeId == (int)ContentType.News);
        else if (news == false)
            query = query.Where(a => a.ContentTypeId != (int)ContentType.News);

        var rows = await query.GroupBy(a => a.StatusId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        return rows.ToDictionary(r => (ArticleStatus)r.Key, r => r.Count);
    }

    public async Task InsertAsync(AicsArticle article)
    {
        article.CreatedOnUtc = article.UpdatedOnUtc = DateTime.UtcNow;
        await _articleRepository.InsertAsync(article, false);
    }

    /// <summary>Saves changes; when <paramref name="versionNote"/> is given, the previous text is kept as a version first</summary>
    public async Task UpdateAsync(AicsArticle article, string versionNote = null, int? customerId = null)
    {
        if (versionNote is not null && article.Id > 0)
        {
            var previous = await _articleRepository.LoadOriginalCopyAsync(article);
            if (previous is not null && !string.IsNullOrEmpty(previous.BodyHtml))
            {
                article.CurrentVersion = previous.CurrentVersion + 1;
                await _versionRepository.InsertAsync(new AicsArticleVersion
                {
                    ArticleId = article.Id,
                    VersionNumber = previous.CurrentVersion,
                    Title = previous.Title,
                    MetaTitle = previous.MetaTitle,
                    MetaDescription = previous.MetaDescription,
                    BodyHtml = previous.BodyHtml,
                    FaqJson = previous.FaqJson,
                    ChangeNote = AutomationLogService.Truncate(versionNote, 500),
                    CreatedByCustomerId = customerId,
                    CreatedOnUtc = DateTime.UtcNow
                }, false);
            }
        }

        article.UpdatedOnUtc = DateTime.UtcNow;
        await _articleRepository.UpdateAsync(article, false);
    }

    public async Task<IList<AicsArticleVersion>> GetVersionsAsync(int articleId) =>
        await _versionRepository.Table.Where(v => v.ArticleId == articleId).OrderByDescending(v => v.VersionNumber).ToListAsync();

    public Task<AicsArticleVersion> GetVersionByIdAsync(int id) => _versionRepository.GetByIdAsync(id);

    /// <summary>Sources in citation order ([1] first)</summary>
    public async Task<IList<AicsSource>> GetSourcesAsync(int articleId)
    {
        var links = await _articleSourceRepository.Table.Where(l => l.ArticleId == articleId).OrderBy(l => l.CitationNumber).ToListAsync();
        var sources = await _sourceRepository.GetByIdsAsync(links.Select(l => l.SourceId).ToList());
        return links.Select(l => sources.FirstOrDefault(s => s.Id == l.SourceId)).Where(s => s is not null).ToList();
    }

    public async Task SetSourcesAsync(int articleId, IList<AicsSource> sources)
    {
        await _articleSourceRepository.DeleteAsync(l => l.ArticleId == articleId);
        for (var i = 0; i < sources.Count; i++)
            await _articleSourceRepository.InsertAsync(new AicsArticleSource { ArticleId = articleId, SourceId = sources[i].Id, CitationNumber = i + 1 }, false);
    }

    public async Task ChangeStatusAsync(AicsArticle article, ArticleStatus status, ApprovalAction action, int customerId, string comment = null)
    {
        article.Status = status;
        await UpdateAsync(article);
        await _log.AuditAsync(nameof(AicsArticle), article.Id, action, customerId, comment);
    }

    /// <summary>Plain-text bodies of studio articles that are live or on their way, for duplicate checks</summary>
    public async Task<IList<(int Id, string Title, string Text)>> GetComparableArticlesAsync(int excludeId)
    {
        var rows = await _articleRepository.Table
            .Where(a => a.Id != excludeId && a.StatusId != (int)ArticleStatus.Failed && a.StatusId != (int)ArticleStatus.Archived && a.BodyHtml != null)
            .Select(a => new { a.Id, a.Title, a.BodyHtml })
            .ToListAsync();
        return rows.Select(r => (r.Id, r.Title, HtmlContentProcessor.ToPlainText(r.BodyHtml))).ToList();
    }
}
