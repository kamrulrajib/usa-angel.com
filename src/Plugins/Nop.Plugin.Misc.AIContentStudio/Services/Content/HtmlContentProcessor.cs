using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ganss.Xss;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Content;

/// <summary>
/// Cleans AI-written HTML and turns the stored article (with [[product:ID|text]] tokens and [n] citations)
/// into the final HTML that is saved to the nopCommerce blog post or news item.
/// </summary>
public static partial class HtmlContentProcessor
{
    private static readonly string[] AllowedTags =
        { "h2", "h3", "h4", "p", "ul", "ol", "li", "strong", "em", "b", "i", "blockquote", "table", "thead", "tbody", "tr", "th", "td", "br", "a", "figure", "figcaption", "img", "section", "aside", "small", "sup" };

    /// <summary>Allow-list sanitizer: removes scripts, styles, event handlers, iframes and anything not in the list</summary>
    public static string Sanitize(string html, bool allowLinksAndImages = false)
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        foreach (var tag in AllowedTags.Where(t => allowLinksAndImages || (t != "a" && t != "img")))
            sanitizer.AllowedTags.Add(tag);

        sanitizer.AllowedAttributes.Clear();
        foreach (var attr in new[] { "href", "rel", "target", "src", "alt", "title", "width", "height", "loading", "class", "id", "scope", "colspan", "rowspan", "data-aics-product" })
            sanitizer.AllowedAttributes.Add(attr);

        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.Add("https");
        sanitizer.AllowedSchemes.Add("http");
        sanitizer.AllowedCssProperties.Clear();
        sanitizer.KeepChildNodes = true;

