using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;

namespace ProxyNodeHub;

/// <summary>
/// 把节点 URI 列表转换为 sing-box 客户端可用的 outbounds JSON。
/// 支持 vless / vmess / trojan / ss / hysteria2 / anytls / tuic；无法解析的条目跳过。
/// </summary>
public static class SingBoxJsonWriter
{
    public static string Build(IEnumerable<string> uris)
    {
        var outbounds = new JsonArray();
        foreach (var uri in uris)
        {
            var obj = BuildOutbound(uri);
            if (obj != null) outbounds.Add(obj);
        }
        var root = new JsonObject { ["outbounds"] = outbounds };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static JsonObject? BuildOutbound(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return null;
        uri = uri.Trim();
        try
        {
            if (uri.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase))
                return BuildVmess(uri[8..]);
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || string.IsNullOrWhiteSpace(u.Host)) return null;
            var scheme = u.Scheme.ToLowerInvariant();
            var port = u.IsDefaultPort ? 443 : u.Port;
            if (port is < 1 or > 65535) return null;
            var name = Uri.UnescapeDataString(u.Fragment.TrimStart('#'));
            var tag = string.IsNullOrWhiteSpace(name) ? $"{scheme}-{u.Host}:{port}" : name;
            var query = ParseQuery(u.Query);
            var tls = query.TryGetValue("security", out var sec) ? sec : null;
            var sni = query.TryGetValue("sni", out var s) ? s : (query.TryGetValue("peer", out var p) ? p : u.Host);
            switch (scheme)
            {
                case "vless":
                    return new JsonObject
                    {
                        ["type"] = "vless",
                        ["tag"] = tag,
                        ["server"] = u.Host,
                        ["server_port"] = port,
                        ["uuid"] = Uri.UnescapeDataString(u.UserInfo),
                        ["flow"] = query.TryGetValue("flow", out var flow) ? flow : null,
                        ["tls"] = BuildTls(tls, sni, query),
                        ["transport"] = BuildTransport(query)
                    };
                case "trojan":
                    return new JsonObject
                    {
                        ["type"] = "trojan",
                        ["tag"] = tag,
                        ["server"] = u.Host,
                        ["server_port"] = port,
                        ["password"] = Uri.UnescapeDataString(u.UserInfo),
                        ["tls"] = BuildTls("tls", sni, query),
                        ["transport"] = BuildTransport(query)
                    };
                case "ss":
                    return BuildSs(u, tag, port);
                case "hysteria2":
                case "hy2":
                    return new JsonObject
                    {
                        ["type"] = "hysteria2",
                        ["tag"] = tag,
                        ["server"] = u.Host,
                        ["server_port"] = port,
                        ["password"] = Uri.UnescapeDataString(u.UserInfo),
                        ["tls"] = BuildTls("tls", sni, query)
                    };
                case "anytls":
                    return new JsonObject
                    {
                        ["type"] = "anytls",
                        ["tag"] = tag,
                        ["server"] = u.Host,
                        ["server_port"] = port,
                        ["password"] = Uri.UnescapeDataString(u.UserInfo),
                        ["tls"] = BuildTls("tls", sni, query)
                    };
                case "tuic":
                    var parts = Uri.UnescapeDataString(u.UserInfo).Split(':', 2);
                    return new JsonObject
                    {
                        ["type"] = "tuic",
                        ["tag"] = tag,
                        ["server"] = u.Host,
                        ["server_port"] = port,
                        ["uuid"] = parts[0],
                        ["password"] = parts.Length > 1 ? parts[1] : "",
                        ["tls"] = BuildTls("tls", sni, query)
                    };
                default:
                    return null;
            }
        }
        catch { return null; }
    }

    private static JsonObject? BuildVmess(string encoded)
    {
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(PadBase64(encoded)));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string? S(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var add = S("add");
        var portText = root.TryGetProperty("port", out var pv)
            ? (pv.ValueKind == JsonValueKind.Number ? pv.GetRawText() : pv.GetString()) : null;
        if (string.IsNullOrWhiteSpace(add) || !int.TryParse(portText, out var port) || port is < 1 or > 65535) return null;
        var name = S("ps");
        var obj = new JsonObject
        {
            ["type"] = "vmess",
            ["tag"] = string.IsNullOrWhiteSpace(name) ? $"vmess-{add}:{port}" : name,
            ["server"] = add,
            ["server_port"] = port,
            ["uuid"] = S("id") ?? "",
            ["alter_id"] = int.TryParse(S("aid"), out var aid) ? aid : 0,
            ["security"] = string.IsNullOrWhiteSpace(S("scy")) ? "auto" : S("scy")
        };
        var net = S("net");
        var tls = S("tls");
        if (!string.IsNullOrWhiteSpace(tls) && tls != "none")
            obj["tls"] = new JsonObject { ["enabled"] = true, ["server_name"] = string.IsNullOrWhiteSpace(S("sni")) ? add : S("sni") };
        if (!string.IsNullOrWhiteSpace(net) && net != "tcp")
        {
            var transport = new JsonObject { ["type"] = net };
            if (!string.IsNullOrWhiteSpace(S("path"))) transport["path"] = S("path");
            if (!string.IsNullOrWhiteSpace(S("host")))
                transport["headers"] = new JsonObject { ["Host"] = S("host") };
            obj["transport"] = transport;
        }
        return obj;
    }

    private static JsonObject? BuildSs(Uri u, string tag, int port)
    {
        var userInfo = Uri.UnescapeDataString(u.UserInfo);
        string method, password;
        if (userInfo.Contains(':'))
        {
            var idx = userInfo.IndexOf(':');
            method = userInfo[..idx];
            password = userInfo[(idx + 1)..];
        }
        else
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(PadBase64(userInfo)));
            var idx = decoded.IndexOf(':');
            if (idx < 0) return null;
            method = decoded[..idx];
            password = decoded[(idx + 1)..];
        }
        if (string.IsNullOrWhiteSpace(method)) return null;
        return new JsonObject
        {
            ["type"] = "shadowsocks",
            ["tag"] = tag,
            ["server"] = u.Host,
            ["server_port"] = port,
            ["method"] = method,
            ["password"] = password
        };
    }

    private static JsonObject BuildTls(string? security, string? sni, Dictionary<string, string> query)
    {
        var enabled = !string.IsNullOrEmpty(security) && security != "none";
        var tls = new JsonObject
        {
            ["enabled"] = enabled,
            ["server_name"] = string.IsNullOrWhiteSpace(sni) ? null : sni
        };
        if (enabled && query.TryGetValue("allowInsecure", out var insecure) && insecure == "1")
            tls["insecure"] = true;
        if (enabled && query.TryGetValue("fp", out var fp) && !string.IsNullOrWhiteSpace(fp))
            tls["utls"] = new JsonObject { ["enabled"] = true, ["fingerprint"] = fp };
        return tls;
    }

    private static JsonObject? BuildTransport(Dictionary<string, string> query)
    {
        if (!query.TryGetValue("type", out var type) || string.IsNullOrWhiteSpace(type) || type == "tcp") return null;
        var transport = new JsonObject { ["type"] = type };
        if (query.TryGetValue("path", out var path) && !string.IsNullOrWhiteSpace(path)) transport["path"] = path;
        if (query.TryGetValue("host", out var host) && !string.IsNullOrWhiteSpace(host))
            transport["headers"] = new JsonObject { ["Host"] = host };
        if (type == "grpc" && query.TryGetValue("serviceName", out var service) && !string.IsNullOrWhiteSpace(service))
            transport["service_name"] = service;
        return transport;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = part.IndexOf('=');
            var key = Uri.UnescapeDataString(idx >= 0 ? part[..idx] : part);
            var value = idx >= 0 ? Uri.UnescapeDataString(part[(idx + 1)..]) : "";
            if (!string.IsNullOrEmpty(key)) result[key] = value;
        }
        return result;
    }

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
}
