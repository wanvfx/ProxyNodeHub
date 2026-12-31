using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;

namespace ProxyNodeHub;

public sealed record TelegramSourceResult(List<string> Nodes, List<string> Errors);

/// <summary>Optional public Telegram channel connector. Disabled unless explicitly invoked.</summary>
public sealed class TelegramSourceClient : IDisposable
{
    private static readonly Regex ChannelName = new(@"^[A-Za-z0-9_]{5,32}$", RegexOptions.Compiled);
    private static readonly Regex NodeUri = new(
        @"(?i)(?:vmess|vless|trojan|ss|ssr|hy2|hysteria2|hysteria|tuic|anytls)://[^\s""'<>\\`<]+",
        RegexOptions.Compiled);
    private readonly HttpClient http;
    private readonly ConcurrentDictionary<string, CacheEntry> cache = new(StringComparer.OrdinalIgnoreCase);
    private sealed record CacheEntry(List<string> Nodes, string? ETag, DateTimeOffset CachedAt);
    private readonly SemaphoreSlim pace = new(1, 1);
    private DateTimeOffset nextRequestAt = DateTimeOffset.MinValue;
    private const int MaxCacheChannels = 64;
    private const int CacheTtlHours = 6;
    /// <summary>请求间隔（毫秒）；测试可设为 0 加速。</summary>
    internal static int PaceMilliseconds = 250;

    internal int CacheCount => cache.Count;

    public TelegramSourceClient(HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 2 * 1024 * 1024
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(ProductInfo.UserAgent);
    }

    public async Task<TelegramSourceResult> FetchAsync(IEnumerable<string> channels, CancellationToken ct = default)
    {
        var names = channels.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length == 0) throw new ArgumentException("Telegram 频道列表不能为空。");
        if (names.Length > 32) throw new ArgumentException("Telegram 频道最多 32 个。");
        foreach (var name in names)
            if (!ChannelName.IsMatch(name)) throw new ArgumentException($"Telegram 频道名无效: {name}");
        PruneCache();

        var nodes = new ConcurrentBag<string>();
        var errors = new ConcurrentBag<string>();
        using var limit = new SemaphoreSlim(2, 2);
        await Task.WhenAll(names.Select(async channel =>
        {
            await limit.WaitAsync(ct);
            try
            {
                if (cache.TryGetValue(channel, out var fresh) && DateTimeOffset.UtcNow - fresh.CachedAt < TimeSpan.FromMinutes(10))
                {
                    foreach (var node in fresh.Nodes) nodes.Add(node);
                    return;
                }
                using var request = new HttpRequestMessage(HttpMethod.Get, $"https://t.me/s/{channel}");
                await PaceAsync(ct);
                if (cache.TryGetValue(channel, out var cached) && !string.IsNullOrEmpty(cached.ETag))
                    request.Headers.IfNoneMatch.Add(new System.Net.Http.Headers.EntityTagHeaderValue(cached.ETag));
                using var response = await http.SendAsync(request, ct);
                if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
                {
                    cache[channel] = cached with { CachedAt = DateTimeOffset.UtcNow };
                    foreach (var node in cached.Nodes) nodes.Add(node);
                    return;
                }
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    errors.Add($"{channel}: HTTP 404");
                    return;
                }
                response.EnsureSuccessStatusCode();
                var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct));
                var parsed = Parse(html);
                cache[channel] = new CacheEntry(parsed, response.Headers.ETag?.ToString(), DateTimeOffset.UtcNow);
                foreach (var node in parsed) nodes.Add(node);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (HttpRequestException ex)
            {
                errors.Add($"{channel}: HTTP {(int?)ex.StatusCode}");
            }
            finally { limit.Release(); }
        }));
        PruneCache();
        var unique = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
        {
            var fingerprint = NodeFingerprint.Create(node);
            if (fingerprint is not null && unique.Count < 10_000) unique[fingerprint] = node;
        }
        return new TelegramSourceResult(unique.Values.ToList(), errors.ToList());
    }

    private static List<string> Parse(string html)
    {
        var result = new List<string>();
        foreach (Match match in NodeUri.Matches(html))
        {
            var line = match.Value.TrimEnd('.', ',', ';', ')', ']', '}');
            if (line.Length > 12 && NodeParser.CountNodes(line) == 1) result.Add(line);
        }
        return result;
    }

    public void Dispose() => http.Dispose();

    /// <summary>相邻请求至少间隔 250ms，避免并发抓取触发频道限流。</summary>
    private async Task PaceAsync(CancellationToken ct)
    {
        await pace.WaitAsync(ct);
        try
        {
            var wait = nextRequestAt - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            nextRequestAt = DateTimeOffset.UtcNow.AddMilliseconds(PaceMilliseconds);
        }
        finally { pace.Release(); }
    }

    /// <summary>清理过期缓存条目并限制缓存频道数量。</summary>
    private void PruneCache()
    {
        var cutoff = DateTimeOffset.UtcNow.AddHours(-CacheTtlHours);
        foreach (var kv in cache)
            if (kv.Value.CachedAt < cutoff) cache.TryRemove(kv.Key, out _);
        while (cache.Count > MaxCacheChannels)
        {
            var oldest = cache.OrderBy(kv => kv.Value.CachedAt).FirstOrDefault();
            if (oldest.Key is null || !cache.TryRemove(oldest.Key, out _)) break;
        }
    }
}
