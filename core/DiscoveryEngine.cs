namespace ProxyNodeHub;

public sealed record AnalysisResult(bool CommitsSucceeded, bool SubscriptionsSucceeded);

// Both hosts use this analysis pipeline; each host owns scheduling and UI state.
public static class DiscoveryEngine
{
    public static string[] Queries(int days = 7, bool extended = false)
        => Queries(days, extended ? "extended" : "default");

    public static string[] Queries(int days, string preset)
    {
        var since = DateTime.UtcNow.AddDays(-days).ToString("yyyy-MM-dd");
        var queries = new[] { "v2ray nodes", "free proxy subscription", "clash nodes", "免费节点",
            "v2ray 订阅", "free v2ray", "trojan nodes", "sing-box subscription" };
        if (preset == "extended")
            queries = queries.Concat(new[] { "vless reality", "hysteria2", "anytls", "mihomo",
                "telegram-configs", "clash subscription", "free proxy sub", "节点 订阅" }).ToArray();
        else if (preset == "protocol")
            queries = ["vless reality", "vmess", "trojan", "shadowsocks", "hysteria2", "anytls", "tuic", "sing-box"];
        else if (preset == "region")
            queries = ["美国 节点", "日本 节点", "香港 节点", "新加坡 节点", "台湾 节点", "US proxy", "Japan proxy"];
        else if (preset != "default")
            throw new ArgumentException("不支持的搜索预设。");
        return queries
            .Select(q => $"{q} pushed:>{since}").ToArray();
    }

    public static int SearchPageLimit(string preset) => preset == "extended" ? 2 : 1;

    public static List<GitHubRepo> SelectCandidates(IEnumerable<GitHubRepo> repositories, int count) =>
        // 搜索阶段按候选优先级（含星数）排序，只决定分析顺序；最终活跃度评分见 GitHubAnalyzer.CalculateScore。
        repositories.OrderByDescending(GitHubAnalyzer.CandidatePriority)
            .ThenByDescending(r => r.Stars)
            .ThenBy(r => r.FullName, StringComparer.Ordinal)
            .Take(count).ToList();

    public static async Task<AnalysisResult> AnalyzeAsync(GitHubService github, RepoInfo repo, CancellationToken ct,
        Action<string>? log = null, FeatureLibrary? library = null)
    {
        void Log(string message) => log?.Invoke(message);
        const int maxRetries = 3;
        var commitsSucceeded = false;
        var subscriptionsSucceeded = false;

        Log($"┌─ {repo.FullName}");

        // --- 分析提交历史 ---
        for (int attempt = 0; attempt <= maxRetries; attempt++)
        {
            try
            {
                if (attempt > 0)
                {
                    Log($"│  [重试 {attempt}] 获取提交历史...");
                    await Task.Delay(800 * attempt, ct);
                }
                Log($"│  获取提交历史...");
                var commits = await github.GetRecentCommitsAsync(repo.FullName, 7, ct);
                repo.CommitsLast7Days = commits.Count;
                repo.DistinctActiveDays = GitHubAnalyzer.CountDistinctDays(commits);
                repo.ProcessingType = GitHubAnalyzer.DetectProcessingType(commits);
                repo.CommitsAnalyzed = true;
                commitsSucceeded = true;
                Log($"│  ✓ 提交: {commits.Count} 次 (活跃 {repo.DistinctActiveDays} 天) [{repo.ProcessingType}]");
                break;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
            {
                if (attempt < maxRetries && !IsRateLimited(ex))
                {
                    Log($"│  ⚠ 提交获取失败 ({GitHubService.DescribeException(ex)}), 重试 {attempt + 1}/{maxRetries}...");
                }
                else
                {
                    Log($"│  ✗ 提交分析失败: {GitHubService.DescribeException(ex)}");
                    repo.CommitsLast7Days = 0;
                    repo.ProcessingType = "分析失败";
                    repo.CommitsAnalyzed = true;
                    if (IsRateLimited(ex)) break;
                }
            }
        }

        // --- 分析订阅链接 ---
        for (int attempt = 0; attempt <= maxRetries; attempt++)
        {
            try
            {
                if (attempt > 0)
                {
                    Log($"│  [重试 {attempt}] 获取订阅链接...");
                    await Task.Delay(800 * attempt, ct);
                }
                Log($"│  探测订阅链接...");
        repo.Links = await SubscriptionFinder.FindLinksAsync(github, repo.FullName, ct, msg => Log(msg), repo.Branch, library,
            count => repo.InlineNodeCount = count);
                repo.TotalNodes = GitHubAnalyzer.BestNodeCount(repo);
                subscriptionsSucceeded = true;

                if (repo.Links.Count > 0)
                {
                    var validLinks = repo.Links.Where(l => l.NodeCount > 0).ToList();
                    if (validLinks.Count > 0)
                    {
                        Log($"│  ✓ 链接: {repo.Links.Count} 条 (有效 {validLinks.Count}), 节点: {repo.TotalNodes}");
                        foreach (var l in validLinks)
                            Log($"│    ● {l.Name} ({l.Type}) = {l.NodeCount} 节点");
                    }
                    else
                    {
                        Log($"│  ○ 链接: {repo.Links.Count} 条 (均未验证到节点)");
                    }
                }
                else
                {
                    Log($"│  ✗ 未找到订阅链接");
                }
                break;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
            {
                if (attempt < maxRetries && !IsRateLimited(ex))
                {
                    Log($"│  ⚠ 链接获取失败 ({GitHubService.DescribeException(ex)}), 重试 {attempt + 1}/{maxRetries}...");
                }
                else
                {
                    Log($"│  ✗ 链接分析失败: {GitHubService.DescribeException(ex)}");
                    repo.Links = new List<SubscriptionLink>();
                    repo.TotalNodes = 0;
                    if (IsRateLimited(ex)) break;
                }
            }
        }

        // 「有效」必须至少有一个已验证到节点的链接；只有链接但 NodeCount<=0 不算有效。
        var hasValidNode = repo.Links.Any(l => l.NodeCount > 0);
        var sourceValid = subscriptionsSucceeded && hasValidNode;
        var sourceInvalid = subscriptionsSucceeded && !hasValidNode;
        repo.SourceStatus = sourceValid ? "valid" : sourceInvalid ? "invalid" : "unknown";
        repo.SourceChecks = Math.Max(0, repo.SourceChecks) + 1;
        if (sourceValid)
        {
            repo.LastSourceSuccessAt = DateTimeOffset.UtcNow;
            repo.SourceConsecutiveFailures = 0;
            repo.SourceFailureReason = "";
            repo.SourceValidChecks = Math.Max(0, repo.SourceValidChecks) + 1;
            repo.SourceValidSince ??= DateTimeOffset.UtcNow;
        }
        else
        {
            repo.LastSourceFailureAt = DateTimeOffset.UtcNow;
            repo.SourceConsecutiveFailures = Math.Max(0, repo.SourceConsecutiveFailures) + 1;
            repo.SourceFailureReason = sourceInvalid ? "未发现有效订阅" :
                !commitsSucceeded ? "提交历史获取失败" : "订阅探测未完成";
            repo.SourceValidSince = null;
        }

        repo.Score = GitHubAnalyzer.CalculateScore(repo);
        Log($"└─ 完成 [评分: {repo.Score}]");
        return new(commitsSucceeded, subscriptionsSucceeded);
    }

    private static bool IsRateLimited(Exception error) =>
        error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests };
}
