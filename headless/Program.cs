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
var settings = new DiscoverySettings(
    RefreshHours: 6,
    RepoCount: Math.Clamp(ArgInt("--repo-count", 10), 1, 100),
    InactiveDays: Math.Clamp(ArgInt("--inactive-days", 7), 1, 60),
    AutoRefresh: false,
    AnalysisConcurrency: Math.Clamp(ArgInt("--concurrency", 1), 1, 10),
    DownloadMirror: Arg("--mirror", ""),
    ExtendedSearch: args.Contains("--extended"));

Directory.CreateDirectory(stateDir);
Directory.CreateDirectory(outputDir);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
var ct = deadline.Token;
var started = DateTimeOffset.UtcNow;
DiscoverySnapshot? snapshot = null;
string? error = null;

try
{
    var store = new StateStore(stateDir, settings);
    var features = new FeatureLibrary(stateDir);
    using var github = new GitHubService(Environment.GetEnvironmentVariable("GITHUB_TOKEN"), restrictPublicSources: true);
    await github.ConfigurePublicMirrorAsync(settings.DownloadMirror, ct);
    void Log(string message) => Console.WriteLine($"[{DateTimeOffset.UtcNow:HH:mm:ss}] {message}");
    void Progress(int done, int total) => Log($"分析进度 {done}/{total}");
    var exclusions = args.Contains("--explore") ? StateStore.ExplorationExclusions(store.State, started) : null;
    snapshot = await DiscoveryWorker.DiscoverAsync(github, settings, features, Log, Progress, ct, exclusions);
    var finished = DateTimeOffset.UtcNow;
    store.FinishRun(snapshot, new RunHistory(started, finished, true, snapshot.Subscriptions.Length, null, []), merge: true);
    AtomicFile.Write(Path.Combine(outputDir, "subscriptions.txt"), string.Join('\n', snapshot.Subscriptions) + "\n");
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
          --help                  Show this help

        Outputs:
          subscriptions.txt       Public source URL list
          run.json                 Run status and counts
        """);
}
