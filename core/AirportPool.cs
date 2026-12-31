using System.Text.Json;

namespace ProxyNodeHub;

/// <summary>机场池中的一条订阅源。</summary>
public sealed class AirportPoolEntry
{
    public string Url { get; set; } = "";
    public string Source { get; set; } = "";
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
    /// <summary>candidate / valid / invalid。</summary>
    public string Status { get; set; } = "candidate";
    public int NodeCount { get; set; }
    public int FailCount { get; set; }
    public DateTimeOffset? CooldownUntil { get; set; }
}

public sealed class AirportPoolData
{
    public DateTimeOffset SavedAt { get; set; }
    public List<AirportPoolEntry> Entries { get; set; } = new();
}

/// <summary>
/// 机场池：自动收集候选订阅源，去重、冷却、持久化。
/// <list type="bullet">
/// <item>失效源进入冷却（默认 14 天），冷却期内不再作为候选；</item>
/// <item>容量上限 500 条，超出淘汰最久未见的条目。</item>
/// </list>
/// </summary>
public sealed class AirportPoolStore
{
    public const int DefaultCooldownDays = 14;
    public const int MaxEntries = 500;

    private readonly string path;
    private readonly object gate = new();
    private AirportPoolData data;

    public AirportPoolStore(string directory)
    {
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, "airport-pool.json");
        data = File.Exists(path)
            ? (JsonSerializer.Deserialize<AirportPoolData>(File.ReadAllText(path)) ?? new AirportPoolData())
            : new AirportPoolData();
        data.Entries ??= new List<AirportPoolEntry>();
    }

    public IReadOnlyList<AirportPoolEntry> Entries { get { lock (gate) return data.Entries.ToArray(); } }

    public int Count { get { lock (gate) return data.Entries.Count; } }

    /// <summary>规范化订阅 URL：去空白、去 #fragment。</summary>
    public static string NormalizeUrl(string? url)
    {
        var trimmed = (url ?? "").Trim();
        var hash = trimmed.IndexOf('#');
        if (hash >= 0) trimmed = trimmed[..hash];
        return trimmed;
    }

    private static bool IsHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrWhiteSpace(uri.Host);

    public void AddOrUpdate(string url, string source, DateTimeOffset now)
    {
        var normalized = NormalizeUrl(url);
        if (string.IsNullOrWhiteSpace(normalized) || !IsHttpUrl(normalized)) return;
        lock (gate)
        {
            var existing = data.Entries.FirstOrDefault(e => string.Equals(e.Url, normalized, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.LastSeenAt = now;
                if (string.IsNullOrWhiteSpace(existing.Source)) existing.Source = source;
                return;
            }
            data.Entries.Add(new AirportPoolEntry
            {
                Url = normalized, Source = source, FirstSeenAt = now, LastSeenAt = now
            });
            while (data.Entries.Count > MaxEntries)
            {
                var oldest = data.Entries.OrderBy(e => e.LastSeenAt).First();
                data.Entries.Remove(oldest);
            }
        }
    }

    public void SyncFromSubscriptions(IEnumerable<string> urls, string source, DateTimeOffset now)
    {
        foreach (var url in urls) AddOrUpdate(url, source, now);
    }

    public void MarkChecked(string url, bool ok, int nodeCount, DateTimeOffset now)
    {
        var normalized = NormalizeUrl(url);
        lock (gate)
        {
            var entry = data.Entries.FirstOrDefault(e => string.Equals(e.Url, normalized, StringComparison.OrdinalIgnoreCase));
            if (entry is null) return;
            entry.LastCheckedAt = now;
            if (ok)
            {
                entry.Status = "valid";
                entry.NodeCount = nodeCount;
                entry.FailCount = 0;
                entry.CooldownUntil = null;
            }
            else
            {
                entry.Status = "invalid";
                entry.FailCount++;
                entry.CooldownUntil = now.AddDays(DefaultCooldownDays);
            }
        }
    }

    /// <summary>可用的候选源：不在冷却期内，按最近出现时间排序。</summary>
    public IReadOnlyList<AirportPoolEntry> PickCandidates(DateTimeOffset now)
    {
        lock (gate)
            return data.Entries.Where(e => e.CooldownUntil is null || e.CooldownUntil <= now)
                .OrderBy(e => e.LastSeenAt).ToArray();
    }

    public void Save(DateTimeOffset now)
    {
        lock (gate)
        {
            data.SavedAt = now;
            AtomicFile.Write(path, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
