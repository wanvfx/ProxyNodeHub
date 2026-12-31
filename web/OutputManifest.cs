using System.Text.Json;

namespace ProxyNodeHub.Web;

/// <summary>
/// Headless 输出目录的机读索引（manifest.json）。
/// 描述本轮产物文件、仓库分级（有效/失效/未知）与来源归属，供下游工具直接消费。
/// </summary>
public static class OutputManifest
{
    public const string Schema = "proxynodehub.manifest.v1";

    public static string Build(DiscoverySnapshot snapshot, string format, bool telegramEnabled,
        int telegramNodes, int telegramErrors, int airportPoolCount = 0)
    {
        var manifest = new
        {
            schema = Schema,
            generatedAt = snapshot.GeneratedAt,
            repositories = snapshot.Repositories.Length,
            subscriptions = snapshot.Subscriptions.Length,
            files = new[]
            {
                new { name = "subscriptions.txt", kind = "source-urls", count = snapshot.Subscriptions.Length, included = true },
                new { name = "result.json", kind = "snapshot", count = snapshot.Repositories.Length, included = format == "json" },
                new { name = "run.json", kind = "run-status", count = 1, included = true },
                new { name = "telegram-nodes.txt", kind = "controlled-nodes", count = telegramNodes, included = telegramEnabled },
                new { name = "telegram-status.json", kind = "telegram-status", count = telegramErrors, included = telegramEnabled }
                , new { name = "airport-pool.json", kind = "airport-pool", count = airportPoolCount, included = true }
            },
            groups = new
            {
                valid = snapshot.Repositories.Where(r => r.SourceStatus == "valid").Select(r => r.FullName).ToArray(),
                invalid = snapshot.Repositories.Where(r => r.SourceStatus == "invalid").Select(r => r.FullName).ToArray(),
                unknown = snapshot.Repositories.Where(r => r.SourceStatus is not ("valid" or "invalid")).Select(r => r.FullName).ToArray()
            },
            // 按订阅类型分桶（Base64 / Clash / Singbox / URI …），便于下游按客户端格式取源。
            bySubscriptionType = snapshot.Repositories
                .SelectMany(r => r.Links.Select(l => new { r.FullName, Type = string.IsNullOrWhiteSpace(l.Type) ? "unknown" : l.Type }))
                .GroupBy(x => x.Type, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(x => x.FullName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()),
            repositoryIndex = snapshot.Repositories.Select(r => new
            {
                fullName = r.FullName,
                score = r.Score,
                totalNodes = r.TotalNodes,
                sourceStatus = r.SourceStatus,
                links = r.Links.Count,
                subscriptions = r.Links.Select(l => new { name = l.Name, url = l.Url, nodeCount = l.NodeCount, type = l.Type }).ToArray()
            }).ToArray()
        };
        return JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
    }
}
