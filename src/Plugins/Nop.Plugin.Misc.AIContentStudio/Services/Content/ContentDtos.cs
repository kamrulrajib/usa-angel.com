using System.Text.Json.Serialization;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Content;

// Shapes the AI is asked to return. Property names match the JSON in the prompts.

public class TopicProposalList
{
    public List<TopicProposal> Topics { get; set; } = new();
}

public class TopicProposal
{
    public string Title { get; set; }
    public string Angle { get; set; }
    /// <summary>blog | buying_guide | comparison | news</summary>
    public string ContentType { get; set; }
    public string PrimaryKeyword { get; set; }
    public List<string> SecondaryKeywords { get; set; } = new();
    public string SearchIntent { get; set; }
    public int CategoryId { get; set; }
    public int Relevance { get; set; }
    public int Interest { get; set; }
    public string Rationale { get; set; }
    /// <summary>For news: numbers of the supplied headlines the topic is based on</summary>
    public List<int> HeadlineNumbers { get; set; } = new();
}

public class GeneratedArticle
{
    public string Title { get; set; }
    public string MetaTitle { get; set; }
    public string MetaDescription { get; set; }
    public string Slug { get; set; }
    public string PrimaryKeyword { get; set; }
    public List<string> SecondaryKeywords { get; set; } = new();
    public string SearchIntent { get; set; }
    public string Summary { get; set; }
    public string BodyHtml { get; set; }
    public List<FaqItem> Faq { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public string CallToAction { get; set; }
    /// <summary>informational | factual_summary | analysis | commentary</summary>
    public string ArticleKind { get; set; }
    public string ImagePrompt { get; set; }
    public string ImageAlt { get; set; }
    public List<int> ProductIdsUsed { get; set; } = new();
    public List<int> CitationsUsed { get; set; } = new();
    public List<FactualClaim> Claims { get; set; } = new();
}

public class FaqItem
{
    [JsonPropertyName("q")]
    public string Question { get; set; }

    [JsonPropertyName("a")]
    public string Answer { get; set; }
}

public class FactualClaim
{
    public string Text { get; set; }
    public List<int> SourceNumbers { get; set; } = new();
}

public class AiEvaluation
{
    public int QualityScore { get; set; }
    public int FactCheckScore { get; set; }
    public int SeoScore { get; set; }
    public bool IsGenericFiller { get; set; }
    public bool MisleadingTitle { get; set; }
    public bool KeywordStuffing { get; set; }
    public List<UnsupportedClaim> UnsupportedClaims { get; set; } = new();
    public List<string> Issues { get; set; } = new();
    public string Summary { get; set; }
}

public class UnsupportedClaim
{
    public string Claim { get; set; }
    public string Reason { get; set; }
}

/// <summary>Stored as JSON on the article and shown to editors</summary>
public class ValidationReport
{
    public DateTime CheckedOnUtc { get; set; }
    public bool Passed { get; set; }
    public int WordCount { get; set; }
    public int QualityScore { get; set; }
    public int FactCheckScore { get; set; }
    public int OriginalityScore { get; set; }
    public int SeoScore { get; set; }
    public double MaxSimilarityToExisting { get; set; }
    public string MostSimilarTitle { get; set; }
    public double MaxSimilarityToSources { get; set; }
    public int VerifiedSources { get; set; }
    public List<string> Failures { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<UnsupportedClaim> UnsupportedClaims { get; set; } = new();
    public string EvaluatorSummary { get; set; }
}
