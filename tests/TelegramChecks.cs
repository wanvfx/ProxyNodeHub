using System.Net;
using ProxyNodeHub;

public static class TelegramChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static async Task RunAsync()
    {
        const string html = """
            <html><body>
            vless://11111111-1111-1111-1111-111111111111@example.com:443?security=tls#one
            trojan://password@example.org:443#two
            vless://11111111-1111-1111-1111-111111111111@example.com:443?security=tls#duplicate
            <a href="https://sub.example/sub.txt">sub</a>
            </body></html>
            """;
        var requests = 0;
        using var client = new TelegramSourceClient(new StubHandler((_, _) =>
        {
            requests++;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html) };
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"fixture-v1\"");
            return Task.FromResult(response);
        }));
        var first = await client.FetchAsync(["fixture_channel"], CancellationToken.None);
        Check(first.Nodes.Count == 2 && first.Errors.Count == 0, "Telegram nodes are parsed and deduplicated");
        Check(first.Links.Count == 1 && first.Links[0] == "https://sub.example/sub.txt",
            "Telegram channel links are extracted as subscription candidates");
        var second = await client.FetchAsync(["fixture_channel"], CancellationToken.None);
        Check(second.Nodes.Count == 2 && requests == 1, "Telegram cache avoids repeated channel requests");

        using var redirect = new TelegramSourceClient(new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("http://127.0.0.1/private");
            return Task.FromResult(response);
        }));
        var blocked = await redirect.FetchAsync(["fixture_channel"], CancellationToken.None);
        Check(blocked.Nodes.Count == 0 && blocked.Errors.Count == 1, "Telegram redirects are not followed");

        using var invalid = new TelegramSourceClient(new StubHandler((_, _) => throw new Exception("No request expected")));
        var rejected = false;
        try { await invalid.FetchAsync(["bad/channel"], CancellationToken.None); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "Telegram channel names are validated before network access");

        // 缓存容量上限：抓取超过 64 个频道后只保留最近 64 个
        var previousPace = TelegramSourceClient.PaceMilliseconds;
        TelegramSourceClient.PaceMilliseconds = 0;
        try
        {
            using var many = new TelegramSourceClient(new StubHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html) })));
            var names = Enumerable.Range(0, 70).Select(i => $"fixture_ch_{i}").ToArray();
            await many.FetchAsync(names[..32], CancellationToken.None);
            await many.FetchAsync(names[32..64], CancellationToken.None);
            await many.FetchAsync(names[64..], CancellationToken.None);
            Check(many.CacheCount <= 64 && many.CacheCount > 0, "Telegram cache is bounded to recent channels");
        }
        finally { TelegramSourceClient.PaceMilliseconds = previousPace; }

        // 增量游标：最大消息 id 未变化时复用缓存，不重新解析
        var previousWindow = TelegramSourceClient.FreshCacheWindow;
        try
        {
            var calls = 0;
            const string html1 = "<html><div data-post=\"fixture_channel/101\">vless://11111111-1111-1111-1111-111111111111@example.com:443?security=tls#one trojan://password@example.org:443#two</div></html>";
            const string html2 = "<html><div data-post=\"fixture_channel/101\">vless://22222222-2222-2222-2222-222222222222@example.com:443?security=tls#three</div></html>";
            using var cursorClient = new TelegramSourceClient(new StubHandler((_, _) =>
            {
                calls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(calls == 1 ? html1 : html2) });
            }));
            TelegramSourceClient.PaceMilliseconds = 0;
            TelegramSourceClient.FreshCacheWindow = TimeSpan.Zero;
            var c1 = await cursorClient.FetchAsync(["fixture_channel"], CancellationToken.None);
            Check(c1.Nodes.Count == 2, "Cursor: first fetch parses nodes");
            var c2 = await cursorClient.FetchAsync(["fixture_channel"], CancellationToken.None);
            Check(calls == 2 && c2.Nodes.Count == 2 && c2.Nodes.Any(n => n.Contains("11111111", StringComparison.Ordinal)),
                "Cursor: unchanged max message id reuses cached parse");
            Check(TelegramSourceClient.ParseMaxMessageId(html1) == 101 &&
                TelegramSourceClient.ParseMaxMessageId("<html></html>") == 0,
                "Cursor: ParseMaxMessageId extracts the largest message id");
        }
        finally
        {
            TelegramSourceClient.FreshCacheWindow = previousWindow;
            TelegramSourceClient.PaceMilliseconds = previousPace;
        }
        Console.WriteLine("Telegram connector checks passed.");
    }
}
