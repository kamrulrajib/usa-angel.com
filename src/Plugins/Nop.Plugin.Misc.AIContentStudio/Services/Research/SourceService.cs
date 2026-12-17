using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Nop.Data;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Research;

/// <summary>A verified source together with the text that was read from it (kept in memory only)</summary>
public class ResearchedSource
{
    public AicsSource Source { get; set; }
    public string Text { get; set; }
}

/// <summary>Feeds, trusted/blocked domains, and verification of individual source URLs</summary>
public class SourceService
{
    private readonly AutomationLogService _log;
    private readonly IRepository<AicsSource> _sourceRepository;
    private readonly IRepository<AicsSourceFeed> _feedRepository;
    private readonly SafeWebFetcher _fetcher;

    public SourceService(AutomationLogService log,
        IRepository<AicsSource> sourceRepository,
        IRepository<AicsSourceFeed> feedRepository,
        SafeWebFetcher fetcher)
    {
        _log = log;
        _sourceRepository = sourceRepository;
        _feedRepository = feedRepository;
        _fetcher = fetcher;
    }

    public static string NormalizeUrl(string url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri))
            return url?.Trim();

        //drop fragments and tracking parameters so the same story is stored once
        var query = string.Join("&", (uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            .Where(p => !p.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("fbclid", StringComparison.OrdinalIgnoreCase)
                        && !p.StartsWith("gclid", StringComparison.OrdinalIgnoreCase)));
        var builder = new UriBuilder(uri) { Fragment = string.Empty, Query = query, Host = uri.Host.ToLowerInvariant() };
        if (builder.Uri.IsDefaultPort)
            builder.Port = -1;
        return builder.Uri.ToString().TrimEnd('/');
    }

    public static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value ?? string.Empty))).ToLowerInvariant();

    public async Task<IList<AicsSourceFeed>> GetFeedsAsync(bool enabledOnly = false) =>
        await (enabledOnly ? _feedRepository.Table.Where(f => f.Enabled) : _feedRepository.Table).OrderBy(f => f.Name).ToListAsync();

    /// <summary>Trust for a URL from the configured domain list; null when the domain is unknown</summary>
    public static AicsSourceFeed MatchDomain(string url, IList<AicsSourceFeed> feeds)
    {
        var host = HtmlTextExtractor.HostOf(url);
        if (host is null)
            return null;

        return feeds
            .Select(f => (Feed: f, Host: HtmlTextExtractor.HostOf(f.Url)))
            .Where(x => x.Host is not null && (host.Equals(x.Host, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + x.Host, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.Host.Length)
            .Select(x => x.Feed)
            .FirstOrDefault();
    }

    public static int CredibilityFor(FeedTrustLevel? trust) => trust switch
    {
        FeedTrustLevel.Official => 95,
        FeedTrustLevel.Trusted => 85,
        FeedTrustLevel.Standard => 70,
        FeedTrustLevel.Blocked => 0,
        _ => 50
    };

    /// <summary>
    /// Fetches the page behind a URL, confirms it exists, reads its title, publisher and publication date,
    /// and stores it. Returns null when the page cannot be verified or its domain is blocked.
    /// </summary>
    public async Task<ResearchedSource> VerifyAsync(string url, SourceType type, IList<AicsSourceFeed> feeds, CancellationToken ct, int feedId = 0)
    {
        if (MatchDomain(url, feeds)?.TrustLevel == FeedTrustLevel.Blocked)
            return null;

        var fetch = await _fetcher.FetchAsync(url, ct);
        if (!fetch.Success || fetch.ContentType is not ("text/html" or "application/xhtml+xml"))
            return null;

        var finalUrl = NormalizeUrl(fetch.FinalUrl);
        var domain = MatchDomain(finalUrl, feeds);
        if (domain?.TrustLevel == FeedTrustLevel.Blocked)
            return null;

        var meta = HtmlTextExtractor.Extract(fetch.Body, finalUrl);
        if (string.IsNullOrWhiteSpace(meta.Text) || meta.Text.Length < 300)
            return null;

        var hash = Hash(finalUrl);
        var source = await _sourceRepository.Table.FirstOrDefaultAsync(s => s.UrlHash == hash);
        var isNew = source is null;
        source ??= new AicsSource { Url = finalUrl, UrlHash = hash, SourceType = type, SourceFeedId = feedId };

        source.Title = AutomationLogService.Truncate(string.IsNullOrWhiteSpace(meta.Title) ? source.Title : meta.Title, 500);
        source.Publisher = AutomationLogService.Truncate(string.IsNullOrWhiteSpace(meta.Publisher) ? HtmlTextExtractor.HostOf(finalUrl) : meta.Publisher, 200);
        source.PublishedOnUtc = meta.PublishedUtc ?? source.PublishedOnUtc;
        source.Excerpt = AutomationLogService.Truncate(string.IsNullOrWhiteSpace(meta.Description) ? meta.Text : meta.Description, 300);
        source.RetrievedOnUtc = DateTime.UtcNow;
        source.IsVerified = true;
        source.CredibilityScore = CredibilityFor(domain?.TrustLevel);
        if (domain?.TrustLevel == FeedTrustLevel.Official && type != SourceType.RssFeed)
            source.SourceType = SourceType.OfficialAnnouncement;
        source.VerificationNote = meta.PublishedUtc is null ? "Page verified; no publication date found on the page" : "Page verified";

        if (isNew)
            await _sourceRepository.InsertAsync(source, false);
        else
            await _sourceRepository.UpdateAsync(source, false);

        return new ResearchedSource { Source = source, Text = meta.Text };
    }

    /// <summary>Reads every enabled RSS/Atom feed and stores new items as (not yet verified) sources</summary>
    public async Task<int> FetchFeedsAsync(CancellationToken ct)
    {
        var added = 0;
        foreach (var feed in (await GetFeedsAsync(true)).Where(f => f.IsFeed && f.TrustLevel != FeedTrustLevel.Blocked))
        {
            try
            {
                var fetch = await _fetcher.FetchAsync(feed.Url, ct);
                if (!fetch.Success)
                    throw new InvalidOperationException(fetch.Error ?? "Feed could not be fetched");

                foreach (var item in ParseFeed(fetch.Body).Take(50))
                {
                    var url = NormalizeUrl(item.Link);
                    var hash = Hash(url);
                    if (await _sourceRepository.Table.AnyAsync(s => s.UrlHash == hash))
                        continue;

                    await _sourceRepository.InsertAsync(new AicsSource
                    {
                        Url = url,
                        UrlHash = hash,
                        Title = AutomationLogService.Truncate(item.Title, 500),
                        Publisher = AutomationLogService.Truncate(feed.Name, 200),
                        PublishedOnUtc = item.PublishedUtc,
                        Excerpt = AutomationLogService.Truncate(HtmlTextExtractor.StripTags(item.Summary), 300),
                        RetrievedOnUtc = DateTime.UtcNow,
                        SourceType = SourceType.RssFeed,
                        SourceFeedId = feed.Id,
                        CredibilityScore = CredibilityFor(feed.TrustLevel),
                        IsVerified = false
                    }, false);
                    added++;
                }

                feed.LastError = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                feed.LastError = AutomationLogService.Truncate(ex.Message, 1000);
                await _log.WarningAsync("Feeds", $"Feed '{feed.Name}' failed: {ex.Message}");
            }

            feed.LastFetchedUtc = DateTime.UtcNow;
            await _feedRepository.UpdateAsync(feed, false);
        }

        return added;
    }

    public async Task<IList<AicsSource>> GetRecentFeedItemsAsync(int days, bool forNews, int max = 60)
    {
        var since = DateTime.UtcNow.AddDays(-Math.Max(1, days));
        var feedIds = (await GetFeedsAsync(true)).Where(f => forNews ? f.UseForNews : f.UseForBlog).Select(f => f.Id).ToList();
        if (feedIds.Count == 0)
            return new List<AicsSource>();

        return await _sourceRepository.Table
            .Where(s => feedIds.Contains(s.SourceFeedId) && (s.PublishedOnUtc ?? s.RetrievedOnUtc) >= since)
            .OrderByDescending(s => s.PublishedOnUtc ?? s.RetrievedOnUtc)
            .Take(max)
            .ToListAsync();
    }

    public record FeedItem(string Title, string Link, DateTime? PublishedUtc, string Summary);

    public static IEnumerable<FeedItem> ParseFeed(string xml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        XDocument doc;
        using (var reader = XmlReader.Create(new StringReader(xml), settings))
            doc = XDocument.Load(reader);

        XNamespace atom = "http://www.w3.org/2005/Atom";
        var items = new List<FeedItem>();

        foreach (var item in doc.Descendants("item"))
        {
            var link = item.Element("link")?.Value?.Trim();
            if (!string.IsNullOrEmpty(link))
                items.Add(new FeedItem(item.Element("title")?.Value?.Trim(), link,
                    HtmlTextExtractor.ParseDate(item.Element("pubDate")?.Value), item.Element("description")?.Value));
        }

        foreach (var entry in doc.Descendants(atom + "entry"))
        {
            var link = entry.Elements(atom + "link").FirstOrDefault(l => (string)l.Attribute("rel") is null or "alternate")?.Attribute("href")?.Value;
            if (!string.IsNullOrEmpty(link))
                items.Add(new FeedItem(entry.Element(atom + "title")?.Value?.Trim(), link,
                    HtmlTextExtractor.ParseDate(entry.Element(atom + "published")?.Value ?? entry.Element(atom + "updated")?.Value),
                    entry.Element(atom + "summary")?.Value ?? entry.Element(atom + "content")?.Value));
        }

        return items;
    }
}
