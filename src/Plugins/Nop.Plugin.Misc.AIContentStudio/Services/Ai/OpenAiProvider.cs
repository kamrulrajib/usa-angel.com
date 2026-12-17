using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nop.Plugin.Misc.AIContentStudio.Domain;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Ai;

/// <summary>
/// OpenAI: Chat Completions for plain generation, the Responses API with the web_search tool for research,
/// and the Images API for pictures.
/// </summary>
public class OpenAiProvider : IAiProvider
{
    private readonly CredentialService _credentialService;
    private readonly IHttpClientFactory _httpClientFactory;

    public OpenAiProvider(CredentialService credentialService, IHttpClientFactory httpClientFactory)
    {
        _credentialService = credentialService;
        _httpClientFactory = httpClientFactory;
    }

    public AiProviderType Type => AiProviderType.OpenAi;

    public bool IsConfigured(AiContentStudioSettings settings) => !string.IsNullOrEmpty(settings.OpenAiApiKeyEncrypted);

    public string GetTextModel(AiContentStudioSettings settings, bool fast) =>
        fast && !string.IsNullOrWhiteSpace(settings.OpenAiFastModel) ? settings.OpenAiFastModel : settings.OpenAiTextModel;

    public string GetImageModel(AiContentStudioSettings settings) => settings.OpenAiImageModel;

    public async Task<AiTextResult> GenerateTextAsync(AiTextRequest request, AiContentStudioSettings settings, CancellationToken cancellationToken)
    {
        var model = GetTextModel(settings, request.UseFastModel);
        var maxTokens = request.MaxOutputTokens ?? settings.MaxOutputTokensPerCall;

        return request.UseWebSearch
            ? await ResponsesWithSearchAsync(request, settings, model, maxTokens, cancellationToken)
            : await ChatCompletionAsync(request, settings, model, maxTokens, cancellationToken);
    }

    private async Task<AiTextResult> ChatCompletionAsync(AiTextRequest request, AiContentStudioSettings settings, string model, int maxTokens, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["max_completion_tokens"] = maxTokens,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt ?? string.Empty },
                new JsonObject { ["role"] = "user", ["content"] = request.UserPrompt }
            }
        };
        if (request.JsonOutput)
            body["response_format"] = new JsonObject { ["type"] = "json_object" };

        var json = await PostAsync(settings, "chat/completions", body, ct);

        var choice = json["choices"]?[0];
        var finish = choice?["finish_reason"]?.GetValue<string>();
        var text = choice?["message"]?["content"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(text))
            throw new AiProviderException($"OpenAI returned no text (finish_reason: {finish ?? "unknown"})", retryable: finish == "length" ? false : true);

        return new AiTextResult
        {
            Text = text,
            Model = model,
            Provider = Type,
            InputTokens = json["usage"]?["prompt_tokens"]?.GetValue<int>() ?? 0,
            OutputTokens = json["usage"]?["completion_tokens"]?.GetValue<int>() ?? 0
        };
    }

    private async Task<AiTextResult> ResponsesWithSearchAsync(AiTextRequest request, AiContentStudioSettings settings, string model, int maxTokens, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["instructions"] = request.SystemPrompt ?? string.Empty,
            ["input"] = request.UserPrompt,
            ["max_output_tokens"] = maxTokens,
            ["tools"] = new JsonArray { new JsonObject { ["type"] = "web_search" } }
        };

        var json = await PostAsync(settings, "responses", body, ct);

        var result = new AiTextResult
        {
            Model = model,
            Provider = Type,
            InputTokens = json["usage"]?["input_tokens"]?.GetValue<int>() ?? 0,
            OutputTokens = json["usage"]?["output_tokens"]?.GetValue<int>() ?? 0
        };

        var text = new StringBuilder();
        foreach (var item in json["output"]?.AsArray() ?? new JsonArray())
        {
            if (item?["type"]?.GetValue<string>() != "message")
                continue;

            foreach (var part in item["content"]?.AsArray() ?? new JsonArray())
            {
                if (part?["type"]?.GetValue<string>() != "output_text")
                    continue;

                text.Append(part["text"]?.GetValue<string>());
                foreach (var annotation in part["annotations"]?.AsArray() ?? new JsonArray())
                {
                    if (annotation?["type"]?.GetValue<string>() == "url_citation" && annotation["url"] is not null)
                        result.Citations.Add(new WebCitation(annotation["url"].GetValue<string>(), annotation["title"]?.GetValue<string>()));
                }
            }
        }

        result.Text = text.ToString();
        if (string.IsNullOrWhiteSpace(result.Text))
            throw new AiProviderException("OpenAI web search returned no text", retryable: true);

        return result;
    }

    public async Task<AiImageResult> GenerateImageAsync(AiImageRequest request, AiContentStudioSettings settings, CancellationToken cancellationToken)
    {
        //gpt-image-1 accepts 1024x1024, 1536x1024 (landscape) and 1024x1536 (portrait)
        var size = request.Width > request.Height ? "1536x1024" : request.Width < request.Height ? "1024x1536" : "1024x1024";
        var model = GetImageModel(settings);
        var body = new JsonObject
        {
            ["model"] = model,
            ["prompt"] = request.Prompt,
            ["size"] = size,
            ["n"] = 1
        };

        var json = await PostAsync(settings, "images/generations", body, cancellationToken);
        var b64 = json["data"]?[0]?["b64_json"]?.GetValue<string>();
        if (string.IsNullOrEmpty(b64))
            throw new AiProviderException("OpenAI returned no image data");

        return new AiImageResult { Bytes = Convert.FromBase64String(b64), MimeType = "image/png", Model = model, Provider = Type };
    }

    private async Task<JsonNode> PostAsync(AiContentStudioSettings settings, string path, JsonObject body, CancellationToken ct)
    {
        var apiKey = _credentialService.Unprotect(settings.OpenAiApiKeyEncrypted)
            ?? throw new AiProviderException("OpenAI API key is not configured or cannot be decrypted");

        var client = _httpClientFactory.CreateClient(AiContentStudioDefaults.HttpClientName);
        client.Timeout = TimeSpan.FromSeconds(Math.Max(30, settings.RequestTimeoutSeconds));

        using var message = new HttpRequestMessage(HttpMethod.Post, $"{settings.OpenAiBaseUrl.TrimEnd('/')}/{path}");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        message.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(message, ct);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AiProviderException("OpenAI request timed out", retryable: true, inner: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderException($"OpenAI request failed: {ex.Message}", retryable: true, inner: ex);
        }

        using (response)
        {
            var content = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                var error = TryGetError(content) ?? content[..Math.Min(content.Length, 500)];
                throw new AiProviderException($"OpenAI {(int)response.StatusCode}: {error}", response.StatusCode,
                    AiProviderException.IsRetryableStatus(response.StatusCode));
            }

            return JsonNode.Parse(content);
        }
    }

    private static string TryGetError(string content)
    {
        try
        {
            return JsonNode.Parse(content)?["error"]?["message"]?.GetValue<string>();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
