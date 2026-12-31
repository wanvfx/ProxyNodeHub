using System;
using System.Collections.Generic;
using System.Linq;

namespace ProxyNodeHub;

/// <summary>
/// GitHub 仓库的纯分析逻辑：评分、bot 检测、处理类型判定、日期解析等。
///
/// 之前这些都堆在 MainForm 里（2844 行的巨型类），与 UI 控件强耦合、无法单测。
/// 这里全是无状态的纯函数，收口后可直接对 CalculateScore / NodeParser 补单元测试。
/// </summary>
public static class GitHubAnalyzer
{
    /// <summary>GitHub 的时间戳都是 UTC 且可能带偏移，解析时统一用这个样式。</summary>
    public static readonly System.Globalization.DateTimeStyles GitHubDateStyles =
        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal;

    /// <summary>GitHub API 返回的仓库 → RepoInfo（含 DaysInactive/AgeDays）。</summary>
    public static RepoInfo ToRepoInfo(GitHubRepo r)
    {
        var info = new RepoInfo
        {
            FullName = r.FullName,
            Description = r.Description,
            Stars = r.Stars,
            LastPush = r.PushedAt,
            CreatedAt = r.CreatedAt,
            Branch = string.IsNullOrEmpty(r.DefaultBranch) ? "main" : r.DefaultBranch
        };
        if (DateTime.TryParse(r.PushedAt, null, GitHubDateStyles, out var pushedAt))
            info.DaysInactive = Math.Max(0, (DateTime.UtcNow - pushedAt).Days);
        if (DateTime.TryParse(r.CreatedAt, null, GitHubDateStyles, out var created))
            info.AgeDays = Math.Max(0, (DateTime.UtcNow - created).Days);
        return info;
    }

    /// <summary>仓库是否超过 60 天未更新（搜索阶段预过滤）。</summary>
    public static bool IsStale(GitHubRepo r)
        => DateTime.TryParse(r.PushedAt, null, GitHubDateStyles, out var pushed)
           && Math.Max(0, (DateTime.UtcNow - pushed).Days) > 60;

    /// <summary>
    /// 搜索阶段的候选排序（只决定先分析哪些仓库，不是活跃度评分）。
    /// 星数越高越优先覆盖；分析完成后的 <see cref="CalculateScore"/> 则对高星做隐蔽度扣分（越冷门越不易被封）。
    /// </summary>
    public static int CandidatePriority(GitHubRepo repo)
    {
        var text = $"{repo.FullName} {repo.Description}".ToLowerInvariant();
        var score = 0;
        foreach (var keyword in new[] { "proxy", "node", "v2ray", "vless", "vmess", "trojan", "clash", "mihomo",
                     "sing-box", "singbox", "subscription", "节点", "订阅", "机场" })
            if (text.Contains(keyword, StringComparison.Ordinal)) score += 12;
        foreach (var keyword in new[] { "awesome", "tutorial", "course", "documentation", "gui", "client", "bot", "工具", "教程" })
            if (text.Contains(keyword, StringComparison.Ordinal)) score -= 8;
        score += Math.Min(20, (int)Math.Log10(Math.Max(0, repo.Stars) + 1) * 4);
        if (DateTime.TryParse(repo.PushedAt, null, GitHubDateStyles, out var pushed))
        {
            var days = Math.Max(0, (DateTime.UtcNow - pushed).Days);
            if (days <= 1) score += 10;
            else if (days <= 7) score += 5;
        }
        return score;
    }

    public static int BestNodeCount(RepoInfo r)
    {
        var counts = r.Links.Where(l => l.IsAnalyzed && l.IsValid && l.NodeCount > 0).Select(l => l.NodeCount);
        return Math.Max(counts.DefaultIfEmpty(0).Max(), r.InlineNodeCount);
    }

    public static string DetectProcessingType(List<GitHubCommit> commits)
    {
        if (commits.Count == 0) return "无提交";
        bool hasBot = false, hasHuman = false;
        foreach (var c in commits)
        {
            if (IsBotCommit(c)) hasBot = true; else hasHuman = true;
        }
        if (hasBot && hasHuman) return "自动+人工";
        if (hasBot) return "自动处理";
        return "人工处理";
    }

