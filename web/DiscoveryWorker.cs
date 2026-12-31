using System.Text.Json;
using System.Collections.Concurrent;
using ProxyNodeHub;
using System.Net;

namespace ProxyNodeHub.Web;

public sealed record AttemptStatus(bool Running, DateTimeOffset? StartedAt, string? Error,
    string Phase, int Completed = 0, int Total = 0);

public sealed class DiscoveryWorker(StateStore store, FeatureLibrary features, ConnectionStore connections,
    ILogger<DiscoveryWorker> logger) : BackgroundService
{
    private readonly object gate = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly Queue<LogEntry> logs = new();
    private AttemptStatus attempt = new(false, null, null, "等待运行");
    private CancellationTokenSource? active;
    private sealed record RunRequest(bool Explore = false, RepoInfo[]? Repositories = null);
    private RunRequest? requested;
    private DateTimeOffset? lastFinished;
    private long totalRuns, failedRuns, lastRunMilliseconds;
    /// <summary>健康通知发送入口；测试可替换。</summary>
    internal static Func<string, string, CancellationToken, Task<bool>> NotifySender =
        (url, payload, ct) => HealthNotifier.SendAsync(url, payload, null, ct);
    public long TotalRuns => Volatile.Read(ref totalRuns);
    public long FailedRuns => Volatile.Read(ref failedRuns);
    public long LastRunMilliseconds => Volatile.Read(ref lastRunMilliseconds);
    public AttemptStatus Attempt { get { lock (gate) return attempt; } }
    public LogEntry[] Logs { get { lock (gate) return (logs.Count > 0 ? logs.ToArray() : store.State.History.FirstOrDefault()?.Logs ?? [])
        .Where(l => l.At >= DateTimeOffset.UtcNow.AddDays(-store.State.Settings.LogRetentionDays)).ToArray(); } }

    public DateTimeOffset? NextRunAt
    {
        get
        {
            var state = store.State;
            if (!state.Settings.AutoRefresh) return null;
            var last = state.History.FirstOrDefault()?.FinishedAt ?? state.Current?.GeneratedAt;
            lock (gate)
            {
                if (lastFinished is { } recent && (last is null || recent > last)) last = recent;
                return last is null ? DateTimeOffset.UtcNow : last.Value.AddHours(state.Settings.RefreshHours);
            }
        }
    }

    public bool RequestRun() => Enqueue(new());
    public bool RequestExplore() => Enqueue(new(Explore: true));
    public bool RequestRecheck(string[] fullNames) => Enqueue(new(Repositories: StateStore.SelectRepositories(store.State, fullNames)));

    private bool Enqueue(RunRequest request)
    {
        lock (gate)
        {
            if (attempt.Running || requested is not null) return false;
            requested = request;
            attempt = attempt with { Phase = "准备运行", Error = null };
            Signal();
            return true;
        }
    }

    public void CancelRun()
    {
        lock (gate)
        {
            requested = null;
            active?.Cancel();
            if (!attempt.Running) attempt = attempt with { Phase = "等待运行" };
        }
    }

    public LogEntry[] GetLogs(DateTimeOffset? startedAt)
    {
        lock (gate) return startedAt is null || attempt.Running && attempt.StartedAt == startedAt
            ? Logs : store.GetLogs(startedAt.Value);
    }

    public void ClearLogs()
    {
        // The same gate covers run completion so cleared lines cannot be reintroduced by a stale run snapshot.
        lock (gate) { store.ClearLogs(); logs.Clear(); }
    }

    public void SettingsChanged() { lock (gate) Signal(); }
    private void Signal() { if (wake.CurrentCount == 0) wake.Release(); }

    private void Log(string message)
    {
        var entry = new LogEntry(DateTimeOffset.UtcNow, message.Replace('\r', ' ').Replace('\n', ' '));
        lock (gate)
        {
            logs.Enqueue(entry);
            while (logs.Count > Limits.MaxWorkerLogs) logs.Dequeue();
        }
        logger.LogInformation("{Message}", entry.Message);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var due = NextRunAt;
            bool run;
            RunRequest work;
            lock (gate)
            {
                run = requested is not null || due <= DateTimeOffset.UtcNow;
                work = requested ?? new();
                if (run)
                {
                    requested = null;
                    logs.Clear();
                    attempt = new(true, DateTimeOffset.UtcNow, null, "搜索仓库");
                    active = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    active.CancelAfter(Limits.RunTimeout);
                }
            }
            if (!run)
            {
                var delay = due is null ? TimeSpan.FromHours(24) : due.Value - DateTimeOffset.UtcNow;
                try { await wake.WaitAsync(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                continue;
            }

            var started = Attempt.StartedAt!.Value;
            var previousRepos = store.State.Current?.Repositories ?? [];
            DiscoverySnapshot? snapshot = null;
            RepoInfo[]? rechecked = null;
            Dictionary<string, RepoHealth>? recheckedHealth = null;
            var searched = new System.Collections.Concurrent.ConcurrentBag<string>();
            string? error = null;
            try
            {
                var source = store.State;
                var settings = source.Settings;
                using var github = new GitHubService(connections.GetGitHubToken(), restrictPublicSources: true,
                    externalSources: new ExternalSourceOptions(settings.EnableGist, settings.EnableJsDelivr,
                        settings.EnableGitLab, settings.EnableCodeberg));
                await github.ConfigurePublicMirrorAsync(settings.DownloadMirror, active!.Token);
                void Progress(int done, int total) { lock (gate) attempt = attempt with { Phase = "分析订阅", Completed = Math.Max(attempt.Completed, done), Total = total }; }
                if (work.Repositories is { } selected)
                {
                    var analyzed = await AnalyzeRepositoriesAsync(github, selected, settings, features, Log, Progress, active.Token,
                        requireComplete: true);
                    rechecked = analyzed.Repositories;
                    recheckedHealth = analyzed.Health;
                    if (rechecked.Length == 0) throw new InvalidDataException("选中仓库均未完成验证，保留已有来源。");
                    Log($"重新检查完成：更新 {rechecked.Length}/{selected.Length} 个仓库；未完成的来源保持不变。");
                }
                else
                {
                    snapshot = await DiscoverAsync(github, settings, features, Log, Progress, active.Token,
                        work.Explore ? StateStore.ExplorationExclusions(source, started) : null, searched.Add);
                    Log($"发现完成：{snapshot.Repositories.Length} 个仓库，{snapshot.Subscriptions.Length} 条有效订阅。");
                    if (snapshot.FailedSearches + snapshot.FailedRepositories + snapshot.FailedDownloads > 0)
                        Log($"部分来源失败：搜索 {snapshot.FailedSearches}，仓库 {snapshot.FailedRepositories}，下载 {snapshot.FailedDownloads}；已发布本轮验证通过的结果。");
                }
            }
            catch (OperationCanceledException)
            {
                error = stoppingToken.IsCancellationRequested ? "服务正在停止，保留上次结果。"
                    : active!.IsCancellationRequested ? "任务已取消或超过15分钟，保留上次结果。" : "网络请求超时，保留上次结果。";
            }
            catch (Exception ex)
            {
                error = ex is InvalidDataException ? ex.Message : $"更新失败：{ex.GetType().Name}，保留上次结果。";
            }
            if (error is not null) Log(error);
            var finished = DateTimeOffset.UtcNow;
            Interlocked.Increment(ref totalRuns);
            if (error is not null) Interlocked.Increment(ref failedRuns);
            Volatile.Write(ref lastRunMilliseconds, (long)(finished - started).TotalMilliseconds);
            try
            {
                lock (gate)
                {
                    if (work.Repositories is not null)
                        store.FinishRecheck(rechecked ?? [], new(started, finished, rechecked is { Length: > 0 },
                            rechecked?.SelectMany(r => r.Links).Select(l => l.Url).Distinct().Count() ?? 0, error, Logs), recheckedHealth);
                    else store.FinishRun(snapshot, new(started, finished, snapshot is not null,
                        snapshot?.Subscriptions.Length ?? 0, error, Logs), searched.ToArray(), merge: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = $"结果无法保存：{ex.GetType().Name}，请检查数据卷权限和空间。";
                Log(error);
            }
            await NotifyHealthAsync(previousRepos, finished);
            lock (gate)
            {
        lastFinished = finished;
                active!.Dispose();
                active = null;
                attempt = attempt with { Running = false, Error = error, Phase = error is null ? "更新完成" : "本轮未完成" };
            }
        }
    }

    private async Task NotifyHealthAsync(RepoInfo[] previous, DateTimeOffset at)
    {
        var state = store.State;
        var settings = state.Notifications;
        if (!settings.Enabled || !HealthNotifier.IsValidWebhook(settings.WebhookUrl)) return;
        var current = state.Current?.Repositories ?? [];
        var events = HealthNotifier.DetectChanges(previous, current, at)
            .Where(e => e.Kind switch
            {
                HealthEvents.Invalid => settings.OnInvalid,
                HealthEvents.Recovered => settings.OnRecovered,
                HealthEvents.New => settings.OnNew,
                _ => false
            }).ToArray();
        if (events.Length == 0) return;
        try
        {
            var ok = await NotifySender(settings.WebhookUrl, HealthNotifier.BuildPayload(events, at), CancellationToken.None);
            Log(ok ? $"健康通知已发送（{events.Length} 条）" : "健康通知发送失败");
        }
        catch (Exception ex)
        {
            Log($"健康通知发送异常：{ex.GetType().Name}");
        }
    }

    public string MetricsText(StateStore store)
    {
        var current = store.State.Current;
        return $"""
            # HELP proxynodehub_discovery_runs_total Completed discovery runs.
            # TYPE proxynodehub_discovery_runs_total counter
            proxynodehub_discovery_runs_total {TotalRuns}
            # HELP proxynodehub_discovery_failed_runs_total Failed discovery runs.
            # TYPE proxynodehub_discovery_failed_runs_total counter
            proxynodehub_discovery_failed_runs_total {FailedRuns}
            # HELP proxynodehub_discovery_last_run_milliseconds Last run duration in milliseconds.
            # TYPE proxynodehub_discovery_last_run_milliseconds gauge
            proxynodehub_discovery_last_run_milliseconds {LastRunMilliseconds}
            # HELP proxynodehub_discovery_running Whether a discovery run is active.
            # TYPE proxynodehub_discovery_running gauge
            proxynodehub_discovery_running {(Attempt.Running ? 1 : 0)}
            # HELP proxynodehub_discovery_repositories Current retained repositories.
            # TYPE proxynodehub_discovery_repositories gauge
            proxynodehub_discovery_repositories {current?.Repositories.Length ?? 0}
            # HELP proxynodehub_discovery_subscriptions Current retained subscriptions.
            # TYPE proxynodehub_discovery_subscriptions gauge
            proxynodehub_discovery_subscriptions {current?.Subscriptions.Length ?? 0}
            # HELP proxynodehub_discovery_search_queries Search queries executed in the last run.
            # TYPE proxynodehub_discovery_search_queries gauge
            proxynodehub_discovery_search_queries {current?.SearchQueries ?? 0}
            # HELP proxynodehub_discovery_search_pages Search pages executed in the last run.
            # TYPE proxynodehub_discovery_search_pages gauge
            proxynodehub_discovery_search_pages {current?.SearchPages ?? 0}
            # HELP proxynodehub_discovery_search_candidates Candidates returned in the last run.
            # TYPE proxynodehub_discovery_search_candidates gauge
            proxynodehub_discovery_search_candidates {current?.SearchCandidates ?? 0}
            # HELP proxynodehub_discovery_search_rate_limit_stops Rate-limit circuit stops in the last run.
            # TYPE proxynodehub_discovery_search_rate_limit_stops gauge
            proxynodehub_discovery_search_rate_limit_stops {current?.SearchRateLimitStops ?? 0}

            """;
    }

    public static async Task<DiscoverySnapshot> DiscoverAsync(GitHubService github, DiscoverySettings settings,
        FeatureLibrary features, Action<string> log, Action<int, int> progress, CancellationToken ct,
        HashSet<string>? exclusions = null, Action<string>? analyzed = null)
    {
        var found = new Dictionary<string, GitHubRepo>(StringComparer.OrdinalIgnoreCase);
        var failedSearches = 0;
        var searchQueries = 0;
        var searchPages = 0;
        var searchCandidates = 0;
        var rateLimitStops = 0;
        var circuitOpen = false;
        var maxPages = DiscoveryEngine.SearchPageLimit(settings.SearchPreset);
        var queries = DiscoveryEngine.Queries(settings.InactiveDays, settings.SearchPreset);
        foreach (var query in queries)
        {
            ct.ThrowIfCancellationRequested();
            if (github.RateLimitRemaining is int rateLimitLeft && rateLimitLeft <= 2)
            {
                log("GitHub 搜索配额余量不足，搜索提前停止。");
                rateLimitStops++;
                break;
            }
            for (var page = 1; page <= maxPages && !circuitOpen; page++)
            {
                searchQueries++;
                try
                {
                    var items = await github.SearchReposAsync(query, 100, ct, page);
                    searchPages++;
                    searchCandidates += items.Count;
                    foreach (var repo in items)
                        if (!repo.Fork && !GitHubAnalyzer.IsStale(repo) && exclusions?.Contains(repo.FullName) != true)
                            found.TryAdd(repo.FullName, repo);
                    if (items.Count < 100) break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                {
                    failedSearches++;
                    rateLimitStops++;
                    circuitOpen = true;
                    log($"搜索请求被限流或拒绝（HTTP {(int)ex.StatusCode}），搜索熔断，本轮停止继续查询。");
                    break;
                }
                catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
                {
                    failedSearches++;
                    log($"搜索请求失败：{ex.GetType().Name}。");
                    break;
                }
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
            if (circuitOpen) break;
            // Search has a separate per-minute budget, even with a token.
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
        if (found.Count == 0) throw new InvalidDataException(exclusions is { Count: > 0 }
            ? "排除已分析或已收藏仓库后没有新来源；可重置搜索记忆或执行普通刷新。保留上次结果。"
            : "没有发现仓库，请检查网络或 GitHub API 限额；保留上次结果。");

        var orderedCandidates = DiscoveryEngine.SelectCandidates(found.Values, found.Count)
            .Select(GitHubAnalyzer.ToRepoInfo).ToArray();
        var candidates = orderedCandidates.Take(settings.RepoCount).ToArray();
        var result = await AnalyzeRepositoriesAsync(github, candidates, settings, features, log, progress, ct, analyzed: analyzed);
        var repos = result.Repositories;
        var failed = result.Failed;
        var health = result.Health;
        var fallbackLimit = Math.Min(orderedCandidates.Length, Math.Max(candidates.Length * 3, 10));
        for (var offset = candidates.Length; repos.Length == 0 && offset < fallbackLimit; offset += candidates.Length)
        {
            var fallback = orderedCandidates.Skip(offset).Take(candidates.Length).ToArray();
            log($"首批候选未形成有效订阅，继续分析下一批 {fallback.Length} 个仓库。");
            var next = await AnalyzeRepositoriesAsync(github, fallback, settings, features, log, progress, ct, analyzed: analyzed);
            repos = next.Repositories;
            failed += next.Failed;
            foreach (var entry in next.Health) health[entry.Key] = entry.Value;
        }
        ct.ThrowIfCancellationRequested();
        var urls = repos.SelectMany(r => r.Links.Select(l => SubscriptionSources.WithRepository(l.Url, r.FullName)))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (urls.Length == 0) throw new InvalidDataException("本轮没有验证通过的订阅，保留上次有效结果。");
        return new(DateTimeOffset.UtcNow, repos, urls, failedSearches, failed, github.FailedDownloads)
        { Health = health, SearchQueries = searchQueries, SearchPages = searchPages,
            SearchCandidates = searchCandidates, SearchRateLimitStops = rateLimitStops,
            AllowGist = settings.EnableGist, AllowJsDelivr = settings.EnableJsDelivr,
            AllowGitLab = settings.EnableGitLab, AllowCodeberg = settings.EnableCodeberg };
    }

    public static async Task<(RepoInfo[] Repositories, int Failed, Dictionary<string, RepoHealth> Health)> AnalyzeRepositoriesAsync(GitHubService github,
        RepoInfo[] candidates, DiscoverySettings settings, FeatureLibrary features, Action<string> log,
        Action<int, int> progress, CancellationToken ct, bool requireComplete = false, Action<string>? analyzed = null)
    {
        settings.Validate();
        using var limit = new SemaphoreSlim(settings.AnalysisConcurrency, settings.AnalysisConcurrency);
        var completed = 0;
        var failed = 0;
        var health = new ConcurrentDictionary<string, RepoHealth>(StringComparer.OrdinalIgnoreCase);
        progress(0, candidates.Length);
        var results = await Task.WhenAll(candidates.Select(async original =>
        {
            await limit.WaitAsync(ct);
            try
            {
                // Analysis mutates its model: never hand it a published current/favorite instance.
                var repo = JsonSerializer.Deserialize<RepoInfo>(JsonSerializer.Serialize(original, StateStore.JsonOptions), StateStore.JsonOptions)!;
                var outcome = await DiscoveryEngine.AnalyzeAsync(github, repo, ct, log, features);
                var complete = outcome.CommitsSucceeded && outcome.SubscriptionsSucceeded;
                if (!complete) Interlocked.Increment(ref failed);
                repo.Links = repo.Links.Where(l => l.IsAnalyzed && l.IsValid && l.NodeCount > 0 &&
                    GitHubService.IsAllowedSubscription(l.Url, new ExternalSourceOptions(settings.EnableGist, settings.EnableJsDelivr,
                        settings.EnableGitLab, settings.EnableCodeberg))).ToList();
                repo.TotalNodes = GitHubAnalyzer.BestNodeCount(repo);
                var status = repo.Links.Count > 0 ? (complete ? "valid" : "unknown") : (complete ? "invalid" : "unknown");
                var reason = status == "valid" ? "" : complete ? "未发现有效订阅" :
                    (!outcome.CommitsSucceeded ? "提交历史获取失败" : "订阅探测未完成");
                health[repo.FullName] = new RepoHealth(status,
                    status == "valid" ? DateTimeOffset.UtcNow : null,
                    status == "valid" ? null : DateTimeOffset.UtcNow, reason, 0);
                analyzed?.Invoke(repo.FullName);
                return repo.Links.Count > 0 && (!requireComplete || complete) ? repo : null;
            }
            finally
            {
                progress(Interlocked.Increment(ref completed), candidates.Length);
                limit.Release();
            }
        }));
        return (results.OfType<RepoInfo>().OrderByDescending(r => r.Score).ToArray(), failed,
            health.ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase));
    }

    public override void Dispose() { wake.Dispose(); base.Dispose(); }
}
