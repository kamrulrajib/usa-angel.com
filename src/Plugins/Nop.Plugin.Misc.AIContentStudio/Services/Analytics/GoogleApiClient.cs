using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Google.Apis.Auth.OAuth2;
using Nop.Plugin.Misc.AIContentStudio.Services.Common;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Analytics;

public record SearchRow(string Page, DateTime Date, string Query, int Clicks, int Impressions, decimal Position);
public record AnalyticsRow(string PagePath, DateTime Date, int Views, int KeyEvents);

/// <summary>
/// Read-only access to Google Search Console and the GA4 Data API with a service account.
/// The service account must be added as a user to the Search Console property and the GA4 property.
/// </summary>
public class GoogleApiClient
{
    private const string SearchConsoleScope = "https://www.googleapis.com/auth/webmasters.readonly";
    private const string AnalyticsScope = "https://www.googleapis.com/auth/analytics.readonly";

    private readonly CredentialService _credentialService;
    private readonly IHttpClientFactory _httpClientFactory;

    public GoogleApiClient(CredentialService credentialService, IHttpClientFactory httpClientFactory)
    {
        _credentialService = credentialService;
        _httpClientFactory = httpClientFactory;
    }

    public bool IsSearchConsoleConfigured(AiContentStudioSettings s) =>
        !string.IsNullOrEmpty(s.GoogleServiceAccountJsonEncrypted) && !string.IsNullOrWhiteSpace(s.SearchConsoleSiteUrl);

    public bool IsAnalyticsConfigured(AiContentStudioSettings s) =>
        !string.IsNullOrEmpty(s.GoogleServiceAccountJsonEncrypted) && !string.IsNullOrWhiteSpace(s.Ga4PropertyId);

    private async Task<string> GetTokenAsync(AiContentStudioSettings settings, string scope, CancellationToken ct)
    {
        var json = _credentialService.Unprotect(settings.GoogleServiceAccountJsonEncrypted)
                   ?? throw new InvalidOperationException("Google service account key is missing or cannot be decrypted");

        var credential = CredentialFactory.FromJson<ServiceAccountCredential>(json).ToGoogleCredential().CreateScoped(scope);
        return await ((ITokenAccess)credential).GetAccessTokenForRequestAsync(cancellationToken: ct);
    }

    private async Task<JsonNode> PostAsync(string url, string token, JsonObject body, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient(AiContentStudioDefaults.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, ct);
        var content = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Google API {(int)response.StatusCode}: {content[..Math.Min(500, content.Length)]}");
        return JsonNode.Parse(content);
    }

    /// <summary>Clicks, impressions and position per page and day (and per page and query)</summary>
    public async Task<IList<SearchRow>> GetSearchRowsAsync(AiContentStudioSettings settings, DateTime from, DateTime to, bool byQuery, CancellationToken ct)
    {
        var token = await GetTokenAsync(settings, SearchConsoleScope, ct);
        var site = Uri.EscapeDataString(settings.SearchConsoleSiteUrl.Trim());
        var body = new JsonObject
        {
            ["startDate"] = from.ToString("yyyy-MM-dd"),
            ["endDate"] = to.ToString("yyyy-MM-dd"),
            ["dimensions"] = byQuery ? new JsonArray("page", "query") : new JsonArray("page", "date"),
            ["rowLimit"] = 25000,
            ["dimensionFilterGroups"] = new JsonArray(new JsonObject
            {
                ["filters"] = new JsonArray(new JsonObject { ["dimension"] = "page", ["operator"] = "notContains", ["expression"] = "?" })
            })
        };

        var json = await PostAsync($"https://searchconsole.googleapis.com/webmasters/v3/sites/{site}/searchAnalytics/query", token, body, ct);
        var rows = new List<SearchRow>();
        foreach (var row in json["rows"]?.AsArray() ?? new JsonArray())
        {
            var keys = row["keys"]!.AsArray();
            rows.Add(new SearchRow(
                keys[0]!.GetValue<string>(),
                byQuery ? to : DateTime.Parse(keys[1]!.GetValue<string>()),
                byQuery ? keys[1]!.GetValue<string>() : null,
                (int)row["clicks"]!.GetValue<double>(),
                (int)row["impressions"]!.GetValue<double>(),
                (decimal)row["position"]!.GetValue<double>()));
        }

        return rows;
    }

    /// <summary>Page views and key events (conversions) per page path and day</summary>
    public async Task<IList<AnalyticsRow>> GetAnalyticsRowsAsync(AiContentStudioSettings settings, DateTime from, DateTime to, CancellationToken ct)
    {
        var token = await GetTokenAsync(settings, AnalyticsScope, ct);
        var property = settings.Ga4PropertyId.Trim().Replace("properties/", string.Empty);
        var body = new JsonObject
        {
            ["dateRanges"] = new JsonArray(new JsonObject { ["startDate"] = from.ToString("yyyy-MM-dd"), ["endDate"] = to.ToString("yyyy-MM-dd") }),
            ["dimensions"] = new JsonArray(new JsonObject { ["name"] = "pagePath" }, new JsonObject { ["name"] = "date" }),
            ["metrics"] = new JsonArray(new JsonObject { ["name"] = "screenPageViews" }, new JsonObject { ["name"] = "keyEvents" }),
            ["limit"] = 100000
        };

        var json = await PostAsync($"https://analyticsdata.googleapis.com/v1beta/properties/{property}:runReport", token, body, ct);
        var rows = new List<AnalyticsRow>();
        foreach (var row in json["rows"]?.AsArray() ?? new JsonArray())
        {
            var dims = row["dimensionValues"]!.AsArray();
            var mets = row["metricValues"]!.AsArray();
            rows.Add(new AnalyticsRow(
                dims[0]!["value"]!.GetValue<string>(),
                DateTime.ParseExact(dims[1]!["value"]!.GetValue<string>(), "yyyyMMdd", null),
                int.TryParse(mets[0]!["value"]!.GetValue<string>(), out var v) ? v : 0,
                (int)(double.TryParse(mets[1]!["value"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture, out var k) ? k : 0)));
        }

        return rows;
    }
}
