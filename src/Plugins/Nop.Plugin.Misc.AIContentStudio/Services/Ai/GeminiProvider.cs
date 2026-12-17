using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Ai;

/// <summary>
/// Google Gemini API: generateContent for text (with optional Google Search grounding) and Imagen for pictures.
/// </summary>
public class GeminiProvider : IAiProvider
{
    private readonly CredentialService _credentialService;
    private readonly IHttpClientFactory _httpClientFactory;

    public GeminiProvider(CredentialService credentialService, IHttpClientFactory httpClientFactory)
    {
        _credentialService = credentialService;
        _httpClientFactory = httpClientFactory;
    }

    public AiProviderType Type => AiProviderType.Gemini;

    public bool IsConfigured(AiContentStudioSettings settings) => !string.IsNullOrEmpty(settings.GeminiApiKeyEncrypted);

    public string GetTextModel(AiContentStudioSettings settings, bool fast) =>
        fast && !string.IsNullOrWhiteSpace(settings.GeminiFastModel) ? settings.GeminiFastModel : settings.GeminiTextModel;

    public string GetImageModel(AiContentStudioSettings settings) => settings.GeminiImageModel;

    public async Task<AiTextResult> GenerateTextAsync(AiTextRequest request, AiContentStudioSettings settings, CancellationToken cancellationToken)
    {
        var model = GetTextModel(settings, request.UseFastModel);
        var generationConfig = new JsonObject
        {
            ["maxOutputTokens"] = request.MaxOutputTokens ?? settings.MaxOutputTokensPerCall
        };

        var body = new JsonObject
        {
            ["contents"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = new JsonArray { new JsonObject { ["text"] = request.UserPrompt } }
                }
            },
            ["generationConfig"] = generationConfig
        };

        if (!string.IsNullOrEmpty(request.SystemPrompt))
            body["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray { new JsonObject { ["text"] = request.SystemPrompt } } };

        if (request.UseWebSearch)
            //grounding cannot be combined with a JSON response type; the caller parses JSON out of the text
            body["tools"] = new JsonArray { new JsonObject { ["google_search"] = new JsonObject() } };
        else if (request.JsonOutput)
            generationConfig["responseMimeType"] = "application/json";

        var json = await PostAsync(settings, $"models/{model}:generateContent", body, cancellationToken);

        var candidate = json["candidates"]?[0];
        var text = new StringBuilder();
        foreach (var part in candidate?["content"]?["parts"]?.AsArray() ?? new JsonArray())
        {
            if (part?["thought"]?.GetValue<bool>() == true)
                continue;
            text.Append(part?["text"]?.GetValue<string>());
        }

        if (text.Length == 0)
        {
            var reason = candidate?["finishReason"]?.GetValue<string>() ?? json["promptFeedback"]?["blockReason"]?.GetValue<string>() ?? "unknown";
            throw new AiProviderException($"Gemini returned no text (reason: {reason})", retryable: reason is "OTHER" or "unknown");
        }

        var result = new AiTextResult
        {
            Text = text.ToString(),
            Model = model,
            Provider = Type,
            InputTokens = json["usageMetadata"]?["promptTokenCount"]?.GetValue<int>() ?? 0,
            OutputTokens = (json["usageMetadata"]?["candidatesTokenCount"]?.GetValue<int>() ?? 0)
                + (json["usageMetadata"]?["thoughtsTokenCount"]?.GetValue<int>() ?? 0)
        };

        //grounding URIs are Google redirect links; SourceVerifier follows them to the publisher's page
        foreach (var chunk in candidate?["groundingMetadata"]?["groundingChunks"]?.AsArray() ?? new JsonArray())
        {
            var web = chunk?["web"];
            if (web?["uri"] is not null)
                result.Citations.Add(new WebCitation(web["uri"].GetValue<string>(), web["title"]?.GetValue<string>()));
        }

        return result;
    }

    public async Task<AiImageResult> GenerateImageAsync(AiImageRequest request, AiContentStudioSettings settings, CancellationToken cancellationToken)
    {
        var model = GetImageModel(settings);
        var ratio = (double)request.Width / Math.Max(1, request.Height);
        var aspect = ratio >= 1.5 ? "16:9" : ratio > 1.1 ? "4:3" : ratio < 0.7 ? "9:16" : ratio < 0.9 ? "3:4" : "1:1";

        var body = new JsonObject
        {
            ["instances"] = new JsonArray { new JsonObject { ["prompt"] = request.Prompt } },
            ["parameters"] = new JsonObject
            {
                ["sampleCount"] = 1,
                ["aspectRatio"] = aspect,
                ["personGeneration"] = "allow_adult"
            }
        };

        var json = await PostAsync(settings, $"models/{model}:predict", body, cancellationToken);
        var prediction = json["predictions"]?[0];
        var b64 = prediction?["bytesBase64Encoded"]?.GetValue<string>();
        if (string.IsNullOrEmpty(b64))
            throw new AiProviderException("Gemini/Imagen returned no image (the prompt may have been filtered)");

        return new AiImageResult
        {
            Bytes = Convert.FromBase64String(b64),
            MimeType = prediction["mimeType"]?.GetValue<string>() ?? "image/png",
            Model = model,
            Provider = Type
        };
    }

    private async Task<JsonNode> PostAsync(AiContentStudioSettings settings, string path, JsonObject body, CancellationToken ct)
    {
        var apiKey = _credentialService.Unprotect(settings.GeminiApiKeyEncrypted)
            ?? throw new AiProviderException("Gemini API key is not configured or cannot be decrypted");

        var client = _httpClientFactory.CreateClient(AiContentStudioDefaults.HttpClientName);
        client.Timeout = TimeSpan.FromSeconds(Math.Max(30, settings.RequestTimeoutSeconds));

        using var message = new HttpRequestMessage(HttpMethod.Post, $"{settings.GeminiBaseUrl.TrimEnd('/')}/{path}");
        //key in a header, never in the URL, so it cannot end up in proxy or server logs
        message.Headers.Add("x-goog-api-key", apiKey);
        message.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(message, ct);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AiProviderException("Gemini request timed out", retryable: true, inner: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderException($"Gemini request failed: {ex.Message}", retryable: true, inner: ex);
        }

        using (response)
        {
            var content = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                string error;
                try { error = JsonNode.Parse(content)?["error"]?["message"]?.GetValue<string>(); }
                catch (JsonException) { error = null; }

                throw new AiProviderException($"Gemini {(int)response.StatusCode}: {error ?? content[..Math.Min(content.Length, 500)]}",
                    response.StatusCode, AiProviderException.IsRetryableStatus(response.StatusCode));
            }

            return JsonNode.Parse(content);
        }
    }
}