        //elements whose content is never article text are dropped whole (the sanitizer alone would keep their inner text)
        var cleaned = NonContentElementRegex().Replace(html ?? string.Empty, string.Empty);
        //an H1 from the model becomes an H2: the post title is the page's only H1
        cleaned = H1Regex().Replace(cleaned, m => m.Value.Replace("h1", "h2", StringComparison.OrdinalIgnoreCase));
        return sanitizer.Sanitize(cleaned).Trim();
    }

    public static string ToPlainText(string html) =>
        WebUtility.HtmlDecode(TagRegex().Replace(BlockEndRegex().Replace(html ?? string.Empty, "$0\n"), " "))
            .Replace("\u00a0", " ").Trim();

    /// <summary>Product / category / post ids referenced through link tokens</summary>
    public static IEnumerable<(string Kind, int Id)> FindTokens(string html) =>
        LinkTokenRegex().Matches(html ?? string.Empty).Select(m => (m.Groups[1].Value.ToLowerInvariant(), int.Parse(m.Groups[2].Value)));

    public static IEnumerable<int> FindCitations(string html) =>
        CitationRegex().Matches(html ?? string.Empty).Select(m => int.Parse(m.Groups[1].Value));

    /// <summary>Drops tokens that point to unknown products/categories/posts, keeping the anchor text</summary>
    public static string RemoveInvalidTokens(string html, ISet<int> productIds, ISet<int> categoryIds, ISet<int> postIds, int maxProductLinks)
    {
        var usedProducts = new HashSet<int>();
        return LinkTokenRegex().Replace(html ?? string.Empty, m =>
        {
            var kind = m.Groups[1].Value.ToLowerInvariant();
            var id = int.Parse(m.Groups[2].Value);
            var text = m.Groups[3].Value;
            var valid = kind switch
            {
                "product" => productIds.Contains(id) && usedProducts.Count < maxProductLinks && usedProducts.Add(id),
                "category" => categoryIds.Contains(id),
                "post" => postIds.Contains(id),
                _ => false
            };
            return valid ? m.Value : text;
        });
    }

    public static string RemoveInvalidCitations(string html, int sourceCount) =>
        CitationRegex().Replace(html ?? string.Empty, m => int.Parse(m.Groups[1].Value) is var n && n >= 1 && n <= sourceCount ? m.Value : string.Empty);

    public class RenderContext
    {
        public AicsArticle Article { get; set; }
        public IList<AicsSource> Sources { get; set; } = new List<AicsSource>();
        public IDictionary<int, string> ProductUrls { get; set; } = new Dictionary<int, string>();
        public IDictionary<int, string> CategoryUrls { get; set; } = new Dictionary<int, string>();
        public IDictionary<int, string> PostUrls { get; set; } = new Dictionary<int, string>();
        public string FeaturedImageUrl { get; set; }
        public string UtmCampaignPrefix { get; set; }
        public string DisclosureText { get; set; }
        public bool EmbedFeaturedImage { get; set; }
    }

    /// <summary>Builds the HTML that is published: links resolved from live URLs, citations linked, FAQ and sources appended</summary>
    public static string RenderForPublishing(RenderContext ctx)
    {
        var article = ctx.Article;
        var body = article.BodyHtml ?? string.Empty;

        body = LinkTokenRegex().Replace(body, m =>
        {
            var kind = m.Groups[1].Value.ToLowerInvariant();
            var id = int.Parse(m.Groups[2].Value);
            var text = WebUtility.HtmlEncode(WebUtility.HtmlDecode(m.Groups[3].Value));
            var map = kind switch { "product" => ctx.ProductUrls, "category" => ctx.CategoryUrls, "post" => ctx.PostUrls, _ => null };
            if (map is null || !map.TryGetValue(id, out var url) || string.IsNullOrEmpty(url))
                return text;

            //UTM tags let Google Analytics attribute product visits and sales to the article
            if (kind == "product" && !string.IsNullOrEmpty(ctx.UtmCampaignPrefix))
                url += (url.Contains('?') ? "&" : "?") + $"utm_source=blog&utm_medium=content&utm_campaign={ctx.UtmCampaignPrefix}-{article.Id}";

            var dataAttr = kind == "product" ? $" data-aics-product=\"{id}\"" : string.Empty;
            return $"<a href=\"{WebUtility.HtmlEncode(url)}\"{dataAttr}>{text}</a>";
        });

        body = CitationRegex().Replace(body, m =>
        {
            var n = int.Parse(m.Groups[1].Value);
            return n >= 1 && n <= ctx.Sources.Count
                ? $"<sup><a href=\"#aics-source-{n}\" title=\"{WebUtility.HtmlEncode(ctx.Sources[n - 1].Publisher)}\">[{n}]</a></sup>"
                : string.Empty;
        });

        var sb = new StringBuilder();
        sb.Append($"<div class=\"aics-article\" data-aics-article=\"{article.Id}\">");

        if (ctx.EmbedFeaturedImage && !string.IsNullOrEmpty(ctx.FeaturedImageUrl))
            sb.Append($"<figure class=\"aics-featured-image\"><img src=\"{WebUtility.HtmlEncode(ctx.FeaturedImageUrl)}\" alt=\"{WebUtility.HtmlEncode(article.FeaturedImageAlt ?? article.Title)}\" width=\"1200\" height=\"800\" loading=\"eager\" /></figure>");

        if (article.IsNews)
            sb.Append($"<p class=\"aics-article-kind\"><small>{KindLabel(article.ArticleKind)}</small></p>");

        sb.Append(body);

        var faq = ParseFaq(article.FaqJson);
        if (faq.Count > 0)
        {
            sb.Append("<section class=\"aics-faq\"><h2>Frequently asked questions</h2>");
            foreach (var item in faq)
                sb.Append($"<h3>{WebUtility.HtmlEncode(item.Question)}</h3><p>{WebUtility.HtmlEncode(item.Answer)}</p>");
            sb.Append("</section>");
        }

        if (!string.IsNullOrWhiteSpace(article.CallToAction))
            sb.Append($"<p class=\"aics-cta\"><strong>{WebUtility.HtmlEncode(article.CallToAction)}</strong></p>");

        if (ctx.Sources.Count > 0)
        {
            sb.Append("<section class=\"aics-sources\"><h2>Sources</h2><ol>");
            for (var i = 0; i < ctx.Sources.Count; i++)
            {
                var s = ctx.Sources[i];
                var date = s.PublishedOnUtc.HasValue ? $", published {s.PublishedOnUtc.Value:MMMM d, yyyy}" : string.Empty;
                sb.Append($"<li id=\"aics-source-{i + 1}\"><a href=\"{WebUtility.HtmlEncode(s.Url)}\" rel=\"noopener nofollow\" target=\"_blank\">{WebUtility.HtmlEncode(s.Title)}</a> &mdash; {WebUtility.HtmlEncode(s.Publisher)}{date} (accessed {s.RetrievedOnUtc:MMMM d, yyyy})</li>");
            }
            sb.Append("</ol></section>");
        }

        if (!string.IsNullOrWhiteSpace(ctx.DisclosureText))
            sb.Append($"<p class=\"aics-disclosure\"><small>{WebUtility.HtmlEncode(ctx.DisclosureText)}</small></p>");

        sb.Append("</div>");
        return Sanitize(sb.ToString(), allowLinksAndImages: true);
    }

    public static string KindLabel(ArticleKind kind) => kind switch
    {
        ArticleKind.FactualSummary => "News summary: a factual summary of the sources listed below.",
        ArticleKind.Analysis => "News analysis: reporting from the sources below, followed by our analysis.",
        ArticleKind.Commentary => "Commentary: this article contains the editors' opinion.",
        _ => "Informational article"
    };

    public static List<FaqItem> ParseFaq(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new List<FaqItem>();
        try
        {
            return JsonSerializer.Deserialize<List<FaqItem>>(json)?.Where(f => !string.IsNullOrWhiteSpace(f.Question) && !string.IsNullOrWhiteSpace(f.Answer)).ToList()
                   ?? new List<FaqItem>();
        }
        catch (JsonException)
        {
            return new List<FaqItem>();
        }
    }

    public static string Slugify(string value)
    {
        var lower = (value ?? string.Empty).ToLowerInvariant();
        var slug = NonSlugRegex().Replace(lower, "-").Trim('-');
        slug = DashesRegex().Replace(slug, "-");
        return slug.Length > 80 ? slug[..80].TrimEnd('-') : slug;
    }

    [GeneratedRegex(@"<(script|style|iframe|object|embed|noscript|template|svg|math|textarea|select|button|form)\b[\s\S]*?</\1\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex NonContentElementRegex();

    [GeneratedRegex(@"\[\[(product|category|post):(\d+)\|([^\]]{1,200})\]\]", RegexOptions.IgnoreCase)]
    private static partial Regex LinkTokenRegex();

    [GeneratedRegex(@"\[(\d{1,2})\]")]
    private static partial Regex CitationRegex();

    [GeneratedRegex(@"</?h1\b", RegexOptions.IgnoreCase)]
    private static partial Regex H1Regex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"</(p|h2|h3|h4|li|tr|blockquote)>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEndRegex();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonSlugRegex();

    [GeneratedRegex(@"-{2,}")]
    private static partial Regex DashesRegex();
}
