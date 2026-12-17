using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Research;

public class FetchResult
{
    public bool Success { get; set; }
    public string FinalUrl { get; set; }
    public int StatusCode { get; set; }
    public string ContentType { get; set; }
    public string Body { get; set; }
    public string Error { get; set; }
    public bool BlockedByRobots { get; set; }
}

/// <summary>
/// Fetches public web pages for research and verification. URLs come from AI output and feeds, so every hop
/// is checked: http(s) only, no private / loopback / link-local addresses (SSRF protection), robots.txt is
/// honoured, redirects are followed manually and re-checked, and responses are size-limited.
/// </summary>
public class SafeWebFetcher
{
    private const int MaxRedirects = 5;
    private const int MaxBytes = 3 * 1024 * 1024;

    private static readonly ConcurrentDictionary<string, (DateTime Fetched, List<string> Disallow)> RobotsCache = new();
    private readonly IHttpClientFactory _httpClientFactory;

    public SafeWebFetcher(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public async Task<FetchResult> FetchAsync(string url, CancellationToken ct, bool checkRobots = true)
    {
        var current = url;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!Uri.TryCreate(current, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                return Fail(current, "Not an http(s) URL");

            if (!await IsPublicHostAsync(uri.DnsSafeHost, ct))
                return Fail(current, "Host resolves to a private or reserved address");

            //redirect services (e.g. search grounding links) are followed; robots applies to the publisher's page
            if (checkRobots && !IsKnownRedirector(uri) && !await IsAllowedByRobotsAsync(uri, ct))
                return new FetchResult { FinalUrl = current, BlockedByRobots = true, Error = "Disallowed by robots.txt" };

            var client = _httpClientFactory.CreateClient(AiContentStudioDefaults.ResearchHttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("User-Agent", AiContentStudioDefaults.UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/rss+xml,application/atom+xml,application/xml;q=0.9,*/*;q=0.5");

            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return Fail(current, ex.Message);
            }

            using (response)
            {
                var code = (int)response.StatusCode;
                if (code is >= 300 and < 400 && response.Headers.Location is not null)
                {
                    current = new Uri(uri, response.Headers.Location).ToString();
                    continue;
                }

                var result = new FetchResult
                {
                    FinalUrl = uri.ToString(),
                    StatusCode = code,
                    ContentType = response.Content.Headers.ContentType?.MediaType
                };

                if (!response.IsSuccessStatusCode)
                {
                    result.Error = $"HTTP {code}";
                    return result;
                }

                if (response.Content.Headers.ContentLength > MaxBytes)
                {
                    result.Error = "Response too large";
                    return result;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                var buffer = new byte[MaxBytes];
                var total = 0;
                int read;
                while (total < MaxBytes && (read = await stream.ReadAsync(buffer.AsMemory(total, MaxBytes - total), ct)) > 0)
                    total += read;

                var charset = response.Content.Headers.ContentType?.CharSet;
                Encoding encoding;
                try { encoding = string.IsNullOrEmpty(charset) ? Encoding.UTF8 : Encoding.GetEncoding(charset.Trim('"')); }
                catch (ArgumentException) { encoding = Encoding.UTF8; }

                result.Body = encoding.GetString(buffer, 0, total);
                result.Success = true;
                return result;
            }
        }

        return Fail(url, "Too many redirects");
    }

    private static FetchResult Fail(string url, string error) => new() { FinalUrl = url, Error = error };

    private static bool IsKnownRedirector(Uri uri) =>
        uri.Host.EndsWith("vertexaisearch.cloud.google.com", StringComparison.OrdinalIgnoreCase);

    public static async Task<bool> IsPublicHostAsync(string host, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(host) || host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return false;

        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(host, out var literal) ? new[] { literal } : await Dns.GetHostAddressesAsync(host, ct);
        }
        catch (SocketException)
        {
            return false;
        }

        return addresses.Length > 0 && addresses.All(IsPublicAddress);
    }

    private static bool IsPublicAddress(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6None))
            return false;

        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC);

        var b = ip.GetAddressBytes();
        return !(b[0] == 10 || b[0] == 127 || b[0] == 0 ||
                 (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                 (b[0] == 192 && b[1] == 168) ||
                 (b[0] == 169 && b[1] == 254) ||
                 (b[0] == 100 && b[1] >= 64 && b[1] <= 127) ||
                 b[0] >= 224);
    }

    private async Task<bool> IsAllowedByRobotsAsync(Uri uri, CancellationToken ct)
    {
        var key = uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        if (!RobotsCache.TryGetValue(key, out var entry) || entry.Fetched < DateTime.UtcNow.AddHours(-12))
        {
            var rules = new List<string>();
            var robots = await FetchAsync($"{key}/robots.txt", ct, checkRobots: false);
            if (robots.Success && !string.IsNullOrEmpty(robots.Body))
                rules = ParseRobots(robots.Body);

            entry = (DateTime.UtcNow, rules);
            RobotsCache[key] = entry;
        }

        var path = uri.PathAndQuery;
        return !entry.Disallow.Any(rule => rule.Length > 0 && path.StartsWith(rule, StringComparison.Ordinal));
    }

    /// <summary>Disallow rules that apply to us: our own user agent group if present, otherwise the * group</summary>
    private static List<string> ParseRobots(string content)
    {
        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var currentAgents = new List<string>();
        var lastWasAgent = false;

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Split('#')[0].Trim();
            var colon = line.IndexOf(':');
            if (colon <= 0)
                continue;

            var field = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();

            if (field == "user-agent")
            {
                if (!lastWasAgent)
                    currentAgents = new List<string>();
                currentAgents.Add(value);
                if (!groups.ContainsKey(value))
                    groups[value] = new List<string>();
                lastWasAgent = true;
            }
            else
            {
                lastWasAgent = false;
                if (field == "disallow")
                    foreach (var agent in currentAgents)
                        groups[agent].Add(value);
            }
        }

        var ours = groups.FirstOrDefault(g => AiContentStudioDefaults.UserAgent.StartsWith(g.Key, StringComparison.OrdinalIgnoreCase) && g.Key != "*");
        if (ours.Value is not null)
            return ours.Value;

        return groups.TryGetValue("*", out var all) ? all : new List<string>();
    }
}
