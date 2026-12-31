using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ProxyNodeHub;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static async Task<T> ThrowsAsync<T>(Func<Task> action, string message) where T : Exception
{
    try { await action(); }
    catch (T ex) { return ex; }
    throw new Exception(message);
}

static Task<HttpResponseMessage> Reply(string body, HttpStatusCode status = HttpStatusCode.OK) =>
    Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });

const string node = "vless://fixture@example.com:443?security=tls#fixture";
Check(NodeParser.CountNodes(node) == 1, "URI node count");
{
    var upperVmess = "VMESS://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(
        "{\"v\":\"2\",\"ps\":\"upper\",\"add\":\"example.com\",\"port\":\"443\",\"id\":\"11111111-1111-1111-1111-111111111111\"}"));
    var upperLines = NodeParser.SplitNodeLines("VMESS://abcd\nVLESS://fixture@example.com:443#x");
    Check(upperLines.Count == 2 && upperLines[0].StartsWith("VMESS://", StringComparison.Ordinal) &&
        upperLines[1].StartsWith("VLESS://", StringComparison.Ordinal),
        "NodeParser accepts uppercase protocol prefixes");
    Check(NodeParser.GetDedupKey(upperVmess) == "example.com:443",
        "NodeParser dedup key handles uppercase vmess prefix");
    Check(NodeParser.CountNodes("SS://fixture@example.com:443") == 1,
        "NodeParser counts uppercase ss node");
    {
        var vmessJson = "{\"v\":\"2\",\"ps\":\"pad\",\"add\":\"example.com\",\"port\":\"443\",\"id\":\"11111111-1111-1111-1111-111111111111\"}";
        var padded = Convert.ToBase64String(Encoding.UTF8.GetBytes(vmessJson));
        var unpadded = padded.TrimEnd('=');
        Check(padded.EndsWith("==", StringComparison.Ordinal) && unpadded.Length % 4 == 2,
            "fixture vmess base64 is padded and can be stripped");
        Check(NodeFingerprint.Create("vmess://" + unpadded) == NodeFingerprint.Create("vmess://" + padded) &&
            NodeFingerprint.Create("vmess://" + unpadded) != null,
            "Unpadded vmess base64 yields the same fingerprint as the padded form");
    }
    {
        var libDir = Path.Combine(Path.GetTempPath(), "pnh-corrupt-feature-lib-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(libDir);
        File.WriteAllText(Path.Combine(libDir, "features.json"), "{not valid json");
        var corruptLib = new FeatureLibrary(libDir);
        Check(corruptLib.Get("any/repo") is null && corruptLib.GetReliableRepos().Count == 0,
            "Corrupt feature library falls back to an empty library");
    }
    {
        var knownPath = Path.Combine(AppContext.BaseDirectory, "known_repos.json");
        var backup = File.Exists(knownPath) ? File.ReadAllText(knownPath) : null;
        try
        {
            File.WriteAllText(knownPath, "{broken");
            KnownRepoLoader.Reload();
            Check(KnownRepoLoader.GetKnownLinks("any/repo").Count == 0,
                "Corrupt known repository config falls back to an empty mapping");
        }
        finally
        {
            if (backup is null) File.Delete(knownPath); else File.WriteAllText(knownPath, backup);
            KnownRepoLoader.Reload();
        }
    }
}
Check(ProductInfo.UserAgent == "ProxyNodeHub/" + ProductInfo.Version &&
    ProductInfo.Version != "0.0.0" &&
    ProductInfo.UserAgent == "ProxyNodeHub/" + typeof(GitHubService).Assembly
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0],
    "Product User-Agent follows the single assembly version source");
{
    string? apiUa = null;
    using var uaGitHub = new GitHubService(apiHandler: new StubHandler((request, _) =>
    {
        apiUa = request.Headers.UserAgent.ToString();
        return Reply("{\"items\":[]}");
    }), rawHandler: new StubHandler((_, _) => throw new Exception("Unexpected raw request")));
    await uaGitHub.SearchReposAsync("fixture", 1);
    Check(apiUa == ProductInfo.UserAgent, "GitHubService sends the product User-Agent");
}
{
    string? telegramUa = null;
    using var telegram = new TelegramSourceClient(new StubHandler((request, _) =>
    {
        telegramUa = request.Headers.UserAgent.ToString();
        return Reply("<html><body>vless://11111111-1111-1111-1111-111111111111@example.com:443#one</body></html>");
    }));
    await telegram.FetchAsync(["fixture_channel"]);
    Check(telegramUa == ProductInfo.UserAgent, "TelegramSourceClient sends the product User-Agent");
}
Check(NodeParser.CountNodes(Convert.ToBase64String(Encoding.UTF8.GetBytes(node))) == 1, "Base64 node count");
Check(NodeParser.CountNodes("proxies:\nproxy-groups:\n  - name: Auto\n    type: select\n    proxies: [DIRECT]") == 0,
    "Empty Clash template must not count proxy groups as nodes");
    Check(NodeParser.CountNodes("proxies:\n  - name: fixture\n    type: ss\n    server: example.com\n    port: 443") == 1, "Clash count");
    Check(NodeParser.CountNodes("""
        {"outbounds":[
          {"type":"selector","tag":"proxy"},
          {"type":"vless","tag":"node-a","server":"example.com","server_port":443},
          {"type":"anytls","tag":"node-b","server":"example.org","server_port":8443},
          {"type":"direct","tag":"direct"}
        ]}
        """) == 2, "sing-box counts real proxy outbounds and excludes control types");
    Check(NodeParser.CountNodes("anytls://password@example.com:443#node") == 1 &&
        NodeParser.GetDedupKey("anytls://password@example.com:443#node") == "example.com:443",
        "anytls URI recognition and dedup");
foreach (var invalidYaml in new[]
{
    "# proxies: are supplied by another file\nproxy-groups:\n  - name: Auto",
    "proxies: []\nproxy-groups:\n  - name: Auto",
    "proxies:\n  - name: template-only",
    "proxies:\n  - name: fixture\n    type: ss\n    server: example.com\n    port: 0",
    "proxies:\n  - name: fixture\n    type: ss\n    server: example.com\n    port: 65536",
    "proxies:\n  - name: fixture\n    type: ss\n    server: example.com\n    port: 443\ninvalid: [",
    "proxies: []\nproxies:\n  - name: fixture",
    "nested:\n  proxies:\n  - name: fixture\n    type: ss\n    server: example.com\n    port: 443"
}) Check(NodeParser.CountNodes(invalidYaml) == 0, "Invalid or non-node YAML must not be published");
Check(NodeParser.CountNodes("proxies: [{type: ss, server: example.com, port: 443, name: fixture}]\nproxy-groups: [{name: Auto}]") == 1,
    "Flow-style nodes count independently of key order and proxy groups");
