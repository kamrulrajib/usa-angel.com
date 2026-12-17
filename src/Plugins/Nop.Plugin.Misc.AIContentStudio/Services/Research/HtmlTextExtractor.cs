using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Research;

public class PageMetadata
{
    public string Title { get; set; }
    public string Publisher { get; set; }
    public DateTime? PublishedUtc { get; set; }
    public string CanonicalUrl { get; set; }
    public string Description { get; set; }
    /// <summary>Readable text, used only in memory as research context</summary>
    public string Text { get; set; }
}

/// <summary>Light-weight metadata and readable-text extraction from HTML pages, without third-party parsers</summary>
public static partial class HtmlTextExtractor
{
    public static PageMetadata Extract(string html, string url, int maxTextChars = 12000)
    {
        var meta = new PageMetadata();
        if (string.IsNullOrEmpty(html))
            return meta;

        meta.Title = Clean(Meta(html, "og:title") ?? TitleRegex().Match(html).Groups[1].Value);
        meta.Publisher = Clean(Meta(html, "og:site_name") ?? JsonLdString(html, "publisher") ?? HostOf(url));
        meta.Description = Clean(Meta(html, "og:description") ?? Meta(html, "description"));
        meta.CanonicalUrl = CanonicalRegex().Match(html) is { Success: true } c ? WebUtility.HtmlDecode(c.Groups[1].Value) : null;

        var dateText = Meta(html, "article:published_time") ?? Meta(html, "og:published_time") ?? Meta(html, "datePublished")
                       ?? Meta(html, "pubdate") ?? Meta(html, "date") ?? JsonLdString(html, "datePublished");
        if (dateText is null && TimeRegex().Match(html) is { Success: true } t)
            dateText = t.Groups[1].Value;
        meta.PublishedUtc = ParseDate(dateText);
        meta.Text = ReadableText(html, maxTextChars);

        return meta;
    }

    public static string ReadableText(string html, int maxChars)
    {
        var body = StripBlocksRegex().Replace(html, " ");
        var paragraphs = ParagraphRegex().Matches(body)
            .Select(m => Clean(TagRegex().Replace(m.Groups[1].Value, " ")))
            .Where(p => p.Length > 60)
            .ToList();

        var text = paragraphs.Count >= 3
            ? string.Join("\n", paragraphs)
            : Clean(TagRegex().Replace(body, " "));

        return text.Length > maxChars ? text[..maxChars] : text;
    }

    public static string StripTags(string html) => Clean(TagRegex().Replace(html ?? string.Empty, " "));

    public static DateTime? ParseDate(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (DateTimeOffset.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            return dto.UtcDateTime;

        //RFC 822 dates in RSS sometimes use named zones the parser does not know
        var trimmed = Regex.Replace(value.Trim(), @"\s+[A-Z]{2,4}$", " +0000");
        return DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dto) ? dto.UtcDateTime : null;
    }

    public static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.StartsWith("www.") ? u.Host[4..] : u.Host : null;

    private static string Meta(string html, string name)
    {
        foreach (Match m in MetaRegex().Matches(html))
        {
            var tag = m.Value;
            var key = AttrRegex("property").Match(tag) is { Success: true } p ? p.Groups[1].Value
                : AttrRegex("name").Match(tag) is { Success: true } n ? n.Groups[1].Value
                : AttrRegex("itemprop").Match(tag) is { Success: true } i ? i.Groups[1].Value : null;
            if (key is not null && key.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                var content = AttrRegex("content").Match(tag);
                if (content.Success && !string.IsNullOrWhiteSpace(content.Groups[1].Value))
                    return WebUtility.HtmlDecode(content.Groups[1].Value);
            }
        }

        return null;
    }

    private static string JsonLdString(string html, string property)
    {
        foreach (Match m in JsonLdRegex().Matches(html))
        {
            try
            {
                using var doc = JsonDocument.Parse(m.Groups[1].Value);
                var found = FindProperty(doc.RootElement, property);
                if (found is not null)
                    return found;
            }
            catch (JsonException)
            {
            }
        }

        return null;
    }

    private static string FindProperty(JsonElement element, string property)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in element.EnumerateObject())
                {
                    if (p.NameEquals(property))
                    {
                        if (p.Value.ValueKind == JsonValueKind.String)
                            return p.Value.GetString();
                        if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                            return name.GetString();
                    }

                    var nested = FindProperty(p.Value, property);
                    if (nested is not null)
                        return nested;
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    var nested = FindProperty(item, property);
                    if (nested is not null)
                        return nested;
                }
                break;
        }

        return null;
    }

    private static string Clean(string value)
    {
        if (string.IsNullOrEmpty(value))
            return value ?? string.Empty;

        var decoded = WebUtility.HtmlDecode(value);
        var sb = new StringBuilder(decoded.Length);
        var lastSpace = false;
        foreach (var ch in decoded)
        {
            var space = char.IsWhiteSpace(ch);
            if (space && lastSpace)
                continue;
            sb.Append(space ? ' ' : ch);
            lastSpace = space;
        }

        return sb.ToString().Trim();
    }

    private static Regex AttrRegex(string attr) =>
        new($@"\b{attr}\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex MetaRegex();

    [GeneratedRegex(@"<link[^>]+rel\s*=\s*[""']canonical[""'][^>]*href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex CanonicalRegex();

    [GeneratedRegex(@"<time[^>]+datetime\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex TimeRegex();

    [GeneratedRegex(@"<script[^>]+application/ld\+json[^>]*>(.*?)</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex JsonLdRegex();

    [GeneratedRegex(@"<(script|style|noscript|nav|header|footer|aside|form|svg|iframe)\b.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex StripBlocksRegex();

    [GeneratedRegex(@"<(?:p|li|h2|h3)\b[^>]*>(.*?)</(?:p|li|h2|h3)>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ParagraphRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();
}