    public static bool IsBotCommit(GitHubCommit c)
    {
        var name = (c.Commit?.Author?.Name ?? "").ToLowerInvariant();
        var login = (c.Author?.Login ?? "").ToLowerInvariant();
        var msg = (c.Commit?.Message ?? "").ToLowerInvariant();
        var botKeys = new[] { "github-actions", "[bot]", "actions-user", "dependabot", "renovate", "cron" };
        if (botKeys.Any(k => name.Contains(k) || login.Contains(k))) return true;
        if (name.Contains("action") || login.Contains("action")) return true;
        if (msg.Contains("cron") || msg.Contains("github actions")) return true;
        return false;
    }

    public static int CountDistinctDays(List<GitHubCommit> commits)
    {
        return commits
            .Select(c => c.Commit?.Author?.Date)
            .Where(d => !string.IsNullOrEmpty(d))
        .Select(d => DateTime.TryParse(d, null, GitHubDateStyles, out var dt) ? dt.Date : (DateTime?)null)
            .Where(d => d.HasValue)
            .Select(d => d!.Value)
            .Distinct()
            .Count();
    }

    /// <summary>评分构成中的单项（名称 + 得分）。</summary>
    public sealed record ScorePart(string Label, int Points);

    /// <summary>
    /// 多因子活跃度 (0-100) 的分解：提交频率 35 + 均匀度 15 + 新鲜度 15 + 自动化 10 + 订阅验证 10 + 节点规模 10 + 隐蔽度 ±。
    /// CalculateScore 由本分解求和得到，二者保持一致。
    /// </summary>
    public static List<ScorePart> ExplainScore(RepoInfo r)
    {
        // 提交频率 (0-35): 周提交 ≥9 次满分
        var commits = Math.Min(Math.Max(0, r.CommitsLast7Days), 9) * 35 / 9;
        // 更新均匀度 (0-15): 7 天里有多少天在更新
        var uniformity = r.DistinctActiveDays >= 6 ? 15 : r.DistinctActiveDays >= 4 ? 10 : r.DistinctActiveDays >= 2 ? 5 : 0;
        // 新鲜度 (0-15)
        var freshness = r.DaysInactive <= 0 ? 15 : r.DaysInactive == 1 ? 10 : r.DaysInactive == 2 ? 6 : r.DaysInactive == 3 ? 3 : 0;
        // 自动化 (0-10)
        var automation = r.ProcessingType == "自动处理" ? 10 : r.ProcessingType == "自动+人工" ? 6 : 0;
        // 订阅验证 (0-10)
        var validation = r.Links.Any(l => l.NodeCount > 0) ? 10 : r.Links.Count > 0 ? 4 : 0;
        // 节点规模 (0-10)
        var nodes = r.TotalNodes >= 100 ? 10 : r.TotalNodes >= 30 ? 6 : r.TotalNodes >= 10 ? 3 : 0;
        // 隐蔽度 (-10 ~ +5)：低星仓库更不易被封，高星仓库更易被滥用/失效
        var visibility = r.Stars < 50 ? 5 : r.Stars < 200 ? 3 : r.Stars > 8000 ? -10 : r.Stars > 2000 ? -5 : 0;
        return
        [
            new ScorePart("提交频率", commits),
            new ScorePart("更新均匀度", uniformity),
            new ScorePart("新鲜度", freshness),
            new ScorePart("自动化", automation),
            new ScorePart("订阅验证", validation),
            new ScorePart("节点规模", nodes),
            new ScorePart("隐蔽度", visibility)
        ];
    }

    /// <summary>多因子活跃度 (0-100)，等于 ExplainScore 各项之和并截断到 0-100。</summary>
    public static int CalculateScore(RepoInfo r) => Math.Clamp(ExplainScore(r).Sum(p => p.Points), 0, 100);

    /// <summary>评分解释文本（用于悬浮提示）。</summary>
    public static string ExplainScoreText(RepoInfo r) =>
        string.Join(" · ", ExplainScore(r).Select(p => $"{p.Label} {p.Points:+#;-#;0}")) + $" = {CalculateScore(r)}" +
        "（说明：候选优先级看星数决定先分析谁；活跃度评分对高星做隐蔽度扣分，越冷门越不易被封）";

    public static string RelativeTime(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return "?";
        if (DateTime.TryParse(iso, null, GitHubDateStyles, out var t))
        {
            var span = DateTime.UtcNow - t;
            if (span.TotalMinutes < 1) return "刚刚";
            if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes}分钟前";
            if (span.TotalHours < 24) return $"{(int)span.TotalHours}小时前";
            if (span.TotalDays < 30) return $"{(int)span.TotalDays}天前";
            return t.ToString("MM-dd");
        }
        return iso.Length > 10 ? iso[..10] : iso;
    }
}
