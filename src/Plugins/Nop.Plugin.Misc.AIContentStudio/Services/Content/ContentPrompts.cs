using System.Text;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;
using Nop.Plugin.Misc.AIContentStudio.Services.Research;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Content;

/// <summary>All prompts in one place so the editorial rules can be reviewed and tuned together</summary>
public static class ContentPrompts
{
    public const string EditorialRules = """
        Editorial rules (mandatory):
        - Accuracy over volume. Never invent facts, statistics, quotations, product specifications, prices, discounts, stock levels, dates, people or sources.
        - Every factual claim that is not common knowledge must be supported by one of the numbered sources supplied, cited inline as [n]. If the sources do not support something, leave it out or present it clearly as general guidance, not fact.
        - Use only the sources and products supplied in this prompt. Do not add external links. Do not cite anything that is not in the numbered list.
        - Write original text in your own words. Do not copy sentences from sources; summarize and attribute instead. Quote at most one short phrase (under 15 words) per source, in quotation marks, with its citation.
        - Never state or imply a price, discount, sale, shipping promise or stock availability. Product pages show live prices.
        - No keyword stuffing, no clickbait or misleading titles, no fake urgency, no filler paragraphs. Each section must give the reader something useful.
        - Do not use brand trademarks in a way that suggests endorsement or partnership with USA Angel.
        - Write for people first. Follow Google Search's guidance on helpful, reliable, people-first content.
        """;

    public static string SystemPrompt(AiContentStudioSettings settings) =>
        $"You are the senior editor of the USA Angel blog and newsroom (usa-angel.com, an online store for US shoppers). " +
        $"Voice: {settings.BrandVoice}\n\n{EditorialRules}";

    public static string ContentTypeCode(ContentType type) => type switch
    {
        ContentType.BuyingGuide => "buying_guide",
        ContentType.Comparison => "comparison",
        ContentType.News => "news",
        _ => "blog"
    };

    public static ContentType ParseContentType(string code, ContentType fallback) => code?.Trim().ToLowerInvariant() switch
    {
        "buying_guide" => ContentType.BuyingGuide,
        "comparison" => ContentType.Comparison,
        "news" => ContentType.News,
        "blog" => ContentType.BlogPost,
        _ => fallback
    };

    public static string DiscoverTopics(ContentType type, int count, IList<CategoryInfo> categories, IList<string> existingTitles,
        IList<AicsSource> headlines, IList<string> topQueries, IList<string> topPerformingTitles)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Propose {count} article topics of type '{ContentTypeCode(type)}' for the USA Angel website.");
        sb.AppendLine();
        sb.AppendLine("USA Angel product categories (id | path | number of products). Only use these ids:");
        foreach (var c in categories)
            sb.AppendLine($"{c.Id} | {c.Path} | {c.ProductCount}");

        if (headlines.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Recent headlines from approved sources (number | date | publisher | title):");
            for (var i = 0; i < headlines.Count; i++)
                sb.AppendLine($"{i + 1} | {headlines[i].PublishedOnUtc:yyyy-MM-dd} | {headlines[i].Publisher} | {headlines[i].Title}");
        }

        if (topQueries.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Search queries that already bring visitors to the site (from Google Search Console):");
            sb.AppendLine(string.Join("; ", topQueries));
        }

        if (topPerformingTitles.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Our best performing articles so far (write more of what readers value, without repeating them):");
            sb.AppendLine(string.Join("; ", topPerformingTitles));
        }

        sb.AppendLine();
        sb.AppendLine("Already published or planned (do NOT propose these or close variants):");
        sb.AppendLine(string.Join("; ", existingTitles.Take(300)));

