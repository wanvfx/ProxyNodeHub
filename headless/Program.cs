using System.Text.Json;
using ProxyNodeHub;
using ProxyNodeHub.Web;

if (args.Contains("--help"))
{
    PrintUsage();
    return 0;
}

var stateDir = Path.GetFullPath(Arg("--state-dir", "state"));
var outputDir = Path.GetFullPath(Arg("--output-dir", "output"));
var timeoutSeconds = Math.Clamp(ArgInt("--timeout", 900), 30, 7200);
var format = Arg("--format", "links").ToLowerInvariant();
var recheck = Arg("--recheck", "");
var telegramEnabled = args.Contains("--telegram");
var telegramChannels = Arg("--telegram-channels", "");
if (format is not ("links" or "json"))
{
    Console.Error.WriteLine("--format 仅支持 links 或 json。");
    return 2;
}
var settings = new DiscoverySettings(
    RefreshHours: 6,
    RepoCount: Math.Clamp(ArgInt("--repo-count", 10), 1, 100),
    InactiveDays: Math.Clamp(ArgInt("--inactive-days", 7), 1, 60),
    AutoRefresh: false,
    AnalysisConcurrency: Math.Clamp(ArgInt("--concurrency", 1), 1, 10),
    DownloadMirror: Arg("--mirror", ""),
    ExtendedSearch: args.Contains("--extended") || Arg("--preset", "default") == "extended",
    SearchPreset: Arg("--preset", args.Contains("--extended") ? "extended" : "default"),
    EnableGist: args.Contains("--gist"),
    EnableJsDelivr: args.Contains("--jsdelivr"),
    EnableGitLab: args.Contains("--gitlab"),
    EnableCodeberg: args.Contains("--codeberg"));

Directory.CreateDirectory(stateDir);
Directory.CreateDirectory(outputDir);
FileStream stateLock;
try
{
    stateLock = new FileStream(Path.Combine(stateDir, "writer.lock"), FileMode.OpenOrCreate,
        FileAccess.ReadWrite, FileShare.None);
}
catch (IOException)
{
    Console.Error.WriteLine("状态目录已被其他进程占用，请先停止 Web 服务或其他 Headless 实例。");
    return 2;
}
using var lockedState = stateLock;
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
var ct = deadline.Token;
var started = DateTimeOffset.UtcNow;
DiscoverySnapshot? snapshot = null;
string? error = null;
var telegramNodes = 0;
var telegramErrors = 0;
var telegramLinks = new List<string>();

