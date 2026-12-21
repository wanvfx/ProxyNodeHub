using System.Text.Json;

namespace ProxyNodeHub;

/// <summary>Count real sing-box proxy outbounds without converting them to lossy URI strings.</summary>
public static class SingBoxJsonAdapter
{
    private static readonly HashSet<string> ControlTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "direct", "block", "dns", "selector", "urltest"
    };

    public static int CountNodes(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return 0;
        try
        {
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("outbounds", out var outbounds) ||
                outbounds.ValueKind != JsonValueKind.Array) return 0;
            var count = 0;
            foreach (var item in outbounds.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (!item.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
                    ControlTypes.Contains(type.GetString() ?? "")) continue;
                if (!item.TryGetProperty("server", out var server) || server.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(server.GetString())) continue;
                if (!item.TryGetProperty("server_port", out var port) || port.ValueKind != JsonValueKind.Number ||
                    !port.TryGetInt32(out var value) || value is < 1 or > 65535) continue;
                count++;
            }
            return count;
        }
        catch (JsonException) { return 0; }
    }
}