Check(NodeParser.CountNodes("proxies:\n- {name: first, type: ss, server: example.com, port: 443}\n- {name: second, type: trojan, server: example.org, port: 8443}") == 2,
    "Unindented YAML sequences remain supported");
Check(NodeParser.CountNodes("defaults: &node {name: fixture, type: ss, server: example.com, port: 443}\nproxies: [*node]") == 1,
    "YAML node aliases remain supported");
Check(NodeParser.CountNodes("{\"proxies\":[{\"name\":\"fixture\",\"type\":\"ss\",\"server\":\"example.com\",\"port\":443}]}") == 1,
    "Clash JSON uses the same structured node validation");
foreach (var control in new[] { '\0', '\u0001', '\u007f', '\u009f' })
    Check(NodeParser.CountNodes($"proxies: [{{name: \"fixture{control}\", type: ss, server: example.com, port: 443}}]") == 0,
        "Raw control characters rejected by subs-check must not pass discovery");
Check(NodeParser.CountNodes("proxies: [{name: \"节点 🧪\", type: ss, server: example.com, port: 443}]\r\n") == 1,
    "Valid Unicode names and line endings remain supported");
    Check(NodeParser.CountNodes("invalid") == 0, "Invalid subscription");
    var inlineReadme = """
        ![badge](https://raw.githubusercontent.com/fixture/inline/main/images/a.png)
        vless://11111111-1111-1111-1111-111111111111@example.com:443?security=tls#one
        trojan://fixture@example.org:443#two
        ```text
        anytls://password@example.net:443#three
        ```
        ```text
        dmxlc3M6Ly8yMjIyMjIyMi0yMjIyLTIyMjItMjIyMi0yMjIyMjIyMjIyMjJAZXhhbXBsZS5lZHU6NDQzI2ZvdXI=
        ```
        """;
    Check(SubscriptionFinder.CountInlineNodes(inlineReadme) == 4,
        "README inline URI and Base64 nodes are counted without fetching arbitrary links");
var merged = NodeParser.MergeNodes([node, node]);
Check(merged.total == 2 && merged.unique == 1, "Existing merge semantics");
var reordered = "vless://fixture@EXAMPLE.com:443?security=tls&sni=cdn.example.com#other";
var canonical = "vless://fixture@example.com:443?sni=cdn.example.com&security=tls#canonical";
Check(NodeFingerprint.Create(reordered) == NodeFingerprint.Create(canonical) &&
    NodeFingerprint.Create(canonical)!.StartsWith($"v{NodeFingerprint.Version}:", StringComparison.Ordinal),
    "Fingerprint normalizes host, fragment and query order");
Check(NodeFingerprint.Create("vless://other@example.com:443?sni=cdn.example.com&security=tls") != NodeFingerprint.Create(canonical),
    "Fingerprint preserves credential identity");
var firstSeen = DateTimeOffset.UtcNow.AddMinutes(-2);
var lastSeen = firstSeen.AddMinutes(1);
var sourced = NodeParser.MergeWithSources([("fixture/a", canonical, firstSeen), ("fixture/b", reordered, lastSeen)]);
var metadata = sourced.sources.Values.Single();
Check(sourced.unique == 1 && metadata.Sources.SequenceEqual(["fixture/a", "fixture/b"]) &&
    metadata.FirstSeenAt == firstSeen && metadata.LastSeenAt == lastSeen,
    "Merged nodes retain all sources and first/last seen timestamps");
var repo = new RepoInfo { FullName = "fixture/repo", Stars = 42,
    Links = [new() { NodeCount = 10, IsAnalyzed = true }] };
Check(GitHubAnalyzer.BestNodeCount(repo) == 10, "Best validated count");
Check(GitHubAnalyzer.CalculateScore(repo) is >= 0 and <= 100, "Score range");
Check(!SubscriptionFinder.IsCandidateNodeFile("README.md"), "Ignore documentation");
Check(SubscriptionFinder.IsCandidateNodeFile("output/clash.yaml"), "Candidate file");
var json = JsonSerializer.Serialize(repo, new JsonSerializerOptions { IncludeFields = true });
Check(json.Contains("fixture/repo"), "Shared model fields");

