using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ProxyNodeHub;

/// <summary>Count real sing-box proxy outbounds without converting them to lossy URI strings.</summary>
public static class SingBoxJsonAdapter
{
    private static readonly HashSet<string> ControlTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "direct", "block", "dns", "selector", "urltest"
    };

    public static int CountNodes(string? content) => Parse(content).Count;

    public static List<NormalizedNode> Parse(string? content)
    {
        var result = new List<NormalizedNode>();
        if (string.IsNullOrWhiteSpace(content)) return result;
        try
        {
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("outbounds", out var outbounds) ||
                outbounds.ValueKind != JsonValueKind.Array) return result;
            foreach (var item in outbounds.EnumerateArray())
            {
                if (result.Count >= 10_000) break;
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (!item.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
                    ControlTypes.Contains(type.GetString() ?? "")) continue;
                if (!item.TryGetProperty("server", out var server) || server.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(server.GetString())) continue;
                if (!item.TryGetProperty("server_port", out var port) || port.ValueKind != JsonValueKind.Number ||
                    !port.TryGetInt32(out var portNumber) || portNumber is < 1 or > 65535) continue;

                var tls = item.TryGetProperty("tls", out var tlsValue) && tlsValue.ValueKind == JsonValueKind.Object
                    ? (JsonElement?)tlsValue : null;
        // 只有显式声明 tls 对象且 enabled=true 才算启用 TLS；缺少 tls 字段按未启用处理。
        var tlsEnabled = tls is { } tlsObject && tlsObject.TryGetProperty("enabled", out var enabled) &&
            enabled.ValueKind == JsonValueKind.True;
                var sni = tlsEnabled && tls is { } tlsElement && tlsElement.TryGetProperty("server_name", out var sniValue) &&
                    sniValue.ValueKind == JsonValueKind.String ? sniValue.GetString() : null;
                var transport = item.TryGetProperty("transport", out var transportValue) &&
                    transportValue.ValueKind == JsonValueKind.Object ? (JsonElement?)transportValue : null;
                var transportType = transport is { } transportElement && transportElement.TryGetProperty("type", out var transportTypeValue) &&
                    transportTypeValue.ValueKind == JsonValueKind.String ? transportTypeValue.GetString() : null;
                var tag = item.TryGetProperty("tag", out var tagValue) && tagValue.ValueKind == JsonValueKind.String
                    ? tagValue.GetString() : null;
                result.Add(new NormalizedNode(
                    type.GetString()!.ToLowerInvariant(),
                    server.GetString()!.Trim(),
                    portNumber,
                    tlsEnabled,
                    sni,
                    transportType,
                    HashAuth(item),
                    tls is not null ? Hash(tls.Value.GetRawText()) : "",
                    transport is not null ? Hash(transport.Value.GetRawText()) : "",
                    Hash(item.GetRawText()),
                    tag));
            }
            return result;
        }
        catch (JsonException) { return new List<NormalizedNode>(); }
    }

    private static string HashAuth(JsonElement item)
    {
        var values = new List<string>();
        foreach (var key in new[] { "uuid", "password", "username", "private_key", "short_id", "public_key" })
            if (item.TryGetProperty(key, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                values.Add($"{key}={value}");
        return Hash(string.Join('\n', values));
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
