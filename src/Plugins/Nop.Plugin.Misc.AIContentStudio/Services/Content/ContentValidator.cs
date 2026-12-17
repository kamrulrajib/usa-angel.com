using System.Text.Json;
using System.Text.RegularExpressions;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Ai;
using Nop.Plugin.Misc.AIContentStudio.Services.Catalog;
using Nop.Plugin.Misc.AIContentStudio.Services.Research;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Content;

/// <summary>
/// Decides whether an article may be published without a person. Combines rule-based checks (sources,
/// dates, prices, length, duplicates, copying) with an independent AI fact-check. Any failure holds the article.
/// </summary>
public partial class ContentValidator
{
    private readonly AiService _aiService;
    private readonly ArticleService _articleService;
    private readonly CatalogContextService _catalog;

    public ContentValidator(AiService aiService, ArticleService articleService, CatalogContextService catalog)
    {
        _aiService = aiService;
        _articleService = articleService;
        _catalog = catalog;
    }

    public async Task<ValidationReport> ValidateAsync(AiContentStudioSettings settings, AicsArticle article, IList<ResearchedSource> sources,
        IList<FactualClaim> claims, int jobId, CancellationToken ct, bool runAiEvaluation = true)
    {
        var report = new ValidationReport { CheckedOnUtc = DateTime.UtcNow };
        var plain = HtmlContentProcessor.ToPlainText(article.BodyHtml);
        report.WordCount = TextSimilarity.WordCount(plain);
        report.VerifiedSources = sources.Count(s => s.Source.IsVerified);

        //structure and SEO basics
        var minWords = article.IsNews ? settings.MinWordCountNews : settings.MinWordCountBlog;
        if (report.WordCount < minWords)
            report.Failures.Add($"Too short: {report.WordCount} words (minimum {minWords})");
        if (string.IsNullOrWhiteSpace(article.Title))
            report.Failures.Add("Missing title");
        if (string.IsNullOrWhiteSpace(article.MetaDescription))
            report.Failures.Add("Missing meta description");
        else if (article.MetaDescription.Length > 170)
            report.Warnings.Add($"Meta description is long ({article.MetaDescription.Length} characters)");
        if ((article.MetaTitle ?? article.Title ?? string.Empty).Length > 65)
            report.Warnings.Add("Meta title is longer than 65 characters and may be cut off in search results");
        if (!article.IsNews && Regex.Matches(article.BodyHtml ?? string.Empty, "<h2", RegexOptions.IgnoreCase).Count < 2)
            report.Failures.Add("Needs at least two H2 sections");
        if (string.IsNullOrWhiteSpace(article.Slug))
            report.Failures.Add("Missing URL slug");

        var density = TextSimilarity.KeywordDensity(plain, article.PrimaryKeyword);
        if (density > 3.0)
            report.Failures.Add($"Keyword stuffing: \"{article.PrimaryKeyword}\" density {density:0.0}%");

        //prices, discounts and stock must come from the live product page, never from the article
        var commercial = PriceRegex().Matches(plain + " " + article.Title + " " + article.MetaDescription).Select(m => m.Value).Distinct().ToList();
        if (commercial.Count > 0)
            report.Failures.Add($"Mentions prices, discounts or availability, which must not appear in articles: {string.Join(", ", commercial.Take(5))}");

        //citations
        var citations = HtmlContentProcessor.FindCitations(article.BodyHtml).Distinct().ToList();
        if (citations.Any(n => n < 1 || n > sources.Count))
            report.Failures.Add("Cites a source number that does not exist");
        if (article.IsNews)
        {
            if (report.VerifiedSources < settings.MinVerifiedSourcesNews)
                report.Failures.Add($"News needs at least {settings.MinVerifiedSourcesNews} verified sources (has {report.VerifiedSources})");
            if (!sources.Any(s => s.Source.PublishedOnUtc.HasValue))
                report.Failures.Add("No source has a verifiable publication date");
            if (sources.Any(s => s.Source.PublishedOnUtc < DateTime.UtcNow.AddDays(-settings.MaxNewsAgeDays)))
                report.Warnings.Add($"A source is older than {settings.MaxNewsAgeDays} days");
            if (citations.Count == 0)
                report.Failures.Add("News article does not cite its sources inline");
        }
        else if (sources.Count > 0 && citations.Count == 0 && claims?.Count > 0)
            report.Warnings.Add("Makes factual claims but cites no sources");

        if (claims?.Any(c => c.SourceNumbers is null || c.SourceNumbers.Count == 0 || c.SourceNumbers.Any(n => n < 1 || n > sources.Count)) == true && sources.Count > 0)
            report.Warnings.Add("Some claims the writer listed are not tied to a source");

        //originality: against existing posts and other studio articles
        var shingles = TextSimilarity.Shingles(plain, 5);
        var existing = await _catalog.GetExistingPostsAsync(settings.StoreId, settings.LanguageId, true);
        var comparable = existing.Where(e => e.Id != article.BlogPostId).Select(e => (e.Title, e.Text))
            .Concat((await _articleService.GetComparableArticlesAsync(article.Id)).Select(a => (a.Title, a.Text)));

        foreach (var (title, text) in comparable)
        {
            var similarity = TextSimilarity.Containment(shingles, TextSimilarity.Shingles(text, 5));
            if (similarity > report.MaxSimilarityToExisting)
            {
                report.MaxSimilarityToExisting = similarity;
                report.MostSimilarTitle = title;
            }
            if (TextSimilarity.TitleSimilarity(title, article.Title) >= 0.75)
                report.Failures.Add($"Title is nearly the same as an existing article: \"{title}\"");
        }

        if (report.MaxSimilarityToExisting > settings.DuplicateSimilarityThreshold)
            report.Failures.Add($"Too similar to \"{report.MostSimilarTitle}\" ({report.MaxSimilarityToExisting:P0} overlap)");

        //copying: long runs of identical wording with any source
        var longShingles = TextSimilarity.Shingles(plain, 8);
        foreach (var source in sources.Where(s => !string.IsNullOrEmpty(s.Text)))
            report.MaxSimilarityToSources = Math.Max(report.MaxSimilarityToSources, TextSimilarity.Containment(longShingles, TextSimilarity.Shingles(source.Text, 8)));
        if (report.MaxSimilarityToSources > 0.08)
            report.Failures.Add($"Reuses source wording ({report.MaxSimilarityToSources:P0} of 8-word phrases match a source)");

        report.OriginalityScore = (int)Math.Round(100 * (1 - Math.Max(report.MaxSimilarityToExisting, report.MaxSimilarityToSources * 3)));
        report.OriginalityScore = Math.Clamp(report.OriginalityScore, 0, 100);

        //independent AI fact-check and quality review
        if (runAiEvaluation)
        {
            var article4Eval = new GeneratedArticle
            {
                Title = article.Title,
                MetaDescription = article.MetaDescription,
                Faq = HtmlContentProcessor.ParseFaq(article.FaqJson)
            };
            var (evaluation, _) = await _aiService.GenerateJsonAsync<AiEvaluation>(new AiTextRequest
            {
                Task = AiTask.Evaluation,
                SystemPrompt = "You are a strict, independent fact-checker and editor. You never give the benefit of the doubt.",
                UserPrompt = ContentPrompts.Evaluate(article4Eval, plain, sources, article.ContentType),
                ArticleId = article.Id,
                JobId = jobId
            }, settings, ct);

            report.QualityScore = Math.Clamp(evaluation.QualityScore, 0, 100);
            report.FactCheckScore = Math.Clamp(evaluation.FactCheckScore, 0, 100);
            report.SeoScore = Math.Clamp(evaluation.SeoScore, 0, 100);
            report.UnsupportedClaims = evaluation.UnsupportedClaims?.Where(c => !string.IsNullOrWhiteSpace(c.Claim)).ToList() ?? new();
            report.EvaluatorSummary = evaluation.Summary;
            report.Warnings.AddRange(evaluation.Issues?.Where(i => !string.IsNullOrWhiteSpace(i)) ?? Enumerable.Empty<string>());

            if (evaluation.IsGenericFiller)
                report.Failures.Add("Evaluator judged the article generic filler");
            if (evaluation.MisleadingTitle)
                report.Failures.Add("Evaluator judged the title misleading");
            if (evaluation.KeywordStuffing)
                report.Failures.Add("Evaluator found keyword stuffing");
            if (report.UnsupportedClaims.Count > 0)
                report.Failures.Add($"{report.UnsupportedClaims.Count} claim(s) not supported by the sources");
            if (report.QualityScore < settings.MinQualityScore)
                report.Failures.Add($"Quality score {report.QualityScore} is below {settings.MinQualityScore}");
            if (report.FactCheckScore < settings.MinFactCheckScore)
                report.Failures.Add($"Fact-check score {report.FactCheckScore} is below {settings.MinFactCheckScore}");
            if (report.SeoScore < settings.MinSeoScore)
                report.Failures.Add($"SEO score {report.SeoScore} is below {settings.MinSeoScore}");
        }
        else
            report.Failures.Add("AI evaluation was not run");

        if (report.OriginalityScore < settings.MinOriginalityScore)
            report.Failures.Add($"Originality score {report.OriginalityScore} is below {settings.MinOriginalityScore}");

        report.Failures = report.Failures.Distinct().ToList();
        report.Passed = report.Failures.Count == 0;
        return report;
    }

    public static void ApplyReport(AicsArticle article, ValidationReport report)
    {
        article.QualityScore = report.QualityScore;
        article.FactCheckScore = report.FactCheckScore;
        article.OriginalityScore = report.OriginalityScore;
        article.SeoScore = report.SeoScore;
        article.PassedValidation = report.Passed;
        article.ValidationReportJson = JsonSerializer.Serialize(report);
        article.HoldReason = report.Passed ? null : string.Join("; ", report.Failures.Take(5));
    }

    public static ValidationReport ReadReport(string json)
    {
        if (string.IsNullOrEmpty(json))
            return null;
        try { return JsonSerializer.Deserialize<ValidationReport>(json); }
        catch (JsonException) { return null; }
    }

    [GeneratedRegex(@"\$\s?\d[\d,]*(\.\d{2})?|\b\d{1,3}\s?% off\b|\b(on sale|in stock|out of stock|free shipping|discount code|coupon code|limited[- ]time (offer|deal))\b", RegexOptions.IgnoreCase)]
    private static partial Regex PriceRegex();
}
