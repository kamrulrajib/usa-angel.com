using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Ai;

/// <summary>
/// The single entry point for AI calls. Chooses the provider configured for the task, checks the budget,
/// retries transient failures with backoff, falls back to the other provider when allowed, and records usage.
/// </summary>
public partial class AiService
{
    private readonly AiUsageService _usageService;
    private readonly AutomationLogService _log;
    private readonly IEnumerable<IAiProvider> _providers;

    public AiService(AiUsageService usageService, AutomationLogService log, IEnumerable<IAiProvider> providers)
    {
        _usageService = usageService;
        _log = log;
        _providers = providers;
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString
    };

    public static AiProviderType GetConfiguredProvider(AiContentStudioSettings settings, AiTask task) => task switch
    {
        AiTask.Research => settings.ResearchProvider,
        AiTask.Writing => settings.WritingProvider,
        AiTask.Editing => settings.EditingProvider,
        AiTask.Seo => settings.SeoProvider,
        AiTask.Evaluation => settings.EvaluationProvider,
        AiTask.Image => settings.ImageProvider,
        _ => settings.WritingProvider
    };

    public bool AnyProviderConfigured(AiContentStudioSettings settings) => _providers.Any(p => p.IsConfigured(settings));

    private IList<IAiProvider> GetProviderChain(AiContentStudioSettings settings, AiTask task)
    {
        var preferred = GetConfiguredProvider(settings, task);
        var chain = _providers.Where(p => p.Type == preferred && p.IsConfigured(settings)).ToList();
        if (settings.EnableProviderFallback || chain.Count == 0)
            chain.AddRange(_providers.Where(p => p.Type != preferred && p.IsConfigured(settings)));

        if (chain.Count == 0)
            throw new AiProviderException("No AI provider is configured. Add an OpenAI or Gemini API key in AI Content Studio settings.");

        return chain;
    }

    public async Task<AiTextResult> GenerateTextAsync(AiTextRequest request, AiContentStudioSettings settings, CancellationToken cancellationToken = default)
    {
        await _usageService.EnsureWithinBudgetAsync(settings, request.ArticleId);

        Exception lastError = null;
        foreach (var provider in GetProviderChain(settings, request.Task))
        {
            var model = provider.GetTextModel(settings, request.UseFastModel);
            for (var attempt = 1; attempt <= Math.Max(1, settings.MaxRetries); attempt++)
            {
                var watch = Stopwatch.StartNew();
                try
                {
                    var result = await provider.GenerateTextAsync(request, settings, cancellationToken);
                    await _usageService.RecordAsync(settings, provider.Type, result.Model, request.Task, result.InputTokens, result.OutputTokens, 0,
                        (int)watch.ElapsedMilliseconds, true, null, request.ArticleId, request.JobId);
                    return result;
                }
                catch (AiProviderException ex)
                {
                    lastError = ex;
                    await _usageService.RecordAsync(settings, provider.Type, model, request.Task, 0, 0, 0,
                        (int)watch.ElapsedMilliseconds, false, ex.Message, request.ArticleId, request.JobId);

                    if (!ex.Retryable)
                        break;

                    await Task.Delay(Backoff(attempt, ex), cancellationToken);
                }
            }

            await _log.WarningAsync("AI", $"{provider.Type} failed for {request.Task}: {lastError?.Message}", articleId: request.ArticleId, jobId: request.JobId);
        }

        throw new AiProviderException($"All AI providers failed for {request.Task}: {lastError?.Message}", retryable: true, inner: lastError);
    }

    /// <summary>Generates text and parses it as JSON into <typeparamref name="T"/>, asking once more if the JSON is broken</summary>
    public async Task<(T Value, AiTextResult Raw)> GenerateJsonAsync<T>(AiTextRequest request, AiContentStudioSettings settings, CancellationToken cancellationToken = default)
    {
        request.JsonOutput = true;
        var raw = await GenerateTextAsync(request, settings, cancellationToken);
        if (TryParseJson<T>(raw.Text, out var value))
            return (value, raw);

        var repair = new AiTextRequest
        {
            Task = request.Task,
            ArticleId = request.ArticleId,
            JobId = request.JobId,
            UseFastModel = true,
            JsonOutput = true,
            SystemPrompt = "You repair malformed JSON. Return only the corrected JSON object, with no commentary and no changes to the content.",
            UserPrompt = raw.Text
        };
        var repaired = await GenerateTextAsync(repair, settings, cancellationToken);
        if (TryParseJson(repaired.Text, out value))
            return (value, raw);

        throw new AiProviderException($"The AI response for {request.Task} was not valid JSON", retryable: true);
    }

    public async Task<AiImageResult> GenerateImageAsync(AiImageRequest request, AiContentStudioSettings settings, CancellationToken cancellationToken = default)
    {
        await _usageService.EnsureWithinBudgetAsync(settings, request.ArticleId);

        Exception lastError = null;
        foreach (var provider in GetProviderChain(settings, AiTask.Image))
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var result = await provider.GenerateImageAsync(request, settings, cancellationToken);
                await _usageService.RecordAsync(settings, provider.Type, result.Model, AiTask.Image, 0, 0, 1,
                    (int)watch.ElapsedMilliseconds, true, null, request.ArticleId, request.JobId);
                return result;
            }
            catch (AiProviderException ex)
            {
                lastError = ex;
                await _usageService.RecordAsync(settings, provider.Type, provider.GetImageModel(settings), AiTask.Image, 0, 0, 0,
                    (int)watch.ElapsedMilliseconds, false, ex.Message, request.ArticleId, request.JobId);
            }
        }

        throw new AiProviderException($"Image generation failed: {lastError?.Message}", retryable: true, inner: lastError);
    }

    private static TimeSpan Backoff(int attempt, AiProviderException ex)
    {
        var seconds = Math.Min(60, Math.Pow(2, attempt) * (ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests ? 5 : 2));
        return TimeSpan.FromSeconds(seconds + Random.Shared.NextDouble() * 2);
    }

    public static bool TryParseJson<T>(string text, out T value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var cleaned = FenceRegex().Replace(text.Trim(), string.Empty).Trim();
        var isArray = typeof(System.Collections.IEnumerable).IsAssignableFrom(typeof(T)) && typeof(T) != typeof(string);
        var open = isArray ? '[' : '{';
        var close = isArray ? ']' : '}';
        var start = cleaned.IndexOf(open);
        var end = cleaned.LastIndexOf(close);
        if (start < 0 || end <= start)
            return false;

        try
        {
            value = JsonSerializer.Deserialize<T>(cleaned[start..(end + 1)], JsonOptions);
            return value is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    [GeneratedRegex("^```(?:json)?|```$", RegexOptions.Multiline)]
    private static partial Regex FenceRegex();
}
