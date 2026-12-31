using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ProxyNodeHub;

/// <summary>Canonical node identity used only for deduplication; it never replaces the original node URI.</summary>
public static class NodeFingerprint
{
    public const int Version = 2;
    public static string CachePrefix => $"v{Version}:";

    public static string? Create(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var value = line.Trim();
        if (value.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase))
            return VmessFingerprint(value[8..]) is { } hash ? CachePrefix + hash : null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host)) return null;
        var scheme = uri.Scheme.ToLowerInvariant();
        var port = uri.IsDefaultPort ? DefaultPort(scheme) : uri.Port;
        var query = string.Join('&', uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString).OrderBy(x => x, StringComparer.Ordinal));
        var userInfo = Uri.UnescapeDataString(uri.UserInfo);
        var canonical = $"{scheme}\n{NormalizeHost(uri.Host)}\n{port}\n{userInfo}\n{query}";
        return CachePrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string? VmessFingerprint(string encoded)
    {
        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(PadBase64(encoded)));
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var fields = new[] { "add", "port", "id", "aid", "scy", "net", "type", "host", "path", "tls", "sni", "alpn", "fp" };
            var values = fields.Select(field => root.TryGetProperty(field, out var item)
                ? item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : item.GetRawText()
                : "");
            var canonical = string.Join('\n', values.Select((value, index) => index == 0 ? NormalizeHost(value) : value));
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException) { return null; }
    }

    /// <summary>补齐 base64 padding 并兼容 URL-safe 字符，供无 padding 的 vmess 串使用。</summary>
    private static string PadBase64(string s)
    {
        s = s.Trim().Replace('-', '+').Replace('_', '/');
        return (s.Length % 4) switch
        {
            2 => s + "==",
            3 => s + "=",
            _ => s
        };
    }

    private static string NormalizeHost(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();

    private static int DefaultPort(string scheme) => scheme switch
    {
        "vmess" or "vless" or "trojan" or "hy2" or "hysteria2" or "hysteria" or "tuic" or "anytls" => 443,
        _ => 0
    };
}
