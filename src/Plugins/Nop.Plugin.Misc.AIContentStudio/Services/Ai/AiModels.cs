using System.Net;
using Nop.Plugin.Misc.AIContentStudio.Domain;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Ai;

public class AiTextRequest
{
    public AiTask Task { get; set; }
    public string SystemPrompt { get; set; }
    public string UserPrompt { get; set; }
    /// <summary>Ask the model for a single JSON object</summary>
    public bool JsonOutput { get; set; }
    /// <summary>Let the provider search the web (OpenAI web_search tool / Gemini Google Search grounding)</summary>
    public bool UseWebSearch { get; set; }
    /// <summary>Use the cheaper "fast" model configured for the provider</summary>
    public bool UseFastModel { get; set; }
    public int? MaxOutputTokens { get; set; }
    public int ArticleId { get; set; }
    public int JobId { get; set; }
}

/// <summary>A web page a provider's search tool says it used</summary>
public record WebCitation(string Url, string Title);

public class AiTextResult
{
    public string Text { get; set; }
    public List<WebCitation> Citations { get; set; } = new();
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public string Model { get; set; }
    public AiProviderType Provider { get; set; }
}

public class AiImageRequest
{
    public string Prompt { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int ArticleId { get; set; }
    public int JobId { get; set; }
}

public class AiImageResult
{
    public byte[] Bytes { get; set; }
    public string MimeType { get; set; }
    public string Model { get; set; }
    public AiProviderType Provider { get; set; }
}

public class AiProviderException : Exception
{
    public AiProviderException(string message, HttpStatusCode? statusCode = null, bool retryable = false, Exception inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
        Retryable = retryable;
    }

    public HttpStatusCode? StatusCode { get; }
    public bool Retryable { get; }

    public static bool IsRetryableStatus(HttpStatusCode code) =>
        code == HttpStatusCode.TooManyRequests || code == HttpStatusCode.RequestTimeout || (int)code >= 500;
}

public class BudgetExceededException : Exception
{
    public BudgetExceededException(string message) : base(message) { }
}