var root = Directory.CreateTempSubdirectory("proxynodehub-tests-").FullName;
try
{
    var directory = Path.Combine(root, "features");
    var library = new FeatureLibrary(directory);
    var stamp = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    var feature = new RepoFeature { FullName = "fixture/learned", Category = RepoCategory.LinkAggregator,
        KnownSubPaths = ["output/custom.txt"], TotalNodes = 2, LastAnalyzed = stamp,
        AnalysisCount = 4, IsReliable = true };
    library.Save(feature);
    feature.KnownSubPaths.Clear();
    var copy = library.Get(feature.FullName)!;
    copy.KnownSubPaths.Clear();
    Check(library.Get(feature.FullName)!.KnownSubPaths.Count == 1, "Feature ownership on save/get");
    await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Task.Run(() => library.Save(new RepoFeature
    {
        FullName = $"fixture/parallel-{i}", KnownSubPaths = ["sub"], TotalNodes = i + 1, IsReliable = true
    }))));
    var reloaded = new FeatureLibrary(directory);
    Check(reloaded.GetReliableRepos().Count == 25, "Concurrent saves survive reload");
    for (var i = 0; i < 24; i++)
        Check(reloaded.Get($"fixture/parallel-{i}")!.TotalNodes == i + 1, "No lost concurrent writes");
    var stored = reloaded.Get(feature.FullName)!;
    Check(stored.FullName == feature.FullName && stored.Category == RepoCategory.LinkAggregator &&
        stored.KnownSubPaths.SequenceEqual(["output/custom.txt"]) && stored.TotalNodes == 2 &&
        stored.LastAnalyzed == stamp && stored.AnalysisCount == 4 && stored.IsReliable, "All feature fields persist");
    var separate = new FeatureLibrary(Path.Combine(root, "separate"));
    Check(separate.Get(feature.FullName) == null, "Feature directories are isolated");
    separate.Save(new RepoFeature { FullName = feature.FullName, TotalNodes = 99 });
    Check(library.Get(feature.FullName)!.TotalNodes == 2, "Separate stores do not share mutable state");
    var file = Path.Combine(directory, "features.json");
    var before = File.ReadAllBytes(file);
    Directory.CreateDirectory(file + ".tmp"); // Force a real write failure, including when tests run as root.
    foreach (var name in new[] { feature.FullName, "fixture/not-published" })
    {
        var failed = false;
        try { library.Save(new RepoFeature { FullName = name, TotalNodes = 999 }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
        Check(failed, "Storage failure must be observable");
    }
    Check(library.Get(feature.FullName)!.TotalNodes == 2 && library.Get("fixture/not-published") == null,
        "Failed writes must not publish in memory");
    Check(File.ReadAllBytes(file).SequenceEqual(before), "Failed writes preserve durable data");
    Directory.Delete(file + ".tmp");

    const string fixtureToken = "fixture-only-not-a-real-token";
    var rawRequests = new ConcurrentQueue<string>();
    using var github = new GitHubService(fixtureToken, true,
        new StubHandler((request, _) =>
        {
            Check(request.RequestUri!.Host == "api.github.com", "API destination");
            Check(request.Headers.Authorization?.ToString() == $"Bearer {fixtureToken}", "API receives token");
            var url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("/search/repositories?"))
                return Reply("{\"items\":[{\"full_name\":\"fixture/repo\",\"default_branch\":\"release/2026\"}]}");
            Check(url.Contains("/git/trees/release%2F2026?"), "Tree uses exact escaped default branch");
            return Reply("{\"tree\":[{\"type\":\"blob\",\"path\":\"output/node list.txt\"}]}");
        }),
        new StubHandler((request, _) =>
        {
            Check(request.Headers.Authorization == null, "Raw requests never receive API token");
            rawRequests.Enqueue(request.RequestUri!.AbsoluteUri);
            return request.RequestUri!.AbsolutePath.EndsWith("/missing") ? Reply("", HttpStatusCode.NotFound) : Reply(node);
        }));
    var found = GitHubAnalyzer.ToRepoInfo((await github.SearchReposAsync("fixture", 1)).Single());
    Check(found.Branch == "release/2026", "Repository metadata preserves default branch");
    Check((await github.GetFileTreeAsync(found.FullName, branch: found.Branch)).Single() == "output/node list.txt", "Tree data");
    Check(await github.GetRawFileAsync(found.FullName, "output/node list.txt", found.Branch) == node, "Raw download");
    Check(rawRequests.Single() == "https://raw.githubusercontent.com/fixture/repo/release%2F2026/output/node%20list.txt", "Published/raw branch agreement");
    Check(await github.GetRawFileAsync(found.FullName, "missing", "master") == null && rawRequests.Count == 2 &&
        github.FailedDownloads == 0, "Raw 404 is normal and must not try another branch");
    Check(KnownRepoLoader.GetKnownLinks("Pawdroid/Free-servers", "master").All(l => l.Url.Contains("/master/")) &&
        KnownRepoLoader.GetKnownLinks("Pawdroid/Free-servers", "master").Count > 0, "Known mappings use actual branch");
    foreach (var url in new[] { "http://raw.githubusercontent.com/a/b/main/sub", "https://192.168.1.100/sub",
        "https://127.0.0.1/sub", "https://[::1]/sub", "https://raw.githubusercontent.com.evil.invalid/sub",
        "https://raw.githubusercontent.com@127.0.0.1/sub", "https://user@raw.githubusercontent.com/a/b/main/sub",
        "https://raw.githubusercontent.com:444/a/b/main/sub", "https://raw.githubusercontent.com/a/b/main/sub?secret=x" })
    {
        Check(!GitHubService.IsAllowedSubscription(url), "Reject non-public source boundary");
        await ThrowsAsync<InvalidDataException>(() => github.GetUrlAsync(url), "Rejected source must not be fetched");
    }
    Check(rawRequests.Count == 2 && GitHubService.IsAllowedSubscription("https://nodes.udptoos.com/subscriptions/base64.txt"),
        "Blocked URLs never reach HTTP and supported external source remains allowed");
    const string gist = "https://gist.githubusercontent.com/fixture/abcdef123456/raw/main/sub.txt";
    const string jsdelivr = "https://cdn.jsdelivr.net/gh/fixture/repo@main/sub.txt";
    const string gitlab = "https://gitlab.com/fixture/repo/-/raw/main/sub.txt";
    const string codeberg = "https://codeberg.org/fixture/repo/raw/branch/main/sub.txt";
    Check(!GitHubService.IsAllowedSubscription(gist) && !GitHubService.IsAllowedSubscription(jsdelivr) &&
        !GitHubService.IsAllowedSubscription(gitlab) && !GitHubService.IsAllowedSubscription(codeberg),
        "External sources are disabled by default");
    Check(GitHubService.IsAllowedSubscription(gist, new ExternalSourceOptions(AllowGist: true)) &&
        GitHubService.IsAllowedSubscription(jsdelivr, new ExternalSourceOptions(AllowJsDelivr: true)) &&
        GitHubService.IsAllowedSubscription(gitlab, new ExternalSourceOptions(AllowGitLab: true)) &&
        GitHubService.IsAllowedSubscription(codeberg, new ExternalSourceOptions(AllowCodeberg: true)),
        "Explicit external source options allow precise raw paths");
    Check(!GitHubService.IsAllowedSubscription(gist + "?secret=x", new ExternalSourceOptions(AllowGist: true)) &&
        !GitHubService.IsAllowedSubscription("https://cdn.jsdelivr.net/gh/fixture/repo@main/../../private",
            new ExternalSourceOptions(AllowJsDelivr: true)) &&
        !GitHubService.IsAllowedSubscription("https://gitlab.com/fixture/repo/-/raw/main/../../private",
            new ExternalSourceOptions(AllowGitLab: true)) &&
        !GitHubService.IsAllowedSubscription("https://codeberg.org/fixture/repo/raw/branch/main/../../private",
            new ExternalSourceOptions(AllowCodeberg: true)),
        "External source validation rejects query strings and traversal paths");
    var externalRequests = 0;
    using var external = new GitHubService(restrictPublicSources: true,
        apiHandler: new StubHandler((_, _) => throw new Exception("No API request expected")),
        rawHandler: new StubHandler((_, _) =>
        {
            externalRequests++;
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("http://127.0.0.1/private");
            return Task.FromResult(response);
        }), externalSources: new ExternalSourceOptions(AllowGist: true));
    Check(await external.GetUrlAsync(gist) == null && externalRequests == 1,
        "External source redirects are never followed");
    externalRequests = 0;
    using var externalAll = new GitHubService(restrictPublicSources: true,
        apiHandler: new StubHandler((_, _) => throw new Exception("No API request expected")),
        rawHandler: new StubHandler((_, _) =>
        {
            externalRequests++;
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("http://127.0.0.1/private");
            return Task.FromResult(response);
        }), externalSources: new ExternalSourceOptions(true, true, true, true));
    Check(await externalAll.GetUrlAsync(gitlab) == null && await externalAll.GetUrlAsync(codeberg) == null &&
        externalRequests == 2, "GitLab and Codeberg redirects are never followed");
    using var readmeExternal = new GitHubService(restrictPublicSources: true,
        apiHandler: new StubHandler((_, _) => throw new Exception("No API request expected")),
        rawHandler: new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(node) })), externalSources: new ExternalSourceOptions(true, true, true, true));
    var externalLinks = await SubscriptionFinder.ParseReadmeLinks(readmeExternal,
        $"README with public nodes\n{gist}\n{jsdelivr}\n{gitlab}\n{codeberg}\n", default);
    Check(externalLinks.Count == 4 && externalLinks.Any(l => l.Url == gist) && externalLinks.Any(l => l.Url == jsdelivr) &&
        externalLinks.Any(l => l.Url == gitlab) && externalLinks.Any(l => l.Url == codeberg),
        "README parsing discovers all enabled external raw sources");
    Check(externalLinks.All(l => !string.IsNullOrEmpty(l.Name) && l.Type == "Base64") &&
        externalLinks.Single(l => l.Url == codeberg).Name == "sub.txt",
        "External README links keep their path name and detected type (Codeberg capture group aligned)");
    var cacheHits = 0;
    using var cached = new GitHubService(restrictPublicSources: true,
        apiHandler: new StubHandler((_, _) => throw new Exception("No API request expected")),
        rawHandler: new StubHandler((request, _) =>
        {
            cacheHits++;
            if (request.Headers.IfNoneMatch.Count > 0)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(node) };
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"fixture-v1\"");
            return Task.FromResult(response);
        }));
    var cacheUrl = "https://raw.githubusercontent.com/fixture/cache/main/sub";
    var previousCacheTtl = GitHubService.DownloadCacheTtl;
    try
    {
        Check(await cached.GetUrlAsync(cacheUrl) == node && await cached.GetUrlAsync(cacheUrl) == node && cacheHits == 1,
            "Fresh subscription cache avoids a duplicate download");
        GitHubService.DownloadCacheTtl = TimeSpan.Zero;
        Check(await cached.GetUrlAsync(cacheUrl) == node && cacheHits == 2,
            "Expired cache revalidates with If-None-Match");
    }
    finally { GitHubService.DownloadCacheTtl = previousCacheTtl; }
    {
        var evictCalls = 0;
        using var many = new GitHubService(restrictPublicSources: true,
            apiHandler: new StubHandler((_, _) => throw new Exception("No API request expected")),
            rawHandler: new StubHandler((_, _) =>
            {
                Interlocked.Increment(ref evictCalls);
                return Reply(node);
            }));
        var urls = Enumerable.Range(0, 300)
            .Select(i => $"https://raw.githubusercontent.com/fixture/cache{i}/main/sub.txt").ToArray();
        foreach (var u in urls) await many.GetUrlAsync(u);
        var afterFill = evictCalls;
        Check(await many.GetUrlAsync(urls[^1]) == node && evictCalls == afterFill,
            "Cache eviction keeps the most recent entries instead of clearing the whole cache");
        Check(await many.GetUrlAsync(urls[0]) == node && evictCalls == afterFill + 1,
            "Cache eviction drops the oldest entries");
    }
    foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
    {
        using var denied = new GitHubService(apiHandler: new StubHandler((_, _) => Reply("{}", status)),
            rawHandler: new StubHandler((_, _) => throw new Exception("Unexpected raw request")));
        foreach (var call in new Func<Task>[] { () => denied.SearchReposAsync("fixture", 1),
            () => denied.GetRecentCommitsAsync("fixture/repo"), () => denied.GetFileTreeAsync("fixture/repo") })
            Check((await ThrowsAsync<HttpRequestException>(call, "API denial must not become empty results")).StatusCode == status,
                "API error retains HTTP status");
    }

    var nodes = node + "\n" + "trojan://fixture@example.org:443#fixture";
    using var learned = new GitHubService(restrictPublicSources: true,
        apiHandler: new StubHandler((_, _) => throw new Exception("L1 must avoid API requests")),
        rawHandler: new StubHandler((request, _) =>
        {
            Check(request.RequestUri!.AbsoluteUri == "https://raw.githubusercontent.com/fixture/learned/stable/output/custom.txt", "L1 path and branch");
            return Reply(nodes);
        }));
    var links = await SubscriptionFinder.FindLinksAsync(learned, feature.FullName, branch: "stable", library: library);
    Check(links.Count == 1 && links[0].Name == "output/custom.txt" && links[0].Url.Contains("/stable/") &&
        links[0].IsAnalyzed && links[0].IsValid && links[0].NodeCount == 2 &&
        new FeatureLibrary(directory).Get(feature.FullName)!.AnalysisCount == 5, "L1 discovery and persisted learning");

    const string readmeUrl = "https://raw.githubusercontent.com/elsewhere/nodepool/stable/deep/clash.yaml";
    using var readme = new GitHubService(restrictPublicSources: true,
        apiHandler: new StubHandler((request, _) => Reply(request.RequestUri!.AbsolutePath.EndsWith("/commits")
            ? "[]" : "{\"tree\":[]}")),
        rawHandler: new StubHandler((request, _) =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url.EndsWith("/README.md")) return Reply($"Subscription documentation: [download]({readmeUrl})");
            return url == readmeUrl ? Reply(nodes) : Reply("", HttpStatusCode.NotFound);
        }));
    var readmeStore = new FeatureLibrary(Path.Combine(root, "readme"));
    links = await SubscriptionFinder.FindLinksAsync(readme, "fixture/readme", branch: "stable", library: readmeStore);
    Check(links.Count == 1 && links[0].Name == "deep/clash.yaml" && links[0].Type == "Clash" &&
        links[0].Url == readmeUrl && links[0].NodeCount == 2 && links[0].IsValid && links[0].IsAnalyzed,
        "L5 README uses third capture group for path, type, and name");
    var noisyReadme = string.Concat(Enumerable.Range(1, 6)
        .Select(i => $"![badge](https://raw.githubusercontent.com/fixture/noisy/stable/images/{i}.png) ")) +
        $"[subscription](https://raw.githubusercontent.com/fixture/noisy/stable/sub.txt)";
    using var noisy = new GitHubService(restrictPublicSources: true,
        apiHandler: new StubHandler((request, _) => Reply(request.RequestUri!.AbsolutePath.EndsWith("/commits")
            ? "[]" : "{\"tree\":[]}")),
        rawHandler: new StubHandler((request, _) => request.RequestUri!.AbsoluteUri.EndsWith("/README.md")
            ? Reply(noisyReadme)
            : request.RequestUri!.AbsoluteUri.EndsWith("/sub.txt")
                ? Reply(nodes) : Reply("", HttpStatusCode.NotFound)));
    var noisyStore = new FeatureLibrary(Path.Combine(root, "noisy-readme"));
    var noisyLinks = await SubscriptionFinder.FindLinksAsync(noisy, "fixture/noisy", branch: "stable", library: noisyStore);
    Check(noisyLinks.Any(l => l.Url.EndsWith("/sub.txt") && l.NodeCount == 2),
        "Non-node README links do not consume the valid candidate budget");

    var analyzed = new RepoInfo { FullName = "fixture/readme", Branch = "stable" };
    var analysis = await DiscoveryEngine.AnalyzeAsync(readme, analyzed, default, library: readmeStore);
    Check(analysis.CommitsSucceeded && analysis.SubscriptionsSucceeded && analyzed.CommitsAnalyzed &&
        analyzed.TotalNodes == 2 && analyzed.Score == GitHubAnalyzer.CalculateScore(analyzed),
        "Both hosts share commit, subscription, node-count and score orchestration");
    Check(analyzed.SourceStatus == "valid" && analyzed.LastSourceSuccessAt is not null &&
        analyzed.SourceConsecutiveFailures == 0,
        "Shared analysis records valid source health for desktop and Web");
    using var emptyNodes = new GitHubService(restrictPublicSources: true,
        apiHandler: new StubHandler((request, _) => Reply(request.RequestUri!.AbsolutePath.EndsWith("/commits")
            ? "[]" : "{\"tree\":[]}")),
        rawHandler: new StubHandler((_, _) => Reply("this is not a subscription file, no proxy nodes here at all")));
    var emptyRepo = new RepoInfo { FullName = "Pawdroid/Free-servers", Branch = "main" };
    var emptyOutcome = await DiscoveryEngine.AnalyzeAsync(emptyNodes, emptyRepo, default);
    Check(emptyOutcome.CommitsSucceeded && emptyOutcome.SubscriptionsSucceeded &&
        emptyRepo.Links.Count > 0 && emptyRepo.Links.All(l => l.NodeCount <= 0) &&
        emptyRepo.SourceStatus == "invalid",
        "Source is invalid when links exist but none has a verified node");
    {
        var surv = new RepoInfo { FullName = "fixture/survival", Branch = "stable" };
        var survLib = new FeatureLibrary(Path.Combine(root, "survival-lib"));
        await DiscoveryEngine.AnalyzeAsync(readme, surv, default, library: survLib);
        Check(surv.SourceStatus == "valid" && surv.SourceChecks == 1 && surv.SourceValidChecks == 1 &&
            surv.SourceValidSince is not null && surv.SourceUptimeDays >= 0,
            "Valid analysis records source survival counters");
        var since = surv.SourceValidSince;
        await DiscoveryEngine.AnalyzeAsync(readme, surv, default, library: survLib);
        Check(surv.SourceChecks == 2 && surv.SourceValidChecks == 2 && surv.SourceValidSince == since &&
            Math.Abs(surv.SourceSurvivalRate - 1.0) < 0.001,
            "Repeated valid analysis keeps survival-since and full survival rate");
        await DiscoveryEngine.AnalyzeAsync(emptyNodes, surv, default, library: new FeatureLibrary(Path.Combine(root, "survival-invalid")));
        Check(surv.SourceStatus == "invalid" && surv.SourceChecks == 3 && surv.SourceValidChecks == 2 &&
            surv.SourceValidSince is null && surv.SourceUptimeDays == 0 &&
            Math.Abs(surv.SourceSurvivalRate - 2.0 / 3) < 0.001,
            "Invalid analysis clears valid-since and lowers survival rate");
    }
    {
        var sampleUris = new[]
        {
            "vless://11111111-1111-1111-1111-111111111111@vless.example:443?security=tls&sni=vless.example&type=ws&path=%2Fws#vless-node",
            "trojan://secret@trojan.example:443?security=tls&sni=trojan.example#trojan-node",
            "ss://YWVzLTI1Ni1nY206cGFzcw==@ss.example:8388#ss-node",
            "hysteria2://pw@hy2.example:443?sni=hy2.example#hy2-node",
            "not-a-node-uri"
        };
        var sbJson = SingBoxJsonWriter.Build(sampleUris);
        using var doc = JsonDocument.Parse(sbJson);
        var outbounds = doc.RootElement.GetProperty("outbounds");
        Check(outbounds.GetArrayLength() == 4, "sing-box writer skips invalid URIs");
        Check(outbounds[0].GetProperty("type").GetString() == "vless" &&
            outbounds[0].GetProperty("server").GetString() == "vless.example" &&
            outbounds[0].GetProperty("server_port").GetInt32() == 443 &&
            outbounds[0].GetProperty("uuid").GetString() == "11111111-1111-1111-1111-111111111111" &&
            outbounds[0].GetProperty("transport").GetProperty("type").GetString() == "ws" &&
            outbounds[0].GetProperty("tls").GetProperty("enabled").GetBoolean(),
            "sing-box writer emits vless with tls and ws transport");
        Check(outbounds[1].GetProperty("type").GetString() == "trojan" &&
            outbounds[1].GetProperty("password").GetString() == "secret",
            "sing-box writer emits trojan password");
        Check(outbounds[2].GetProperty("type").GetString() == "shadowsocks" &&
            outbounds[2].GetProperty("method").GetString() == "aes-256-gcm" &&
            outbounds[2].GetProperty("password").GetString() == "pass",
            "sing-box writer decodes shadowsocks base64 credentials");
        Check(outbounds[3].GetProperty("type").GetString() == "hysteria2" &&
            outbounds[3].GetProperty("password").GetString() == "pw",
            "sing-box writer emits hysteria2");
        var clashYaml = ClashYamlWriter.Build(sampleUris);
        Check(clashYaml.StartsWith("proxies:\n", StringComparison.Ordinal) &&
            clashYaml.Contains("name: \"vless-node\"") && clashYaml.Contains("type: vless") &&
            clashYaml.Contains("server: \"vless.example\"") && clashYaml.Contains("port: 443") &&
            clashYaml.Contains("uuid: \"11111111-1111-1111-1111-111111111111\"") &&
            clashYaml.Contains("network: ws") && clashYaml.Contains("path: \"/ws\"") &&
            clashYaml.Contains("tls: true") && clashYaml.Contains("servername: \"vless.example\""),
            "Clash YAML writer emits vless with tls and ws transport");
        Check(clashYaml.Contains("name: \"trojan-node\"") && clashYaml.Contains("type: trojan") &&
            clashYaml.Contains("password: \"secret\"") && clashYaml.Contains("sni: \"trojan.example\""),
            "Clash YAML writer emits trojan password and sni");
        Check(clashYaml.Contains("name: \"ss-node\"") && clashYaml.Contains("type: ss") &&
            clashYaml.Contains("cipher: \"aes-256-gcm\"") && clashYaml.Contains("password: \"pass\""),
            "Clash YAML writer emits shadowsocks cipher and password");
        Check(clashYaml.Contains("name: \"hy2-node\"") && clashYaml.Contains("type: hysteria2") &&
            clashYaml.Contains("password: \"pw\"") && !clashYaml.Contains("not-a-node-uri"),
            "Clash YAML writer emits hysteria2 and skips invalid URIs");
    }
    Check(NodeQuality.Score(0, 0, false) == 0 &&
        NodeQuality.Score(4096, 3, true) == 100 &&
        NodeQuality.Score(2048, 0, true) == 45,
        "Node quality score weights speed, media unlock and liveness");
    Check(NodeQuality.Score(2048, 0, true, latencyMs: 200) == 53 &&
        NodeQuality.Score(2048, 0, true, stability: 1.0) == 53 &&
        NodeQuality.Score(4096, 3, true, latencyMs: 100, stability: 1.0) == 100 &&
        NodeQuality.Score(2048, 0, true, latencyMs: 2000) == 42 &&
        NodeQuality.Score(2048, 0, true, latencyMs: 1100) == 47,
        "Node quality score supports latency and stability dimensions");
    Check(IpIntel.ParseFraudScore("IP 风险 23%") == 23 && IpIntel.ParseFraudScore("7%") == 7 &&
        IpIntel.ParseFraudScore("无") is null && IpIntel.ParseFraudScore("150%") == 100 &&
        IpIntel.ClassifyOrg("China Telecom") == IpCategory.Residential &&
        IpIntel.ClassifyOrg("Alibaba Cloud") == IpCategory.Datacenter &&
        IpIntel.ClassifyOrg("") == IpCategory.Unknown &&
        IpIntel.FraudLevel(10) == "低" && IpIntel.FraudLevel(35) == "中" && IpIntel.FraudLevel(80) == "高" &&
        IpIntel.Evaluate("IP 风险 23%", "Chinanet").CategoryText == "家宽",
        "IpIntel parses fraud score and classifies residential vs datacenter");
    {
        var poolDir = Path.Combine(root, "airport-pool");
        var pool = new AirportPoolStore(poolDir);
        var t0 = DateTimeOffset.UtcNow;
        pool.AddOrUpdate("https://sub.example/a#frag", "telegram", t0);
        pool.AddOrUpdate("https://sub.example/a", "telegram", t0.AddMinutes(1));
        pool.AddOrUpdate("ftp://bad.example/x", "telegram", t0);
        Check(pool.Count == 1 && pool.Entries[0].Url == "https://sub.example/a" &&
            pool.Entries[0].LastSeenAt == t0.AddMinutes(1),
            "Airport pool deduplicates normalized URLs and ignores non-http");
        pool.MarkChecked("https://sub.example/a", false, 0, t0.AddMinutes(2));
        var invalidEntry = pool.Entries[0];
        Check(invalidEntry.Status == "invalid" && invalidEntry.FailCount == 1 &&
            invalidEntry.CooldownUntil == t0.AddMinutes(2).AddDays(14),
            "Invalid source enters a 14-day cooldown");
        Check(pool.PickCandidates(t0.AddMinutes(3)).Count == 0 && pool.PickCandidates(t0.AddDays(15)).Count == 1,
            "Cooldown hides candidates until expiry");
        pool.MarkChecked("https://sub.example/a", true, 42, t0.AddDays(15));
        Check(pool.Entries[0].Status == "valid" && pool.Entries[0].NodeCount == 42 &&
            pool.Entries[0].CooldownUntil is null,
            "Valid check clears cooldown and records node count");
        pool.Save(t0.AddDays(15));
        var poolReloaded = new AirportPoolStore(poolDir);
        Check(poolReloaded.Count == 1 && poolReloaded.Entries[0].Status == "valid" && poolReloaded.Entries[0].NodeCount == 42,
            "Airport pool persists to disk");
    }
    {
        var poolLinks = TelegramSourceClient.ParseLinks(
            "<a href=\"https://sub.example/api/v1/sub?token=abc\">sub</a> " +
            "<a href=\"https://t.me/other\">tg</a> <img src=\"https://cdn.example/a.png\">");
        Check(poolLinks.Count == 1 && poolLinks[0] == "https://sub.example/api/v1/sub?token=abc",
            "Telegram ParseLinks keeps subscription links and drops telegram/images");
    }
    {
        // 回环 webhook 不走系统代理：起一个本地 HttpListener，SendAsync(handler:null) 必须能送达
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var hookPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{hookPort}/");
        listener.Start();
        var receive = listener.GetContextAsync();
        var sending = HealthNotifier.SendAsync($"http://127.0.0.1:{hookPort}/hook", "{\"probe\":true}", null, CancellationToken.None);
        var ctx = await receive.WaitAsync(TimeSpan.FromSeconds(10));
        string receivedBody;
        using (var reader = new StreamReader(ctx.Request.InputStream)) receivedBody = await reader.ReadToEndAsync();
        ctx.Response.StatusCode = 200;
        ctx.Response.Close();
        Check(await sending && receivedBody.Contains("probe"),
            "Loopback webhook bypasses system proxy and reaches local listener");
        listener.Stop();
    }
    {
        var explainRepo = new RepoInfo
        {
            CommitsLast7Days = 9, DistinctActiveDays = 6, DaysInactive = 0,
            ProcessingType = "自动处理", TotalNodes = 100, Stars = 10
        };
        explainRepo.Links.Add(new SubscriptionLink { Name = "sub", Url = "https://example.test/sub", NodeCount = 5 });
        var parts = GitHubAnalyzer.ExplainScore(explainRepo);
        Check(GitHubAnalyzer.CalculateScore(explainRepo) == Math.Clamp(parts.Sum(p => p.Points), 0, 100) &&
            parts.Sum(p => p.Points) == 100 && parts.Count == 7,
            "ExplainScore parts sum to CalculateScore");
        var explainText = GitHubAnalyzer.ExplainScoreText(explainRepo);
        Check(explainText.Contains("提交频率 +35") && explainText.Contains("隐蔽度 +5") && explainText.Contains("= 100"),
            "ExplainScoreText includes labelled breakdown and total");
    }
    {
        var lowStarCandidate = new GitHubRepo { FullName = "a/b", Description = "v2ray nodes", Stars = 10, PushedAt = DateTime.UtcNow.ToString("O") };
        var highStarCandidate = new GitHubRepo { FullName = "a/b", Description = "v2ray nodes", Stars = 10000, PushedAt = DateTime.UtcNow.ToString("O") };
        Check(GitHubAnalyzer.CandidatePriority(highStarCandidate) > GitHubAnalyzer.CandidatePriority(lowStarCandidate),
            "CandidatePriority prefers popular repos for search-stage ordering");
        var lowStarRepo = new RepoInfo { CommitsLast7Days = 9, DistinctActiveDays = 6, DaysInactive = 0, ProcessingType = "自动处理", TotalNodes = 100, Stars = 10 };
        lowStarRepo.Links.Add(new SubscriptionLink { Name = "sub", Url = "https://example.test/sub", NodeCount = 5 });
        var highStarRepo = new RepoInfo { CommitsLast7Days = 9, DistinctActiveDays = 6, DaysInactive = 0, ProcessingType = "自动处理", TotalNodes = 100, Stars = 10000 };
        highStarRepo.Links.Add(new SubscriptionLink { Name = "sub", Url = "https://example.test/sub", NodeCount = 5 });
        Check(GitHubAnalyzer.CalculateScore(lowStarRepo) > GitHubAnalyzer.CalculateScore(highStarRepo),
            "Activity score penalizes high-star repos for visibility");
        Check(GitHubAnalyzer.ExplainScoreText(lowStarRepo).Contains("候选优先级"),
            "Score explanation clarifies candidate priority vs activity score");
    }
    {
        var resetError = new HttpRequestException("GitHub API HTTP 403.");
        resetError.Data["RateLimitReset"] = DateTimeOffset.UtcNow.AddMinutes(7);
        Check(GitHubService.DescribeException(resetError).Contains("分钟后重置"),
            "Rate-limit errors include the reset wait time");
        var retryError = new HttpRequestException("GitHub API HTTP 429.");
        retryError.Data["RetryAfter"] = TimeSpan.FromMinutes(3);
        Check(GitHubService.DescribeException(retryError).Contains("分钟后可再试"),
            "Retry-After errors include the retry wait time");
        Check(GitHubService.DescribeException(new InvalidOperationException("plain")) == "plain",
            "Other exceptions keep their message");
    }
    {
        // 自定义特征库：repo_mapping 直接探测指定路径
        CustomFeatureLibrary.OverridePack = new FeaturePack
        {
            Name = "custom-map",
            Rules = [new FeatureRule { Id = "map-1", Type = FeatureRuleType.RepoMapping, Action = FeatureRuleAction.DirectUse,
                Repos = new Dictionary<string, List<string>> { ["fixture/custom"] = ["custom-sub.txt"] } }]
        };
        try
        {
            using var customGithub = new GitHubService(restrictPublicSources: true,
                apiHandler: new StubHandler((_, _) => Reply("{\"tree\":[]}")),
                rawHandler: new StubHandler((request, _) => request.RequestUri!.AbsoluteUri.EndsWith("/custom-sub.txt")
                    ? Reply(node) : Reply("", HttpStatusCode.NotFound)));
            var customLinks = await SubscriptionFinder.FindLinksAsync(customGithub, "fixture/custom",
                library: new FeatureLibrary(Path.Combine(root, "custom-map")));
            Check(customLinks.Any(l => l.Name == "custom-sub.txt" && l.NodeCount == 1),
                "Custom repo_mapping rule probes its configured paths");
        }
        finally { CustomFeatureLibrary.OverridePack = null; }
    }
    {
        // 自定义特征库：exclude_repo 跳过匹配仓库
        CustomFeatureLibrary.OverridePack = new FeaturePack
        {
            Name = "custom-exclude",
            Rules = [new FeatureRule { Id = "ex-1", Type = FeatureRuleType.ExcludeRepo, Action = FeatureRuleAction.Skip,
                Match = new FeatureMatch { HasFiles = ["main.go"], ReadmeContains = ["panel"] } }]
        };
        try
        {
            var logs = new List<string>();
            using var exGithub = new GitHubService(restrictPublicSources: true,
                apiHandler: new StubHandler((_, _) => Reply("{\"tree\":[{\"type\":\"blob\",\"path\":\"main.go\"},{\"type\":\"blob\",\"path\":\"sub.txt\"}]}")),
                rawHandler: new StubHandler((request, _) => request.RequestUri!.AbsoluteUri.EndsWith("/README.md")
                    ? Reply("This repository is a panel management dashboard project with many words in readme.")
                    : Reply(node)));
            var exLinks = await SubscriptionFinder.FindLinksAsync(exGithub, "fixture/excluded",
                log: logs.Add, library: new FeatureLibrary(Path.Combine(root, "custom-exclude")));
            Check(exLinks.Count == 0 && logs.Any(l => l.Contains("自定义特征库排除", StringComparison.Ordinal)),
                "Custom exclude_repo rule skips matching repositories");
        }
        finally { CustomFeatureLibrary.OverridePack = null; }
    }
    {
        // 自定义特征库：file_pattern 追加候选文件
        CustomFeatureLibrary.OverridePack = new FeaturePack
        {
            Name = "custom-file",
            Rules = [new FeatureRule { Id = "fp-1", Type = FeatureRuleType.FilePattern, Action = FeatureRuleAction.ProbeAndCount,
                Match = new FeatureMatch { Extensions = [".txt"], Keywords = ["special"] } }]
        };
        try
        {
            using var fpGithub = new GitHubService(restrictPublicSources: true,
                apiHandler: new StubHandler((_, _) => Reply("{\"tree\":[{\"type\":\"blob\",\"path\":\"special.txt\"}]}")),
                rawHandler: new StubHandler((request, _) => request.RequestUri!.AbsoluteUri.EndsWith("/special.txt")
                    ? Reply(node) : Reply("", HttpStatusCode.NotFound)));
            var fpLinks = await SubscriptionFinder.FindLinksAsync(fpGithub, "fixture/filepattern",
                library: new FeatureLibrary(Path.Combine(root, "custom-file")));
            Check(fpLinks.Any(l => l.Name == "special.txt" && l.NodeCount == 1),
                "Custom file_pattern rule adds candidate files to probing");
        }
        finally { CustomFeatureLibrary.OverridePack = null; }
    }
    {
        // 特征码导入：文档示例的 snake_case 字符串枚举必须可用（同时兼容数字枚举）
        var docPack = """
            {
              "name": "doc-example",
              "rules": [
                { "type": "file_pattern", "action": "probe_and_count", "description": "txt 候选",
                  "match": { "extensions": [".txt"], "keywords": ["sub"] } },
                { "type": "exclude_repo", "action": "skip",
                  "match": { "hasFiles": ["main.go"], "readmeContains": ["panel"] } }
              ]
            }
            """;
        var (ok, error, pack) = CustomFeatureLibrary.Import(docPack);
        Check(ok && pack is not null && pack.Rules.Count == 2 &&
            pack.Rules[0].Type == FeatureRuleType.FilePattern &&
            pack.Rules[0].Action == FeatureRuleAction.ProbeAndCount &&
            pack.Rules[1].Type == FeatureRuleType.ExcludeRepo &&
            pack.Rules[1].Action == FeatureRuleAction.Skip,
            $"Feature import accepts documented snake_case enum strings: {error}");
        var numericPack = "{\"name\":\"numeric\",\"rules\":[{\"type\":1,\"action\":1,\"match\":{\"extensions\":[\".txt\"]}}]}";
        var (okNumeric, errorNumeric, packNumeric) = CustomFeatureLibrary.Import(numericPack);
        Check(okNumeric && packNumeric is not null &&
            packNumeric.Rules[0].Type == FeatureRuleType.ContentPattern &&
            packNumeric.Rules[0].Action == FeatureRuleAction.FollowLinks,
            $"Feature import keeps numeric enum compatibility: {errorNumeric}");
        var (okBad, _, _) = CustomFeatureLibrary.Import("{\"name\":\"bad\",\"rules\":[{\"type\":\"not_a_type\",\"action\":\"skip\"}]}");
        Check(!okBad, "Feature import rejects unknown enum strings");
    }
    Check(DiscoveryEngine.Queries().Length == 8 && DiscoveryEngine.Queries(extended: true).Length == 16,
        "Shared and extended search query presets");
    {
        static GitHubCommit CommitAt(string date) =>
            new() { Commit = new CommitDetail { Author = new GitAuthor { Date = date } } };
        Check(GitHubAnalyzer.CountDistinctDays([CommitAt("2026-01-01T20:00:00Z"), CommitAt("2026-01-02T01:00:00Z")]) == 2,
            "CountDistinctDays counts UTC calendar days across the local midnight boundary");
        Check(GitHubAnalyzer.CountDistinctDays([CommitAt("2026-01-01T23:30:00-05:00"), CommitAt("2026-01-02T01:00:00Z")]) == 1,
            "CountDistinctDays normalizes timezone offsets to the same UTC day");
    }
    Check(DiscoveryEngine.Queries(7, "protocol").Length == 8 &&
        DiscoveryEngine.Queries(7, "region").Length == 7,
        "Protocol and region search presets");
    Check(DiscoveryEngine.SearchPageLimit("default") == 1 &&
        DiscoveryEngine.SearchPageLimit("extended") == 2,
        "Only the extended preset permits a controlled second page");
    var priorityRepos = new[]
    {
        new GitHubRepo { FullName = "fixture/docs", Description = "documentation tutorial", Stars = 0, PushedAt = DateTime.UtcNow.ToString("O") },
        new GitHubRepo { FullName = "fixture/nodes", Description = "vless proxy subscription nodes", Stars = 10, PushedAt = DateTime.UtcNow.ToString("O") },
        new GitHubRepo { FullName = "fixture/awesome-list", Description = "awesome list", Stars = 100, PushedAt = DateTime.UtcNow.ToString("O") }
    };
    Check(DiscoveryEngine.SelectCandidates(priorityRepos, 1).Single().FullName == "fixture/nodes" &&
        DiscoveryEngine.SelectCandidates(priorityRepos, 3).Count == 3,
        "Candidate prefilter prioritizes node repositories without excluding long-tail sources");

    using var cancelled = new CancellationTokenSource();
    using var cancelling = new GitHubService(restrictPublicSources: true,
        apiHandler: new StubHandler((_, _) => Reply("{\"tree\":[{\"type\":\"blob\",\"path\":\"output/sub.txt\"}]}")),
        rawHandler: new StubHandler((request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/README.md")) return Reply("");
            cancelled.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(ct);
        }));
    var cancelledStore = new FeatureLibrary(Path.Combine(root, "cancelled"));
    await ThrowsAsync<OperationCanceledException>(() => SubscriptionFinder.FindLinksAsync(cancelling,
        "fixture/cancelled", cancelled.Token, library: cancelledStore), "L3 must propagate cancellation");
    Check(cancelledStore.Get("fixture/cancelled") == null && cancelling.FailedDownloads == 0,
        "Cancellation neither publishes a feature nor counts as network failure");
    await ThrowsAsync<OperationCanceledException>(() => github.GetUrlAsync(readmeUrl, cancelled.Token), "Raw cancellation");
    await ThrowsAsync<OperationCanceledException>(() => github.SearchReposAsync("fixture", 1, cancelled.Token), "API cancellation");
}
finally { Directory.Delete(root, recursive: true); }
Console.WriteLine("Core regression checks passed.");
await WebChecks.RunAsync();
await ConnectionChecks.RunAsync();
await DiscoveryChecks.RunAsync();
await CheckerChecks.RunAsync();
await KernelChecks.RunAsync();
await WorkflowChecks.RunAsync();
await SingBoxChecks.RunAsync();
await LazyCatChecks.RunAsync();
await ReleaseChecks.RunAsync();
await TelegramChecks.RunAsync();

sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        respond(request, cancellationToken);
}
