using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ProxyNodeHub;

/// <summary>节点 URI 解析 / 计数 / 去重合并</summary>
public static class NodeParser
{
    private static readonly string[] Protocols =
        { "vmess://", "vless://", "trojan://", "ss://", "ssr://", "hy2://", "hysteria2://", "hysteria://", "tuic://", "anytls://" };

    /// <summary>统计内容中的节点数 (支持 Base64 订阅 / Clash YAML)</summary>
    public static int CountNodes(string? content)
    {
        if (string.IsNullOrEmpty(content)) return 0;
        // Match YAML's printable-character boundary used by subs-check's Go parser.
        if (content.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r' or '\u0085'))) return 0;
        var lines = SplitNodeLines(content);
        if (lines.Count > 0) return lines.Count;
        try
        {
            var yaml = new YamlStream();
            yaml.Load(new System.IO.StringReader(content));
            if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root ||
                !root.Children.TryGetValue(new YamlScalarNode("proxies"), out var value) || value is not YamlSequenceNode proxies)
                return SingBoxJsonAdapter.CountNodes(content);

            // Count actual node mappings, never names in proxy-groups or empty templates.
            // This validates subscription structure, not reachability or protocol credentials.
            return proxies.Children.OfType<YamlMappingNode>().Count(proxy =>
                !string.IsNullOrWhiteSpace(Scalar(proxy, "name")) &&
                !string.IsNullOrWhiteSpace(Scalar(proxy, "type")) &&
                !string.IsNullOrWhiteSpace(Scalar(proxy, "server")) &&
                int.TryParse(Scalar(proxy, "port"), out var port) && port is >= 1 and <= 65535);
        }
        catch (YamlException) { return SingBoxJsonAdapter.CountNodes(content); }

        static string? Scalar(YamlMappingNode node, string key) =>
            node.Children.TryGetValue(new YamlScalarNode(key), out var value) && value is YamlScalarNode scalar ? scalar.Value : null;
    }

    /// <summary>把文本拆成节点 URI 行列表 (自动处理整块 Base64)</summary>
    public static List<string> SplitNodeLines(string content)
    {
        var result = new List<string>();
        var text = content.Trim();

        if (!Protocols.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase)))
        {
            var decoded = TryDecodeBase64(text);
            if (decoded != null && Protocols.Any(p => decoded.Contains(p, StringComparison.OrdinalIgnoreCase)))
                text = decoded;
        }

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length > 10 && Protocols.Any(p => line.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                result.Add(line);
        }
        return result;
    }

    /// <summary>提取去重键 (server:port)</summary>
    public static string? GetDedupKey(string uri)
    {
        try
        {
            uri = uri.Trim();

            if (uri.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase))
            {
                var json = TryDecodeBase64(uri[8..]);
                if (json == null) return null;
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var add = root.TryGetProperty("add", out var a) ? a.GetString() : null;
                var port = root.TryGetProperty("port", out var p) ? p.ToString() : null;
                if (!string.IsNullOrEmpty(add)) return $"{add}:{port}";
                return null;
            }

            if (uri.StartsWith("vless://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase) ||
                uri.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("hysteria2://", StringComparison.OrdinalIgnoreCase) ||
                uri.StartsWith("hysteria://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("tuic://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("anytls://", StringComparison.OrdinalIgnoreCase))
            {
                var rest = uri[(uri.IndexOf("://") + 3)..];
                if (rest.Contains('@')) rest = rest[(rest.LastIndexOf('@') + 1)..];
                foreach (var sep in new[] { '?', '#', '/' })
                    if (rest.Contains(sep)) rest = rest[..rest.IndexOf(sep)];
                return rest.Contains(':') ? rest : null;
            }

            if (uri.StartsWith("ss://", StringComparison.OrdinalIgnoreCase))
            {
                var rest = uri[5..];
                if (rest.Contains('@')) rest = rest[(rest.LastIndexOf('@') + 1)..];
                foreach (var sep in new[] { '#', '/' })
                    if (rest.Contains(sep)) rest = rest[..rest.IndexOf(sep)];
                return rest.Contains(':') ? rest : null;
            }

            if (uri.StartsWith("ssr://", StringComparison.OrdinalIgnoreCase))
            {
                var decoded = TryDecodeBase64(uri[6..]);
                if (decoded != null)
                {
                    var parts = decoded.Split(':');
                    if (parts.Length > 1) return $"{parts[0]}:{parts[1]}";
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>合并多个订阅内容: 解析 → 规范化指纹去重 → 输出。</summary>
    public static (string plain, string base64, int total, int unique) MergeNodes(List<string> contents)
    {
        var result = MergeWithSources(contents.Select(content => ("", content, (DateTimeOffset?)null)).ToList());
        return (result.plain, result.base64, result.total, result.unique);
    }

    public static (string plain, string base64, int total, int unique, Dictionary<string, NodeSourceMetadata> sources)
        MergeWithSources(List<(string source, string content, DateTimeOffset? seenAt)> entries)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nodes = new List<string>();
        var sources = new Dictionary<string, NodeSourceMetadata>(StringComparer.OrdinalIgnoreCase);
        int total = 0;
        var now = DateTimeOffset.UtcNow;

        foreach (var entry in entries)
        {
            if (string.IsNullOrEmpty(entry.content)) continue;
            var seenAt = entry.seenAt ?? now;
            foreach (var line in SplitNodeLines(entry.content))
            {
                total++;
                var fingerprint = NodeFingerprint.Create(line);
                if (fingerprint == null) continue;
                if (!seen.Add(fingerprint))
                {
                    if (sources.TryGetValue(fingerprint, out var existing))
                        sources[fingerprint] = existing with
                        {
                            LastSeenAt = seenAt > existing.LastSeenAt ? seenAt : existing.LastSeenAt,
                            Sources = AddSource(existing.Sources, entry.source)
                        };
                    continue;
                }
                nodes.Add(line);
                sources[fingerprint] = new NodeSourceMetadata(
                    string.IsNullOrEmpty(entry.source) ? [] : [entry.source], seenAt, seenAt);
            }
        }

        var plain = string.Join("\n", nodes);
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
        return (plain, b64, total, nodes.Count, sources);
    }

    private static List<string> AddSource(List<string> sources, string source) =>
        string.IsNullOrEmpty(source) || sources.Contains(source, StringComparer.OrdinalIgnoreCase)
            ? sources : [.. sources, source];

    private static string? TryDecodeBase64(string s)
    {
        try
        {
            s = s.Trim().Replace("-", "+").Replace("_", "/");
            if (s.Length == 0) return null;
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
                case 1: return null;
            }
            return Encoding.UTF8.GetString(Convert.FromBase64String(s));
        }
        catch { return null; }
    }
}
