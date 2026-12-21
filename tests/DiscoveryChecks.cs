using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ProxyNodeHub;
using ProxyNodeHub.Web;

public static class DiscoveryChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static RepoInfo Repo(string name, int nodes = 1) => new()
    {
        FullName = name, Branch = "main", TotalNodes = nodes,
        Links = [new() { Name = "sub", Url = GitHubService.RawUrl(name, "sub", "main"),
            NodeCount = nodes, IsValid = true, IsAnalyzed = true }]
    };

    public static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("proxynodehub-discovery-checks-").FullName;
        try
        {
            var directory = Path.Combine(root, "state");
            var settings = new DiscoverySettings(AutoRefresh: false);
            var store = new StateStore(directory, settings);
            var at = DateTimeOffset.UtcNow.AddMinutes(-10);
            var repos = new[] { Repo("fixture/a"), Repo("fixture/b"), Repo("fixture/c") };
            var snapshot = new DiscoverySnapshot(at, repos, DiscoveryApi.SubscriptionUrls(repos));
            var run = new RunHistory(at.AddSeconds(-1), at, true, 3, null, [new(at, "synthetic log")]);
            store.FinishRun(snapshot, run, ["fixture/a"]);
            store.SetFavorites(["FIXTURE/A", "fixture/b", "fixture/a"], true);
            Check(store.State.Favorites.Length == 2, "Batch favorites are case-insensitive and idempotent.");
            var before = store.State;
            Throws<KeyNotFoundException>(() => store.SetFavorites(["fixture/c", "fixture/unknown"], true));
            Check(ReferenceEquals(before, store.State), "Invalid batches must not partially publish.");
            Throws<ArgumentException>(() => StateStore.SelectRepositories(store.State, []));
            Throws<ArgumentException>(() => StateStore.SelectRepositories(store.State, null!));
            Check(StateStore.SelectRepositories(store.State, ["fixture/c", "FIXTURE/A"]).Length == 2,
                "Selection resolves only known repositories and preserves the requested scope.");
            Check(DiscoveryApi.SubscriptionUrls(StateStore.SelectRepositories(store.State, ["fixture/c"]))
                .SequenceEqual([$"{repos[2].Links[0].Url}#{repos[2].FullName}"]),
                "Selected export keeps source attribution and excludes other repositories.");

            var invalidUrl = Repo("fixture/private");
            invalidUrl.Links[0].Url = "http://127.0.0.1/private";
            Check(DiscoveryApi.SubscriptionUrls([invalidUrl]).Length == 0, "Exports never include unsupported URLs.");
            var externalRepo = Repo("fixture/external");
            externalRepo.Links[0].Url = "https://gist.githubusercontent.com/fixture/abcdef123456/raw/main/sub.txt";
            Throws<InvalidDataException>(() => new DiscoverySnapshot(at, [externalRepo],
                DiscoveryApi.SubscriptionUrls([externalRepo], new ExternalSourceOptions(AllowGist: true))).Validate());
            new DiscoverySnapshot(at, [externalRepo],
                DiscoveryApi.SubscriptionUrls([externalRepo], new ExternalSourceOptions(AllowGist: true)))
            { AllowGist = true }.Validate();
            var gitlabRepo = Repo("fixture/gitlab");
            gitlabRepo.Links[0].Url = "https://gitlab.com/fixture/repo/-/raw/main/sub.txt";
            Throws<InvalidDataException>(() => new DiscoverySnapshot(at, [gitlabRepo],
                DiscoveryApi.SubscriptionUrls([gitlabRepo], new ExternalSourceOptions(AllowGitLab: true))).Validate());
            new DiscoverySnapshot(at, [gitlabRepo],
                DiscoveryApi.SubscriptionUrls([gitlabRepo], new ExternalSourceOptions(AllowGitLab: true)))
            { AllowGitLab = true }.Validate();
            var codebergRepo = Repo("fixture/codeberg");
            codebergRepo.Links[0].Url = "https://codeberg.org/fixture/repo/raw/branch/main/sub.txt";
            Throws<InvalidDataException>(() => new DiscoverySnapshot(at, [codebergRepo],
                DiscoveryApi.SubscriptionUrls([codebergRepo], new ExternalSourceOptions(AllowCodeberg: true))).Validate());
            new DiscoverySnapshot(at, [codebergRepo],
                DiscoveryApi.SubscriptionUrls([codebergRepo], new ExternalSourceOptions(AllowCodeberg: true)))
            { AllowCodeberg = true }.Validate();
            var shared = Repo("fixture/shared");
            var other = Repo("fixture/other");
            other.Links[0].Url = shared.Links[0].Url;
            Check(DiscoveryApi.SubscriptionUrls([shared, other]).Length == 2,
                "The same subscription URL retains attribution for each source repository.");
            Check(SubscriptionSources.WithRepository($"{shared.Links[0].Url}#old", "fixture/new") == $"{shared.Links[0].Url}#fixture/new",
                "Source attribution replaces stale fragments without duplicating them.");

            // A favorite removed while a queued recheck runs must not reappear at commit.
            store.SetFavorite("fixture/a", false);
            var updated = Repo("fixture/a", 8);
            store.FinishRecheck([updated, Repo("fixture/b", 9)], run with { StartedAt = at.AddMinutes(1), FinishedAt = at.AddMinutes(2) });
            Check(store.State.Current!.Repositories.Length == 3 &&
                store.State.Current.Repositories.Single(r => r.FullName == "fixture/c").TotalNodes == 1,
                "Partial rechecks retain unselected and failed old sources.");
            Check(store.State.Favorites.Length == 1 && store.State.Favorites[0].FullName == "fixture/b" &&
                store.State.Favorites[0].TotalNodes == 9, "Rechecks update current favorites without reviving deleted ones.");
            var successful = store.State.Current;
            store.FinishRecheck([], run with { StartedAt = at.AddMinutes(3), FinishedAt = at.AddMinutes(4), Success = false, Error = "synthetic failure" });
            Check(ReferenceEquals(successful, store.State.Current), "Failed recheck leaves the published feed unchanged.");

            foreach (var invalid in new[] { settings with { AnalysisConcurrency = 0 }, settings with { AnalysisConcurrency = 11 },
                settings with { SearchHistoryDays = 0 }, settings with { SearchHistoryDays = 31 },
                settings with { LogRetentionDays = 0 }, settings with { LogRetentionDays = 31 },
                settings with { DownloadMirror = "http://127.0.0.1/" }, settings with { DownloadMirror = null! },
                settings with { RepoCount = 101 }, settings with { SearchPreset = "unknown" } })
                Throws<ArgumentException>(() => store.SaveSettings(invalid));
            store.SaveSettings(settings with { RepoCount = 100, AnalysisConcurrency = 10, DownloadMirror = "auto" });
            store.SaveSettings(settings with { SkipSearched = true, SkipFavorites = true });
            var exclusions = StateStore.ExplorationExclusions(store.State, DateTimeOffset.UtcNow);
            Check(exclusions.Contains("FIXTURE/A") && exclusions.Contains("fixture/b") && !exclusions.Contains("fixture/c"),
                "Explicit exploration combines search memory and favorites case-insensitively.");
            Check(StateStore.ExplorationExclusions(store.State with { Settings = settings }, DateTimeOffset.UtcNow).Count == 0,
                "Default exploration options do not silently exclude sources.");
            Check(StateStore.ExplorationExclusions(store.State with { Settings = settings with { SkipSearched = true } },
                DateTimeOffset.UtcNow.AddDays(2)).Count == 0, "Search memory expires at its configured lifetime.");

            var metricStore = new StateStore(Path.Combine(root, "metrics"), settings);
            metricStore.FinishRun(snapshot with { SearchQueries = 3, SearchPages = 4,
                SearchCandidates = 301, SearchRateLimitStops = 1 }, run);
            using (var metricWorker = new DiscoveryWorker(metricStore, new FeatureLibrary(Path.Combine(root, "metrics-features")),
                ConnectionChecks.CreateStore(Path.Combine(root, "metrics-connections")), NullLogger<DiscoveryWorker>.Instance))
            {
                var metrics = metricWorker.MetricsText(metricStore);
                Check(metrics.Contains("proxynodehub_discovery_search_queries 3") &&
                    metrics.Contains("proxynodehub_discovery_search_pages 4") &&
                    metrics.Contains("proxynodehub_discovery_search_candidates 301") &&
                    metrics.Contains("proxynodehub_discovery_search_rate_limit_stops 1"),
                    "Search quota metrics are exported.");
            }

            using (var worker = new DiscoveryWorker(store, new FeatureLibrary(Path.Combine(root, "features")),
                ConnectionChecks.CreateStore(Path.Combine(root, "connections")), NullLogger<DiscoveryWorker>.Instance))
            {
                Check(worker.RequestRecheck(["fixture/a"]) && !worker.RequestExplore() && !worker.RequestRun(),
                    "Recheck, explore and refresh share one queue.");
                worker.CancelRun();
                Check(worker.RequestExplore(), "A queued run can be cancelled.");
                worker.CancelRun();
                Throws<KeyNotFoundException>(() => worker.RequestRecheck(["fixture/unknown"]));
                store.SaveSettings(store.State.Settings with { AutoRefresh = true });
                var due = worker.NextRunAt;
                var completed = store.State.History.Select(h => h.FinishedAt).ToArray();
                Check(worker.GetLogs(run.StartedAt).Length == 1, "An older retained run has readable logs.");
                worker.ClearLogs();
                store.ClearSearchHistory();
                Check(worker.NextRunAt == due && store.State.History.Select(h => h.FinishedAt).SequenceEqual(completed) &&
                    worker.GetLogs(run.StartedAt).Length == 0 && store.GetSearchHistory().Length == 0,
                    "Clearing logs or search memory preserves run history and the scheduling anchor.");
            }

            var oldRun = run with { StartedAt = at.AddDays(-8), FinishedAt = at.AddDays(-8), Logs = [new(at.AddDays(-8), "expired")] };
            store.FinishRun(snapshot, oldRun);
            Check(store.State.History[0].Logs.Length == 0 && store.State.History[0].FinishedAt == oldRun.FinishedAt,
                "Log retention trims entries without discarding run timestamps.");

            var file = Path.Combine(directory, "state.json");
            var saved = File.ReadAllBytes(file);
            before = store.State;
            Directory.CreateDirectory(file + ".tmp");
            var failed = false;
            try { store.SetFavorites(["fixture/a", "fixture/c"], true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
            Check(failed && ReferenceEquals(before, store.State) && saved.SequenceEqual(File.ReadAllBytes(file)),
                "Failed batch persistence does not change either state owner.");
            Directory.Delete(file + ".tmp");
            store = new StateStore(directory, settings);
            Check(store.State.Favorites.Single().TotalNodes == 9, "Updated favorite fields survive reload.");

            var legacy = Path.Combine(root, "legacy-state");
            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy, "state.json"), """
                {"Settings":{"RefreshHours":6,"RepoCount":10,"InactiveDays":7,"AutoRefresh":false},"Current":null,"Favorites":[],"History":[]}
                """);
            var migrated = new StateStore(legacy, settings);
            Check(migrated.State.Settings.AnalysisConcurrency == 1 && migrated.State.Settings.LogRetentionDays == 7 &&
                migrated.State.Settings.DownloadMirror == "" && migrated.State.SearchHistory.Length == 0,
                "Old state files acquire safe new defaults without a migration rewrite.");

            var added = Repo("fixture/new-source");
            var exploration = new DiscoverySnapshot(at, [added], DiscoveryApi.SubscriptionUrls([added]));
            store.FinishRun(exploration, run, [added.FullName], merge: true);
            Check(store.State.Current!.Repositories.Length == 4 && store.State.Current.Subscriptions.Length == 4,
                "Exploring new repositories adds sources without replacing existing ones.");
            store.FinishRun(exploration, run, merge: true);
            Check(store.State.Current!.Repositories.Length == 4 &&
                store.State.Current.Repositories.Any(r => r.FullName == added.FullName) &&
                store.State.Current.Repositories.Any(r => r.FullName == "fixture/a"),
                "Ordinary refresh retains previous sources when the current successful subset is partial.");
            var legacyFeed = new StateStore(Path.Combine(root, "legacy-feed"), settings);
            var orphanUrl = GitHubService.RawUrl("fixture/legacy", "sub", "main");
            legacyFeed.FinishRun(snapshot with { Subscriptions = [..snapshot.Subscriptions, orphanUrl] }, run);
            legacyFeed.FinishRun(exploration, run, merge: true);
            Check(legacyFeed.State.Current!.Subscriptions.Contains(orphanUrl),
                "Merging preserves legacy feed URLs even when no repository metadata owns them.");

            var accumulated = Enumerable.Range(0, 201).Select(i => Repo($"fixture/accumulated{i}")).ToArray();
            var accumulatedNames = accumulated.Select(r => r.FullName).ToArray();
            legacyFeed.FinishRun(new(at, accumulated, DiscoveryApi.SubscriptionUrls(accumulated)), run);
            Check(StateStore.SelectRepositories(legacyFeed.State, accumulatedNames).Length == 201,
                "Export and recheck selections are not capped by the favorite storage limit.");
            var beforeLimit = legacyFeed.State;
            Throws<ArgumentException>(() => legacyFeed.SetFavorites(accumulatedNames, true));
            Check(ReferenceEquals(beforeLimit, legacyFeed.State), "The 200-favorite limit still rejects oversized batches atomically.");

            await CheckAnalysisAsync(Path.Combine(root, "analysis"));
            await CheckSourceHealthAsync(Path.Combine(root, "source-health"));
            await CheckRateLimitAsync(Path.Combine(root, "rate-limit"));
            await CheckPaginationAsync(Path.Combine(root, "pagination"));
            await CheckCandidateFallbackAsync(Path.Combine(root, "candidate-fallback"));
            await CheckMirrorsAsync();
        }
        finally { Directory.Delete(root, recursive: true); }
        Console.WriteLine("Discovery batch, recheck, selection, history, scheduling, concurrency and mirror checks passed.");
    }

    private static async Task CheckAnalysisAsync(string directory)
    {
        const string nodes = "vless://11111111-1111-1111-1111-111111111111@example.test:443?security=tls#synthetic";
        var active = 0;
        var peak = 0;
        var failCommits = false;
        var api = new Handler(async (request, ct) =>
        {
            Check(request.RequestUri!.Host == "api.github.com", "Credentials stay on the API host.");
            var concurrent = Interlocked.Increment(ref active);
            int observed;
            do { observed = Volatile.Read(ref peak); } while (concurrent > observed && Interlocked.CompareExchange(ref peak, concurrent, observed) != observed);
            try
            {
                await Task.Delay(20, ct);
                return new(failCommits ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK) { Content = new StringContent("[]") };
            }
            finally { Interlocked.Decrement(ref active); }
        });
        var raw = new Handler((request, _) =>
        {
            Check(request.Headers.Authorization is null, "Subscription requests have no API token.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(nodes) });
        });
        using var github = new GitHubService("synthetic-token", true, api, raw);
        var features = new FeatureLibrary(directory);
        var repos = Enumerable.Range(0, 4).Select(i => Repo($"fixture/recheck{i}")).ToArray();
        foreach (var repo in repos) features.Save(new RepoFeature { FullName = repo.FullName, KnownSubPaths = ["sub"] });
        var result = await DiscoveryWorker.AnalyzeRepositoriesAsync(github, repos,
            new(AnalysisConcurrency: 2), features, _ => { }, (_, _) => { }, CancellationToken.None, requireComplete: true);
        Check(result.Repositories.Length == 4 && peak == 2, "Analysis obeys the configured parallelism.");
        Check(repos.All(r => !r.CommitsAnalyzed) && result.Repositories.All(r => r.CommitsAnalyzed),
            "Analysis does not mutate the published repository instances.");
        failCommits = true;
        var incomplete = await DiscoveryWorker.AnalyzeRepositoriesAsync(github, [repos[0]], new(), features,
            _ => { }, (_, _) => { }, CancellationToken.None, requireComplete: true);
        Check(incomplete.Repositories.Length == 0 && incomplete.Failed == 1 && !repos[0].CommitsAnalyzed,
            "An upstream failure cannot produce a replacement for an existing repository.");
        Check(incomplete.Health.TryGetValue(repos[0].FullName, out var unknown) && unknown.Status == "unknown",
            "Incomplete analysis is recorded as unknown rather than invalid.");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = false;
        try { await DiscoveryWorker.AnalyzeRepositoriesAsync(github, repos, new(), features, _ => { }, (_, _) => { }, cancellation.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "Queued repository analysis propagates cancellation.");
    }

    private static async Task CheckSourceHealthAsync(string directory)
    {
        var store = new StateStore(directory, new(AutoRefresh: false));
        var at = DateTimeOffset.UtcNow;
        var a = Repo("fixture/health-a");
        var b = Repo("fixture/health-b");
        var c = Repo("fixture/health-c");
        var initial = new DiscoverySnapshot(at, [a, b, c], DiscoveryApi.SubscriptionUrls([a, b, c]));
        store.FinishRun(initial, new(at, at, true, 3, null, []), merge: true);

        var observation = new DiscoverySnapshot(at.AddMinutes(1), [a], DiscoveryApi.SubscriptionUrls([a]))
        {
            Health = new Dictionary<string, RepoHealth>
            {
                [a.FullName] = new("valid", at.AddMinutes(1), null, "", 0),
                [b.FullName] = new("unknown", null, at.AddMinutes(1), "网络超时", 0),
                [c.FullName] = new("invalid", null, at.AddMinutes(1), "未发现有效订阅", 0)
            }
        };
        store.FinishRun(observation, new(at.AddMinutes(1), at.AddMinutes(1), true, 1, null, []), merge: true);
        Check(store.State.Current!.Repositories.Any(r => r.FullName == a.FullName) &&
            store.State.Current.Repositories.Any(r => r.FullName == b.FullName) &&
            store.State.Current.Repositories.All(r => r.FullName != c.FullName),
            "Unknown sources are retained while confirmed invalid sources are removed.");
        Check(store.State.Current.Health[b.FullName].ConsecutiveFailures == 1 &&
            store.State.Current.Subscriptions.Any(u => u.EndsWith("#fixture/health-b")),
            "Unknown health and attributed subscriptions survive reconciliation.");

        store.FinishRun(observation with { GeneratedAt = at.AddMinutes(2) },
            new(at.AddMinutes(2), at.AddMinutes(2), true, 1, null, []), merge: true);
        Check(store.State.Current!.Health[b.FullName].ConsecutiveFailures == 2,
            "Consecutive unknown failures accumulate.");

        var recovered = new DiscoverySnapshot(at.AddMinutes(3), [b], DiscoveryApi.SubscriptionUrls([b]))
        {
            Health = new Dictionary<string, RepoHealth>
            {
                [b.FullName] = new("valid", at.AddMinutes(3), null, "", 0)
            }
        };
        store.FinishRun(recovered, new(at.AddMinutes(3), at.AddMinutes(3), true, 1, null, []), merge: true);
        Check(store.State.Current!.Health[b.FullName].ConsecutiveFailures == 0 &&
            store.State.Current.Health[b.FullName].LastSuccessAt == at.AddMinutes(3),
            "A valid observation resets failure state and records success time.");
        var reloaded = new StateStore(directory, new(AutoRefresh: false));
        Check(reloaded.State.Current!.Health[b.FullName].Status == "valid" &&
            reloaded.State.Current.Repositories.Any(r => r.FullName == b.FullName),
            "Source health and reconciled repositories survive restart.");
        await Task.CompletedTask;
    }

    private static async Task CheckMirrorsAsync()
    {
        const string nodes = "vless://11111111-1111-1111-1111-111111111111@example.test:443?security=tls#synthetic";
        var requests = new ConcurrentQueue<Uri>();
        var raw = new Handler((request, _) =>
        {
            Check(request.Headers.Authorization is null, "Mirrors never receive GitHub tokens.");
            requests.Enqueue(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(nodes) });
        });
        using var github = new GitHubService("synthetic-token", true,
            new Handler((_, _) => throw new Exception("No API call expected.")), raw);
        var mirror = GitHubService.PublicMirrors.First(m => !m.IsDefault && !m.IsJsDelivr);
        await github.ConfigurePublicMirrorAsync(mirror.Name);
        // Even a trusted caller accidentally changing the mutable record cannot change the allowed destination.
        github.CurrentProxy!.Prefix = "http://127.0.0.1/private/";
        var url = GitHubService.RawUrl("fixture/repo", "sub", "main");
        Check(await github.GetUrlAsync(url) == nodes && requests.Single().ToString().StartsWith(mirror.Prefix, StringComparison.Ordinal),
            "Restricted downloads resolve a fixed mirror definition, not mutable prefixes.");
        var refused = false;
        try { await github.GetUrlAsync("http://127.0.0.1/private"); }
        catch (InvalidDataException) { refused = true; }
        Check(refused && requests.Count == 1, "Original source validation happens before mirror conversion.");
        await github.ConfigurePublicMirrorAsync("");
        await github.GetUrlAsync(url);
        Check(requests.Last().Host == "raw.githubusercontent.com", "Explicit direct mode remains direct.");

        var redirectCalls = 0;
        using var redirecting = new GitHubService("synthetic-token", true,
            new Handler((_, _) => throw new Exception("No API call expected.")), new Handler((request, _) =>
            {
                Check(request.Headers.Authorization is null, "Redirecting sources receive no token.");
                Interlocked.Increment(ref redirectCalls);
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new Uri("http://127.0.0.1/private");
                return Task.FromResult(response);
            }));
        Check(await redirecting.GetUrlAsync(url) is null && redirectCalls == 1, "Redirect responses fail instead of triggering an application retry to the LAN.");

        var fixedHosts = GitHubService.PublicMirrors.Where(m => !m.IsDefault).Select(m => new Uri(m.Prefix).Host)
            .Append("raw.githubusercontent.com").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tested = await GitHubService.TestPublicMirrorsAsync(handler: new Handler((request, _) =>
        {
            Check(request.Headers.Authorization is null && fixedHosts.Contains(request.RequestUri!.Host),
                "Mirror tests only use fixed public destinations without credentials.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(nodes) });
        }));
        Check(tested.Count == GitHubService.PublicMirrors.Count && tested.All(m => m.LatencyMs >= 0),
            "All fixed mirrors produce isolated latency results.");
        Check(GitHubService.PublicMirrors.All(m => m.LatencyMs == -1), "Testing does not mutate shared mirror configuration.");
    }

    private static async Task CheckRateLimitAsync(string directory)
    {
        var calls = 0;
        using var github = new GitHubService("synthetic-token", true,
            new Handler((_, _) =>
            {
                Interlocked.Increment(ref calls);
                var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(17));
                response.Headers.Add("X-RateLimit-Remaining", "0");
                return Task.FromResult(response);
            }), new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") })));
        var features = new FeatureLibrary(directory);
        try
        {
            await DiscoveryWorker.DiscoverAsync(github, new(AutoRefresh: false), features,
                _ => { }, (_, _) => { }, CancellationToken.None);
            throw new Exception("Rate-limited discovery must fail without publishing.");
        }
        catch (InvalidDataException) { }
        Check(calls == 1, "A 403 response stops the query loop after one request.");

        calls = 0;
        var repo = Repo("fixture/rate-limit");
        var messages = new List<string>();
        var outcome = await DiscoveryEngine.AnalyzeAsync(github, repo, CancellationToken.None, messages.Add, features);
        Check(!outcome.CommitsSucceeded && repo.CommitsAnalyzed && repo.ProcessingType == "分析失败",
            "Permanent HTTP failures are not retried inside repository analysis.");
        Check(messages.All(m => !m.Contains("重试", StringComparison.Ordinal)),
            "Permanent HTTP failures stop the retry loop immediately.");
    }

    private static async Task CheckPaginationAsync(string directory)
    {
        const string nodes = "vless://11111111-1111-1111-1111-111111111111@example.test:443?security=tls#synthetic";
        var searchCalls = 0;
        object Items(int count, int offset) => new
        {
            items = Enumerable.Range(offset, count).Select(i => new
            {
                full_name = $"fixture/repo{i}", description = "synthetic proxy nodes", stargazers_count = 1,
                forks_count = 0, fork = false, pushed_at = DateTime.UtcNow.ToString("O"),
                created_at = DateTime.UtcNow.AddDays(-30).ToString("O"), default_branch = "main"
            })
        };
        using var github = new GitHubService("synthetic-token", true,
            new Handler((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath.StartsWith("/search/repositories", StringComparison.Ordinal))
                {
                    var call = Interlocked.Increment(ref searchCalls);
                    if (call <= 2)
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        { Content = new StringContent(JsonSerializer.Serialize(call == 1 ? Items(100, 0) : Items(1, 100))) });
                    var limited = new HttpResponseMessage(HttpStatusCode.Forbidden);
                    limited.Headers.Add("X-RateLimit-Remaining", "0");
                    return Task.FromResult(limited);
                }
                if (request.RequestUri.AbsolutePath.EndsWith("/commits", StringComparison.Ordinal))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"tree\":[]}") });
            }),
            new Handler((request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("README.md", StringComparison.Ordinal) ? "" : nodes) })));
        var snapshot = await DiscoveryWorker.DiscoverAsync(github,
            new DiscoverySettings(AutoRefresh: false, RepoCount: 1, ExtendedSearch: true, SearchPreset: "extended"),
            new FeatureLibrary(directory), _ => { }, (_, _) => { }, CancellationToken.None);
        Check(snapshot.SearchQueries == 3 && snapshot.SearchPages == 2 && snapshot.SearchCandidates == 101 &&
            snapshot.SearchRateLimitStops == 1 && searchCalls == 3,
            $"Extended discovery reads a controlled second page and opens the circuit on 403 (queries={snapshot.SearchQueries}, pages={snapshot.SearchPages}, candidates={snapshot.SearchCandidates}, stops={snapshot.SearchRateLimitStops}, calls={searchCalls})");
    }

    private static async Task CheckCandidateFallbackAsync(string directory)
    {
        const string nodes = "vless://11111111-1111-1111-1111-111111111111@example.test:443?security=tls#synthetic";
        var searchCalls = 0;
        object Items() => new
        {
            items = new[]
            {
                new { full_name = "fixture/inline-only", description = "vless proxy subscription nodes", stargazers_count = 100,
                    forks_count = 0, fork = false, pushed_at = DateTime.UtcNow.ToString("O"), created_at = DateTime.UtcNow.AddDays(-30).ToString("O"), default_branch = "main" },
                new { full_name = "fixture/valid", description = "misc", stargazers_count = 1,
                    forks_count = 0, fork = false, pushed_at = DateTime.UtcNow.ToString("O"), created_at = DateTime.UtcNow.AddDays(-30).ToString("O"), default_branch = "main" }
            }
        };
        using var github = new GitHubService("synthetic-token", true,
            new Handler((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath.StartsWith("/search/repositories", StringComparison.Ordinal))
                {
                    if (Interlocked.Increment(ref searchCalls) == 1)
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        { Content = new StringContent(JsonSerializer.Serialize(Items())) });
                    var limited = new HttpResponseMessage(HttpStatusCode.Forbidden);
                    limited.Headers.Add("X-RateLimit-Remaining", "0");
                    return Task.FromResult(limited);
                }
                if (request.RequestUri.AbsolutePath.EndsWith("/commits", StringComparison.Ordinal))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"tree\":[]}") });
            }),
            new Handler((request, _) =>
            {
                var url = request.RequestUri!.AbsoluteUri;
                if (url.Contains("fixture/inline-only", StringComparison.Ordinal) && url.EndsWith("README.md", StringComparison.Ordinal))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent("README inline nodes\nvless://11111111-1111-1111-1111-111111111111@inline.example:443#inline\n") });
                if (url.Contains("fixture/valid", StringComparison.Ordinal) && url.EndsWith("/sub", StringComparison.Ordinal))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(nodes) });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }));
        var features = new FeatureLibrary(directory);
        features.Save(new RepoFeature { FullName = "fixture/valid", KnownSubPaths = ["sub"] });
        var snapshot = await DiscoveryWorker.DiscoverAsync(github,
            new(AutoRefresh: false, RepoCount: 1, SearchPreset: "protocol"), features,
            _ => { }, (_, _) => { }, CancellationToken.None);
        Check(snapshot.Repositories.Length == 1 && snapshot.Repositories[0].FullName == "fixture/valid",
            "Candidate fallback analyzes the next batch when the prioritized repository has no exportable subscription");
        Check(snapshot.Health["fixture/inline-only"].Status == "invalid" && snapshot.Health["fixture/valid"].Status == "valid",
            "Fallback preserves health observations from both candidate batches");
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