        sb.AppendLine();
        sb.AppendLine(type == ContentType.News
            ? "News topics must each be based on one or more of the numbered headlines above (list them in headlineNumbers). Prefer official announcements, manufacturers, recognized industry publications and credible news organizations. Only choose developments that genuinely matter to shoppers in one of the categories."
            : "Topics must help a real shopper: how to choose, use, care for, compare or get more out of products in these categories, or understand a relevant trend. Prefer specific, answerable questions over broad generic subjects. Spread topics across different categories.");
        sb.AppendLine("""
            Score each topic honestly: relevance (0-100) = fit with USA Angel's categories and customers; interest (0-100) = your estimate of search demand and timeliness.
            Return JSON only:
            {"topics":[{"title":"","angle":"what makes this piece useful and different","contentType":"blog|buying_guide|comparison|news","primaryKeyword":"","secondaryKeywords":[""],"searchIntent":"informational|commercial|transactional","categoryId":0,"relevance":0,"interest":0,"rationale":"","headlineNumbers":[]}]}
            """);
        return sb.ToString();
    }

    public static string FindSources(AicsTopic topic, CategoryInfo category, bool isNews, int maxAgeDays) =>
        $"""
        Find authoritative, verifiable web pages for an article titled "{topic.Title}" ({topic.Angle}).
        Category: {category?.Path ?? "general"}. Primary keyword: {topic.PrimaryKeyword}.
        {(isNews ? $"This is a news article: only use pages published in the last {maxAgeDays} days. Prefer the original announcement (manufacturer or official newsroom) and recognized news organizations or industry publications." : "Prefer manufacturers' documentation, standards bodies, government and university sources, and recognized publications. Avoid forums, content farms and affiliate review sites.")}
        Briefly list what each page says that is relevant, with its URL. Do not write the article.
        """;

    public static string WriteArticle(AicsTopic topic, ContentType type, CategoryInfo category, IList<ResearchedSource> sources,
        IList<ProductInfo> products, IList<ExistingPostInfo> relatedPosts, AiContentStudioSettings settings, int minWords)
    {
        var sb = new StringBuilder();
        var kindLine = type switch
        {
            ContentType.News => "a news article: report what happened (who, what, when, where), based strictly on the sources, then a clearly labelled section of analysis explaining what it means for shoppers. Keep reporting and analysis separate. Do not recommend products unless directly relevant to the news.",
            ContentType.BuyingGuide => "a buying guide: explain what matters when choosing, the trade-offs, who each option suits, and how to avoid common mistakes. Recommend specific USA Angel products only where they genuinely fit a reader need.",
            ContentType.Comparison => "a product comparison: compare options on the criteria that matter, fairly, including when each is the better choice. Use a simple HTML table where it helps. Only compare features stated in the product descriptions or sources.",
            _ => "an informative blog post: practical, specific and useful, with examples and recommendations."
        };

        sb.AppendLine($"Write {kindLine}");
        sb.AppendLine();
        sb.AppendLine($"Working title: {topic.Title}");
        sb.AppendLine($"Angle: {topic.Angle}");
        sb.AppendLine($"Primary keyword: {topic.PrimaryKeyword}");
        sb.AppendLine($"Secondary keywords: {topic.SecondaryKeywords}");
        sb.AppendLine($"Search intent: {topic.SearchIntent}");
        sb.AppendLine($"Category: {category?.Path ?? "general"}");
        sb.AppendLine($"Today's date: {DateTime.UtcNow:yyyy-MM-dd}");
        sb.AppendLine($"Length: at least {minWords} words of genuinely useful content; longer only if the topic needs it.");
        sb.AppendLine();

        sb.AppendLine("Numbered sources (cite as [n]). The text after each is an extract for your research only; do not copy it:");
        if (sources.Count == 0)
            sb.AppendLine("(none: write only well-established general guidance and do not present anything as a specific fact, statistic or news)");
        for (var i = 0; i < sources.Count; i++)
        {
            var s = sources[i].Source;
            var text = sources[i].Text ?? string.Empty;
            sb.AppendLine($"[{i + 1}] {s.Title} | {s.Publisher} | published {(s.PublishedOnUtc.HasValue ? s.PublishedOnUtc.Value.ToString("yyyy-MM-dd") : "date unknown")}");
            sb.AppendLine(text.Length > 3500 ? text[..3500] : text);
            sb.AppendLine();
        }

        sb.AppendLine("USA Angel products you may link to (id | name | brand | description). Mention a product only if it truly helps the reader:");
        if (products.Count == 0)
            sb.AppendLine("(none)");
        foreach (var p in products)
            sb.AppendLine($"{p.Id} | {p.Name} | {p.Brand} | {p.ShortDescription}");

        if (category is not null)
            sb.AppendLine($"Category page you may link to: id {category.Id} ({category.Name})");

        if (relatedPosts.Count > 0)
        {
            sb.AppendLine("Related USA Angel articles you may link to (id | title):");
            foreach (var p in relatedPosts)
                sb.AppendLine($"{p.Id} | {p.Title}");
        }

        sb.AppendLine($"""

            Formatting of bodyHtml:
            - HTML using only <h2>, <h3>, <p>, <ul>, <ol>, <li>, <strong>, <em>, <blockquote>, <table>, <thead>, <tbody>, <tr>, <th>, <td>. No <h1> (the title is the H1), no <img>, no <a>, no inline styles, no scripts.
            - Internal links use tokens only: [[product:ID|anchor text]], [[category:ID|anchor text]], [[post:ID|anchor text]]. Use descriptive anchor text, at most {settings.MaxProductLinksPerArticle} product links, each product once.
            - Cite sources inline as [n] right after the claim they support.
            - Start with an engaging introduction that gets to the point; end with a short, natural conclusion. Do not include an FAQ, sources list or call-to-action inside bodyHtml; they have their own fields.
            {(type == ContentType.News ? "- Begin the analysis section with <h2>What this means for shoppers</h2>." : string.Empty)}

            Return JSON only:
            {"{"}"title":"(max 70 chars, accurate, no clickbait)","metaTitle":"(max 60 chars)","metaDescription":"(140-155 chars)","slug":"lowercase-words-with-hyphens","primaryKeyword":"","secondaryKeywords":[""],"searchIntent":"","summary":"2-3 sentence plain-text overview","bodyHtml":"","faq":[{"{"}"q":"","a":""{"}"}],"tags":[""],"callToAction":"one helpful sentence, no prices or urgency","articleKind":"informational|factual_summary|analysis|commentary","imagePrompt":"description of a realistic, relevant featured photo without text, logos or brands","imageAlt":"descriptive alt text","productIdsUsed":[0],"citationsUsed":[0],"claims":[{"{"}"text":"each specific factual claim you made","sourceNumbers":[0]{"}"}]{"}"}
            FAQ: 3-5 genuinely common questions when the topic suits it, otherwise an empty list. Tags: 3-6 short tags.
            """);

        return sb.ToString();
    }

    public static string EditForSeo(GeneratedArticle article, string primaryKeyword) =>
        $"""
        Improve this article's on-page SEO without changing its facts, citations [n], link tokens [[...]] or meaning.
        - Make sure the primary keyword "{primaryKeyword}" appears naturally in the title, the first paragraph, one <h2> and the meta description. Never repeat it unnaturally.
        - Headings should describe their section clearly. Keep paragraphs short and scannable.
        - metaTitle max 60 characters, metaDescription 140-155 characters, slug short and lowercase with hyphens.
        - Do not add claims, numbers, prices, links or sources.
        Return the full article as JSON in exactly the same shape you received.

        {System.Text.Json.JsonSerializer.Serialize(article)}
        """;

    public static string Evaluate(GeneratedArticle article, string plainBody, IList<ResearchedSource> sources, ContentType type)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"You are an independent fact-checker and editor. Evaluate this {ContentTypeCode(type)} article strictly.");
        sb.AppendLine();
        sb.AppendLine($"TITLE: {article.Title}");
        sb.AppendLine($"META DESCRIPTION: {article.MetaDescription}");
        sb.AppendLine("BODY (citations shown as [n]):");
        sb.AppendLine(plainBody);
        if (article.Faq?.Count > 0)
        {
            sb.AppendLine("FAQ:");
            foreach (var f in article.Faq)
                sb.AppendLine($"Q: {f.Question} A: {f.Answer}");
        }

        sb.AppendLine();
        sb.AppendLine("SOURCES:");
        if (sources.Count == 0)
            sb.AppendLine("(none)");
        for (var i = 0; i < sources.Count; i++)
        {
            var text = sources[i].Text ?? string.Empty;
            sb.AppendLine($"[{i + 1}] {sources[i].Source.Title} ({sources[i].Source.Publisher}, {sources[i].Source.PublishedOnUtc:yyyy-MM-dd})");
            sb.AppendLine(text.Length > 3000 ? text[..3000] : text);
        }

        sb.AppendLine("""

            Check:
            1. Every specific factual claim (numbers, dates, names, specifications, events, quotations) is supported by the cited source. List every claim that is unsupported, wrongly cited or contradicted.
            2. Nothing states prices, discounts, sales, stock or shipping promises.
            3. The title accurately reflects the content (no clickbait).
            4. The article is genuinely useful and specific, not generic filler written to fill a schedule.
            5. No keyword stuffing; headings and structure help the reader.
            Scores 0-100: qualityScore (usefulness, clarity, depth), factCheckScore (100 = every claim supported), seoScore (search-friendliness without manipulation).
            Return JSON only:
            {"qualityScore":0,"factCheckScore":0,"seoScore":0,"isGenericFiller":false,"misleadingTitle":false,"keywordStuffing":false,"unsupportedClaims":[{"claim":"","reason":""}],"issues":[""],"summary":"one paragraph for the human editor"}
            """);
        return sb.ToString();
    }

    public static string Rewrite(GeneratedArticle article, string instructions) =>
        $"""
        Revise this article following the editor's instructions below. Keep all editorial rules. Keep valid citations [n] and link tokens [[...]] unless the instructions say otherwise; do not invent new sources.
        Editor's instructions: {instructions}
        Return the full article as JSON in exactly the same shape you received.

        {System.Text.Json.JsonSerializer.Serialize(article)}
        """;

    public static string ImagePrompt(string articlePrompt, string title, AiContentStudioSettings settings) =>
        $"{articlePrompt?.Trim() ?? title}. {settings.ImageStyle} Wide landscape composition suitable as a blog header.";
}
