using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ProxyNodeHub;

/// <summary>
/// 把节点 URI 列表转换为 Clash(mihomo) 可用的 YAML（proxies 列表）。
/// 复用 <see cref="SingBoxJsonWriter.BuildOutbound"/> 的 URI→outbound 解析，再映射到 Clash 代理字段；
/// 无法解析的 URI 跳过。字符串统一用双引号（JSON 转义）包裹，规避 YAML 裸值坑。
/// </summary>
public static class ClashYamlWriter
{
    public static string Build(IEnumerable<string> uris)
    {
        var sb = new StringBuilder();
        sb.Append("proxies:\n");
        foreach (var uri in uris)
        {
            var obj = SingBoxJsonWriter.BuildOutbound(uri);
            if (obj is null) continue;
            AppendProxy(sb, obj, uri);
        }
        return sb.ToString();
    }

    private static void AppendProxy(StringBuilder sb, JsonObject o, string uri)
    {
        var type = Str(o, "type");
        var server = Str(o, "server");
        var port = Int(o, "server_port");
        if (string.IsNullOrEmpty(type) || string.IsNullOrEmpty(server) || port <= 0) return;
        var name = Str(o, "tag");
        if (string.IsNullOrWhiteSpace(name)) name = $"{type}-{server}:{port}";

        var clashType = type == "shadowsocks" ? "ss" : type;
        sb.Append("  - name: ").Append(Quote(name)).Append('\n');
        sb.Append("    type: ").Append(clashType).Append('\n');
        sb.Append("    server: ").Append(Quote(server)).Append('\n');
        sb.Append("    port: ").Append(port).Append('\n');

        var tls = o["tls"] as JsonObject;
        var tlsEnabled = tls is not null && Bool(tls, "enabled");
        var transport = o["transport"] as JsonObject;
        var query = QueryOf(uri);

        switch (type)
        {
            case "vless":
                AppendLine(sb, "uuid", Str(o, "uuid"));
                var flow = Str(o, "flow");
                if (!string.IsNullOrEmpty(flow)) AppendLine(sb, "flow", flow);
                AppendTls(sb, tls, tlsEnabled, query, "servername");
                AppendTransport(sb, transport);
                sb.Append("    udp: true\n");
                break;
            case "vmess":
                AppendLine(sb, "uuid", Str(o, "uuid"));
                sb.Append("    alterId: ").Append(Int(o, "alter_id")).Append('\n');
                AppendLine(sb, "cipher", Str(o, "security") ?? "auto");
                AppendTls(sb, tls, tlsEnabled, query, "servername");
                AppendTransport(sb, transport);
                sb.Append("    udp: true\n");
                break;
            case "trojan":
                AppendLine(sb, "password", Str(o, "password"));
                AppendTls(sb, tls, true, query, "sni");
                AppendTransport(sb, transport);
                sb.Append("    udp: true\n");
                break;
            case "shadowsocks":
                AppendLine(sb, "cipher", Str(o, "method"));
                AppendLine(sb, "password", Str(o, "password"));
                sb.Append("    udp: true\n");
                break;
            case "hysteria2":
            case "anytls":
                AppendLine(sb, "password", Str(o, "password"));
                AppendTls(sb, tls, true, query, "sni");
                break;
            case "tuic":
                AppendLine(sb, "uuid", Str(o, "uuid"));
                AppendLine(sb, "password", Str(o, "password"));
                AppendTls(sb, tls, true, query, "sni");
                sb.Append("    udp: true\n");
                break;
        }
    }

    private static void AppendTls(StringBuilder sb, JsonObject? tls, bool enabled, Dictionary<string, string> query, string sniKey)
    {
        if (!enabled) return;
        sb.Append("    tls: true\n");
        var sni = tls is null ? null : Str(tls, "server_name");
        if (!string.IsNullOrEmpty(sni)) AppendLine(sb, sniKey, sni);
        if (tls is not null && Bool(tls, "insecure")) sb.Append("    skip-cert-verify: true\n");
        var fp = tls?["utls"] is JsonObject utls ? Str(utls, "fingerprint") : null;
        if (!string.IsNullOrEmpty(fp)) AppendLine(sb, "client-fingerprint", fp);
        if (query.TryGetValue("pbk", out var pbk) && !string.IsNullOrWhiteSpace(pbk))
        {
            sb.Append("    reality-opts:\n");
            AppendLine(sb, "public-key", pbk, "      ");
            if (query.TryGetValue("sid", out var sid) && !string.IsNullOrEmpty(sid))
                AppendLine(sb, "short-id", sid, "      ");
        }
    }

    private static void AppendTransport(StringBuilder sb, JsonObject? transport)
    {
        if (transport is null) return;
        var type = Str(transport, "type");
        if (string.IsNullOrEmpty(type) || type == "tcp") return;
        sb.Append("    network: ").Append(type).Append('\n');
        if (type == "ws")
        {
            sb.Append("    ws-opts:\n");
            var path = Str(transport, "path");
            if (!string.IsNullOrEmpty(path)) AppendLine(sb, "path", path, "      ");
            if (transport["headers"] is JsonObject headers && headers["Host"] is JsonValue hv &&
                hv.TryGetValue<string>(out var host))
            {
                sb.Append("      headers:\n");
                AppendLine(sb, "Host", host, "        ");
            }
        }
        else if (type == "grpc")
        {
            var svc = Str(transport, "service_name");
            if (!string.IsNullOrEmpty(svc))
            {
                sb.Append("    grpc-opts:\n");
                AppendLine(sb, "grpc-service-name", svc, "      ");
            }
        }
    }

    private static void AppendLine(StringBuilder sb, string key, string? value, string indent = "    ")
    {
        if (value is null) return;
        sb.Append(indent).Append(key).Append(": ").Append(Quote(value)).Append('\n');
    }

    private static string Quote(string value) => JsonSerializer.Serialize(value);

    private static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static int Int(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;

    private static bool Bool(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static Dictionary<string, string> QueryOf(string uri)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return result;
        foreach (var part in u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = part.IndexOf('=');
            var key = Uri.UnescapeDataString(idx >= 0 ? part[..idx] : part);
            var value = idx >= 0 ? Uri.UnescapeDataString(part[(idx + 1)..]) : "";
            if (!string.IsNullOrEmpty(key)) result[key] = value;
        }
        return result;
    }
}
