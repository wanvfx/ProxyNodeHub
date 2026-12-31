using System.Text.Json;
using ProxyNodeHub;

public static class SingBoxChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static Task RunAsync()
    {
        const string fixture = """
            {
              "outbounds": [
                {"type":"selector","tag":"proxy"},
                {
                  "type":"vless","tag":"node-a","server":"example.com","server_port":443,
                  "uuid":"11111111-1111-1111-1111-111111111111",
                  "tls":{"enabled":true,"server_name":"cdn.example.com","insecure":false},
                  "transport":{"type":"ws","path":"/ws","headers":{"Host":"cdn.example.com"}},
                  "unknown_future_field":{"keep":true}
                },
                {
                  "type":"anytls","tag":"node-b","server":"example.org","server_port":8443,
                  "password":"secret","tls":{"enabled":true,"server_name":"example.org"}
                },
                {"type":"direct","tag":"direct"}
              ]
            }
            """;
        var nodes = SingBoxJsonAdapter.Parse(fixture);
        Check(nodes.Count == 2, "Control outbounds are excluded");
        var vless = nodes[0];
        Check(vless.Type == "vless" && vless.Server == "example.com" && vless.Port == 443 &&
            vless.Tls && vless.Sni == "cdn.example.com" && vless.TransportType == "ws",
            "TLS, SNI and transport fields are normalized");
        Check(vless.AuthHash.Length == 64 && vless.TlsHash.Length == 64 &&
            vless.TransportHash.Length == 64 && vless.RawHash.Length == 64,
            "Authentication, TLS, transport and raw outbound hashes are retained");
        Check(nodes[1].Type == "anytls" && nodes[1].AuthHash != vless.AuthHash,
            "Protocol credentials contribute to normalized identity");
        Check(SingBoxJsonAdapter.Parse("{invalid") .Count == 0, "Malformed JSON fails closed");
        var changed = fixture.Replace("unknown_future_field", "changed_future_field", StringComparison.Ordinal);
        Check(SingBoxJsonAdapter.Parse(changed)[0].RawHash != vless.RawHash,
            "Unknown fields remain part of raw outbound identity");
        var tlsMatrix = """
            {"outbounds":[
              {"type":"vless","tag":"no-tls","server":"a.example","server_port":443,"uuid":"u1"},
              {"type":"vless","tag":"tls-true","server":"b.example","server_port":443,"uuid":"u2","tls":{"enabled":true}},
              {"type":"vless","tag":"tls-false","server":"c.example","server_port":443,"uuid":"u3","tls":{"enabled":false}}
            ]}
            """;
        var tlsNodes = SingBoxJsonAdapter.Parse(tlsMatrix);
        Check(tlsNodes.Count == 3 && !tlsNodes[0].Tls && tlsNodes[1].Tls && !tlsNodes[2].Tls,
            "TLS is enabled only when tls.enabled is explicitly true");
        Console.WriteLine("sing-box normalized adapter checks passed.");
        return Task.CompletedTask;
    }
}