try
{
    var store = new StateStore(stateDir, settings);
    var features = new FeatureLibrary(stateDir);
    using var github = new GitHubService(Environment.GetEnvironmentVariable("GITHUB_TOKEN"), restrictPublicSources: true,
        externalSources: new ExternalSourceOptions(settings.EnableGist, settings.EnableJsDelivr,
            settings.EnableGitLab, settings.EnableCodeberg));
    await github.ConfigurePublicMirrorAsync(settings.DownloadMirror, ct);
    void Log(string message) => Console.WriteLine($"[{DateTimeOffset.UtcNow:HH:mm:ss}] {message}");
    void Progress(int done, int total) => Log($"分析进度 {done}/{total}");
    if (telegramEnabled)
    {
        var channels = telegramChannels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        using var telegram = new TelegramSourceClient();
        var result = await telegram.FetchAsync(channels, ct);
        telegramNodes = result.Nodes.Count;
        telegramErrors = result.Errors.Count;
        telegramLinks.AddRange(result.Links);
        AtomicFile.Write(Path.Combine(outputDir, "telegram-nodes.txt"), string.Join('\n', result.Nodes) + "\n");
        AtomicFile.Write(Path.Combine(outputDir, "telegram-status.json"), JsonSerializer.Serialize(new
        {
            nodes = result.Nodes.Count,
            errors = result.Errors
        }, new JsonSerializerOptions { WriteIndented = true }));
        Log($"Telegram 频道节点: {telegramNodes} 个，订阅链接: {telegramLinks.Count} 个，失败频道: {telegramErrors} 个。");
    }
    if (recheck.Length > 0)
    {
        var names = recheck.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var selected = StateStore.SelectRepositories(store.State, names);
        Log($"重检 {selected.Length} 个仓库");
        var result = await DiscoveryWorker.AnalyzeRepositoriesAsync(github, selected, settings, features,
            Log, Progress, ct, requireComplete: true);
        var repos = result.Repositories;
        var urls = repos.SelectMany(r => r.Links
                .Select(l => SubscriptionSources.WithRepository(l.Url, r.FullName)))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (urls.Length == 0) throw new InvalidDataException("重检没有验证通过的订阅，保留已有状态。");
        snapshot = new DiscoverySnapshot(DateTimeOffset.UtcNow, repos, urls)
        {
            Health = result.Health,
            AllowGist = repos.SelectMany(r => r.Links).Any(l => GitHubService.IsGistSubscription(l.Url)),
            AllowJsDelivr = repos.SelectMany(r => r.Links).Any(l => GitHubService.IsJsDelivrSubscription(l.Url)),
            AllowGitLab = repos.SelectMany(r => r.Links).Any(l => GitHubService.IsGitLabSubscription(l.Url)),
            AllowCodeberg = repos.SelectMany(r => r.Links).Any(l => GitHubService.IsCodebergSubscription(l.Url))
        };
        store.FinishRecheck(repos, new RunHistory(started, DateTimeOffset.UtcNow, true, urls.Length, null, []), result.Health);
    }
    else
    {
        var exclusions = args.Contains("--explore") ? StateStore.ExplorationExclusions(store.State, started) : null;
        snapshot = await DiscoveryWorker.DiscoverAsync(github, settings, features, Log, Progress, ct, exclusions);
        store.FinishRun(snapshot, new RunHistory(started, DateTimeOffset.UtcNow, true, snapshot.Subscriptions.Length, null, []), merge: true);
    }
    AtomicFile.Write(Path.Combine(outputDir, "subscriptions.txt"), string.Join('\n', snapshot.Subscriptions) + "\n");
    if (format == "json")
        AtomicFile.Write(Path.Combine(outputDir, "result.json"), JsonSerializer.Serialize(snapshot,
            new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
    // 机读索引：列出本轮产物、仓库分级与来源归属，便于下游工具直接消费
    // 机场池：把本轮发现的订阅与 Telegram 频道链接自动汇入候选池（去重、冷却、容量上限由 AirportPoolStore 负责）
    var pool = new AirportPoolStore(stateDir);
    var poolNow = DateTimeOffset.UtcNow;
    pool.SyncFromSubscriptions(snapshot.Subscriptions, "github", poolNow);
    if (telegramLinks.Count > 0) pool.SyncFromSubscriptions(telegramLinks, "telegram", poolNow);
    pool.Save(poolNow);
    AtomicFile.Write(Path.Combine(outputDir, "airport-pool.json"), JsonSerializer.Serialize(new
    {
        schema = "proxynodehub.airportpool.v1",
        savedAt = poolNow,
        total = pool.Count,
        candidates = pool.PickCandidates(poolNow).Count,
        entries = pool.Entries
    }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
    AtomicFile.Write(Path.Combine(outputDir, "manifest.json"),
        OutputManifest.Build(snapshot, format, telegramEnabled, telegramNodes, telegramErrors, pool.Count));
}
catch (OperationCanceledException)
{
    error = "任务已取消或超时。";
}
catch (Exception ex)
{
    error = ex.Message;
}

var completed = DateTimeOffset.UtcNow;
var status = new
{
    success = snapshot is not null,
    startedAt = started,
    finishedAt = completed,
    repositories = snapshot?.Repositories.Length ?? 0,
    subscriptions = snapshot?.Subscriptions.Length ?? 0,
    format,
    rechecked = recheck.Length > 0,
    telegramNodes,
    telegramErrors,
    error
};
AtomicFile.Write(Path.Combine(outputDir, "run.json"), JsonSerializer.Serialize(status, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(snapshot is not null
    ? $"完成：{status.repositories} 个仓库，{status.subscriptions} 条订阅。"
    : $"本轮未完成：{error}");
return snapshot is not null ? 0 : 1;

string Arg(string name, string fallback)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
}

int ArgInt(string name, int fallback) => int.TryParse(Arg(name, fallback.ToString()), out var value) ? value : fallback;

static void PrintUsage()
{
    Console.WriteLine("""
        ProxyNodeHub Headless

        Usage:
          dotnet run --project headless -- [options]

        Options:
          --state-dir PATH        State directory (default: state)
          --output-dir PATH       Output directory (default: output)
          --timeout SECONDS       Total timeout, 30-7200 (default: 900)
          --repo-count N          Repository limit, 1-100 (default: 10)
          --inactive-days N       Search window, 1-60 (default: 7)
          --concurrency N         Analysis concurrency, 1-10 (default: 1)
          --mirror NAME           Fixed mirror name (default: direct)
          --explore               Apply search-memory/favorite exclusions
          --extended              Use the quota-aware extended query preset
          --preset NAME           default|extended|protocol|region (default: default)
          --gist                  Allow precise public Gist raw sources
          --jsdelivr              Allow precise public jsDelivr GH sources
          --gitlab                Allow precise public GitLab raw sources
          --codeberg              Allow precise public Codeberg raw sources
          --telegram              Fetch explicit public Telegram channels
          --telegram-channels NAMES  Comma-separated channel names
          --recheck NAMES         Comma-separated owner/repo names to recheck
          --format links|json     Output format (default: links)
          --help                  Show this help

        Outputs:
          subscriptions.txt       Public source URL list
          result.json             Full snapshot when --format json
          telegram-nodes.txt     Controlled Telegram node output when enabled
          telegram-status.json   Telegram channel status when enabled
          run.json                 Run status and counts
          manifest.json            Machine-readable index of outputs and repositories
          airport-pool.json        Auto-discovered subscription pool with cooldowns
        """);
}
