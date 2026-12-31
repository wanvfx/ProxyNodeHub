using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ProxyNodeHub;

public static partial class SubscriptionFinder
{
    // 常见订阅文件路径 (Layer 4: 快速探测) - 精简为最高频的 8 个
    private static readonly string[] CommonPaths =
    {
        "sub", "base64.txt", "v2ray.txt", "nodes.txt",
        "clash.yaml", "output/v2ray-base64.txt", "output/clash.yaml", "result/sub"
    };

    /// <summary>
    /// 六层探测机制:
    /// Layer 1: 特征库已知映射 (持久化学习)
    /// Layer 2: 硬编码已知仓库
    /// Layer 3: 仓库分类 + 文件树探测
    /// Layer 4: 常见路径快速探测 (并发执行)
    /// Layer 5: README 订阅链接解析
    /// Layer 6: 兜底候选
    /// </summary>
    public static async Task<List<SubscriptionLink>> FindLinksAsync(
        GitHubService github, string fullName, CancellationToken ct = default,
        Action<string>? log = null, string branch = "main", FeatureLibrary? library = null,
        Action<int>? onInlineNodes = null)
    {
        library ??= FeatureLibrary.Default;
        void Log(string msg) => log?.Invoke(msg);

        var links = new List<SubscriptionLink>();
        var feature = new RepoFeature { FullName = fullName, LastAnalyzed = System.DateTime.Now, AnalysisCount = 1 };

        // 加载已有特征
        var existing = library.Get(fullName);
        if (existing != null)
        {
            feature.AnalysisCount = existing.AnalysisCount + 1;
            feature.KnownSubPaths = existing.KnownSubPaths.ToList();
        }

        // ═══ Layer 0: 用户自定义特征库（repo_mapping / exclude_repo / file_pattern）═══
        var customRules = CustomFeatureLibrary.Pack.Rules.Where(r => r.Enabled).ToList();
        foreach (var rule in customRules.Where(r => r.Type == FeatureRuleType.RepoMapping && r.Repos != null))
        {
            var paths = rule.Repos!.FirstOrDefault(kv => string.Equals(kv.Key, fullName, StringComparison.OrdinalIgnoreCase)).Value;
            if (paths == null || paths.Count == 0) continue;
            Log($"│  [L0] 自定义特征库命中 {paths.Count} 个路径");
            foreach (var path in paths)
            {
                var content = Uri.IsWellFormedUriString(path, UriKind.Absolute)
                    ? await github.GetUrlAsync(path, ct)
                    : await github.GetRawFileAsync(fullName, path, branch, ct);
                if (string.IsNullOrEmpty(content) || content.Length < 50) continue;
                var count = NodeParser.CountNodes(content);
                if (count > 0)
                {
                    links.Add(new SubscriptionLink
                    {
                        Name = path, Url = BuildUrl(fullName, path, branch),
                        Type = DetectType(path), NodeCount = count,
                        IsValid = true, IsAnalyzed = true
                    });
                }
            }
        }
        if (links.Any(l => l.NodeCount > 0))
        {
            feature.TotalNodes = links.Max(l => l.NodeCount);
            feature.IsReliable = true;
            library.Save(feature);
            return links;
        }

        // ═══ Layer 1: 特征库已知映射 (最快, 直接使用已知路径) ═══
        if (feature.KnownSubPaths.Count > 0)
        {
            Log($"│  [L1] 特征库命中 {feature.KnownSubPaths.Count} 个已知路径");
            foreach (var path in feature.KnownSubPaths)
            {
                var content = Uri.IsWellFormedUriString(path, UriKind.Absolute)
                    ? await github.GetUrlAsync(path, ct)
                    : await github.GetRawFileAsync(fullName, path, branch, ct);
                if (string.IsNullOrEmpty(content) || content.Length < 50) continue;
                var count = NodeParser.CountNodes(content);
                if (count > 0)
                {
                    links.Add(new SubscriptionLink
                    {
                        Name = path, Url = BuildUrl(fullName, path, branch),
                        Type = DetectType(path), NodeCount = count,
                        IsValid = true, IsAnalyzed = true
                    });
                }
            }
            if (links.Any(l => l.NodeCount > 0))
            {
                feature.TotalNodes = links.Max(l => l.NodeCount);
                feature.IsReliable = true;
                library.Save(feature);
                return links;
            }
        }

        // ═══ Layer 2: 硬编码已知仓库 (从 JSON 配置动态加载) ═══
        var known = KnownRepoLoader.GetKnownLinks(fullName, branch);
        if (known.Count > 0)
        {
            Log($"│  [L2] 硬编码映射命中 {known.Count} 个链接");
            foreach (var link in known)
            {
                var content = await github.GetUrlAsync(link.Url, ct);
                if (content != null)
                {
                    link.NodeCount = NodeParser.CountNodes(content);
                    link.IsValid = link.NodeCount > 0;
                    link.IsAnalyzed = true;
                }
                else
                {
                    link.NodeCount = -1;
                    link.IsValid = true;
                    link.IsAnalyzed = false;
                }
                links.Add(link);
            }
            if (links.Any(l => l.NodeCount > 0))
            {
                feature.KnownSubPaths = links.Where(l => l.NodeCount > 0)
                    .Select(l => l.Name).ToList();
                feature.TotalNodes = links.Max(l => l.NodeCount);
                feature.IsReliable = true;
                library.Save(feature);
                return links;
            }
        }

        // ═══ Layer 3: 仓库分类 + 文件树探测 ═══
        var fileTree = await github.GetFileTreeAsync(fullName, ct, branch);
        var readme = await github.GetReadmeAsync(fullName, branch, ct);
        var category = RepoClassifier.Classify(fileTree, readme);

        // 用户自定义排除规则（exclude_repo）
        if (customRules.Any(r => r.Type == FeatureRuleType.ExcludeRepo &&
                r.Action == FeatureRuleAction.Skip && MatchesCustomExclude(r.Match, fileTree, readme)))
        {
            Log("│  [L3] 自定义特征库排除该仓库");
            library.Save(feature);
            return links;
        }

        // 非节点仓库 → 返回空
        if (category == RepoCategory.NotNodeRepo)
        {
            Log($"│  [L3] 分类结果: 非节点仓库 (工具/面板项目), 跳过");
            feature.Category = RepoCategory.NotNodeRepo;
            library.Save(feature);
            return new List<SubscriptionLink>();
        }

        // 从文件树探测候选节点文件 (并发执行, 最多 5 个结果)
        if (fileTree.Count > 0)
        {
            var candidates = GetCandidateFiles(fileTree);
            foreach (var rule in customRules.Where(r => r.Type == FeatureRuleType.FilePattern))
            {
                var matched = fileTree.Where(f => MatchesCustomFilePattern(rule.Match, f)).Take(8).ToList();
                foreach (var m in matched)
                    if (!candidates.Contains(m)) candidates.Add(m);
            }
            Log($"│  [L3] 文件树: {fileTree.Count} 个文件, 筛选出 {candidates.Count} 个候选 (并发探测)");
            var l3Links = new List<SubscriptionLink>();
            using var l3Semaphore = new SemaphoreSlim(4, 4);
            var l3Tasks = candidates
                .Where(path => !links.Any(l => l.Name == path))
                .Select(async path =>
                {
                    await l3Semaphore.WaitAsync(ct);
                    try
                    {
                        var content = await github.GetRawFileAsync(fullName, path, branch, ct);
                        if (string.IsNullOrEmpty(content) || content.Length < 50) return null;
                        var count = NodeParser.CountNodes(content);
                        if (count <= 0) return null;
                        return new SubscriptionLink
                        {
                            Name = path, Url = BuildUrl(fullName, path, branch),
                            Type = DetectType(path), NodeCount = count,
                            IsValid = true, IsAnalyzed = true
                        };
                    }
                    finally { l3Semaphore.Release(); }
                });

            var l3Results = await Task.WhenAll(l3Tasks);
            l3Links = l3Results.Where(r => r != null).Cast<SubscriptionLink>().Take(5).ToList();
            links.AddRange(l3Links);

            if (links.Any(l => l.NodeCount > 0))
            {
                feature.KnownSubPaths = links.Where(l => l.NodeCount > 0)
                    .Select(l => l.Name).ToList();
                feature.TotalNodes = links.Max(l => l.NodeCount);
                feature.IsReliable = true;
                library.Save(feature);
                return links;
            }
        }

        // ═══ Layer 4: 常见路径快速探测 (并发执行, 最多 5 个结果) ═══
        Log($"│  [L4] 并发探测 {CommonPaths.Length} 个常见路径...");
        var l4Links = new List<SubscriptionLink>();
        using var l4Semaphore = new SemaphoreSlim(4, 4);
        var l4Tasks = CommonPaths
            .Where(path => !links.Any(l => l.Name == path))
            .Select(async path =>
            {
                await l4Semaphore.WaitAsync(ct);
                try
                {
                    var content = await github.GetRawFileAsync(fullName, path, branch, ct);
                    if (string.IsNullOrEmpty(content) || content.Length < 50) return null;
                    var count = NodeParser.CountNodes(content);
                    if (count <= 0) return null;
                    return new SubscriptionLink
                    {
                        Name = path, Url = BuildUrl(fullName, path, branch),
                        Type = DetectType(path), NodeCount = count,
                        IsValid = true, IsAnalyzed = true
                    };
                }
                finally { l4Semaphore.Release(); }
            });

        var l4Results = await Task.WhenAll(l4Tasks);
        l4Links = l4Results.Where(r => r != null).Cast<SubscriptionLink>().Take(5).ToList();
        links.AddRange(l4Links);

        if (links.Any(l => l.NodeCount > 0))
        {
            feature.KnownSubPaths = links.Where(l => l.NodeCount > 0)
                .Select(l => l.Name).ToList();
            feature.TotalNodes = links.Max(l => l.NodeCount);
            feature.IsReliable = true;
            library.Save(feature);
            return links;
        }

        // ═══ Layer 5: README 订阅链接解析 ═══
        Log($"│  [L5] 解析 README 中的订阅链接...");
        var readmeLinks = await ParseReadmeLinks(github, readme, ct);
        var inlineCount = CountInlineNodes(readme);
        if (inlineCount > 0)
        {
            onInlineNodes?.Invoke(inlineCount);
            feature.TotalNodes = Math.Max(feature.TotalNodes, inlineCount);
            Log($"│  [L5] README 内嵌节点: {inlineCount} 个");
        }
        if (readmeLinks.Count > 0)
            Log($"│  [L5] README 中找到 {readmeLinks.Count} 个有效链接");
        foreach (var link in readmeLinks)
        {
            if (links.Any(l => l.Url == link.Url)) continue;
            links.Add(link);
            if (links.Count >= 5) break;
        }
        if (links.Any(l => l.NodeCount > 0))
        {
            feature.Category = RepoCategory.LinkAggregator;
            feature.TotalNodes = Math.Max(feature.TotalNodes, links.Max(l => l.NodeCount));
            library.Save(feature);
            return links;
        }

        // ═══ Layer 6: 兜底候选 (未验证) ═══
        if (links.Count == 0)
        {
            foreach (var path in new[] { "sub", "base64.txt" })
            {
                links.Add(new SubscriptionLink
                {
                    Name = path, Url = BuildUrl(fullName, path, branch),
                    Type = "Base64", NodeCount = -1,
                    IsValid = true, IsAnalyzed = false
                });
            }
        }

        library.Save(feature);
        return links;
    }

    public static int CountInlineNodes(string? readme)
    {
        if (string.IsNullOrWhiteSpace(readme)) return 0;
        var text = readme.Length > 1_000_000 ? readme[..1_000_000] : readme;
        var nodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match block in Regex.Matches(text, @"```[^\n]*\n([\s\S]*?)```"))
            AddNodes(nodes, block.Groups[1].Value);
        text = Regex.Replace(text, @"```[^\n]*\n[\s\S]*?```", " ");
        foreach (Match match in Regex.Matches(text,
                     @"(?i)(?:vmess|vless|trojan|ss|ssr|hy2|hysteria2|hysteria|tuic|anytls)://[^\s<>""']+"))
        {
            var line = match.Value.TrimEnd('.', ',', ';', ')', ']', '}');
            if (NodeParser.CountNodes(line) == 1) AddNode(nodes, line);
        }
        foreach (Match match in Regex.Matches(text, @"[A-Za-z0-9+/_\-]{80,}={0,2}"))
            AddNodes(nodes, match.Value);
        return nodes.Count;
    }

    private static void AddNodes(HashSet<string> nodes, string content)
    {
        foreach (var line in NodeParser.SplitNodeLines(content))
        {
            AddNode(nodes, line);
            if (nodes.Count >= 10_000) return;
        }
    }

    private static void AddNode(HashSet<string> nodes, string line)
    {
        var fingerprint = NodeFingerprint.Create(line);
        if (fingerprint != null && nodes.Count < 10_000) nodes.Add(fingerprint);
    }

    /// <summary>解析 README 中的 raw.githubusercontent.com 订阅链接</summary>
    internal static async Task<List<SubscriptionLink>> ParseReadmeLinks(
        GitHubService github, string? readme, CancellationToken ct)
    {
        var result = new List<SubscriptionLink>();
        if (string.IsNullOrEmpty(readme) || readme.Length < 50) return result;

        var candidates = new List<(Regex Regex, int PathGroup)>
        {
            (new Regex(@"https?://raw\.githubusercontent\.com/([a-zA-Z0-9_.-]+/[a-zA-Z0-9_.-]+)/([a-zA-Z0-9_.-]+)/([^\s\)\]""'<>,;]+)",
                RegexOptions.IgnoreCase), 3)
        };
        if (github.ExternalSources.AllowGist)
            candidates.Add((new Regex(@"https://gist\.githubusercontent\.com/([a-zA-Z0-9_.-]+)/([a-zA-Z0-9]+)/raw/([a-zA-Z0-9_.-]+)/([^\s\)\]""'<>,;]+)",
                RegexOptions.IgnoreCase), 4));
        if (github.ExternalSources.AllowJsDelivr)
            candidates.Add((new Regex(@"https://(?:cdn|fastly|testingcf)\.jsdelivr\.net/gh/([a-zA-Z0-9_.-]+)/([a-zA-Z0-9_.-]+)@([a-zA-Z0-9_.-]+)/([^\s\)\]""'<>,;]+)",
                RegexOptions.IgnoreCase), 4));
        if (github.ExternalSources.AllowGitLab)
            candidates.Add((new Regex(@"https://gitlab\.com/([a-zA-Z0-9_.-]+)/([a-zA-Z0-9_.-]+)/-/raw/([a-zA-Z0-9_.-]+)/([^\s\)\]""'<>,;]+)",
                RegexOptions.IgnoreCase), 4));
        if (github.ExternalSources.AllowCodeberg)
            candidates.Add((new Regex(@"https://codeberg\.org/([a-zA-Z0-9_.-]+)/([a-zA-Z0-9_.-]+)/raw/branch/([a-zA-Z0-9_.-]+)/([^\s\)\]""'<>,;]+)",
                RegexOptions.IgnoreCase), 4));

        var seen = new HashSet<string>();
        foreach (var candidate in candidates)
        {
            foreach (Match match in candidate.Regex.Matches(readme))
            {
            var url = match.Value.TrimEnd('.', ')');
            if (seen.Contains(url)) continue;
            seen.Add(url);

            var path = match.Groups[candidate.PathGroup].Value;
            if (IsNonNodeFile(path)) continue;

            var content = await github.GetUrlAsync(url, ct);
            if (string.IsNullOrEmpty(content) || content.Length < 50) continue;

            var count = NodeParser.CountNodes(content);
            if (count <= 0) continue;

            result.Add(new SubscriptionLink
            {
                Name = path,
                Url = url, Type = DetectType(path),
                NodeCount = count, IsValid = true, IsAnalyzed = true
            });
                if (result.Count >= 5) return result;
            }
        }

        return result;
    }

    private static bool IsNonNodeFile(string path)
    {
        var lower = path.ToLower();
        return lower.EndsWith(".png") || lower.EndsWith(".jpg") || lower.EndsWith(".gif") ||
               lower.EndsWith(".svg") || lower.EndsWith(".ico") || lower.EndsWith(".md") ||
               lower.EndsWith(".lock") || lower.EndsWith(".sum") || lower.EndsWith(".mod") ||
               lower.EndsWith(".gitignore") || lower.EndsWith(".gitattributes") ||
               lower.Contains("license") || lower.Contains("changelog") ||
               lower.Contains("dockerfile") || lower.Contains("makefile");
    }

    private static string DetectType(string path)
    {
        var lower = path.ToLower();
        if (lower.Contains("clash")) return "Clash";
        if (lower.Contains("singbox") || lower.Contains("sing-box")) return "Singbox";
        return "Base64";
    }

    private static string BuildUrl(string fullName, string path, string branch)
    {
        var b = string.IsNullOrEmpty(branch) ? "main" : branch;
        return Uri.IsWellFormedUriString(path, UriKind.Absolute) ? path : GitHubService.RawUrl(fullName, path, b);
    }

    /// <summary>自定义 file_pattern 规则：扩展名与关键词任一匹配、且不命中排除词。</summary>
    internal static bool MatchesCustomFilePattern(FeatureMatch match, string path)
    {
        var lower = path.ToLowerInvariant();
        if (match.Exclude.Any(e => !string.IsNullOrEmpty(e) && lower.Contains(e.ToLowerInvariant()))) return false;
        var hasExt = match.Extensions.Count > 0;
        var hasKw = match.Keywords.Count > 0;
        if (!hasExt && !hasKw) return false;
        var extOk = !hasExt || match.Extensions.Any(e => lower.EndsWith(e.ToLowerInvariant()));
        var kwOk = !hasKw || match.Keywords.Any(k => lower.Contains(k.ToLowerInvariant()));
        return extOk && kwOk;
    }

    /// <summary>自定义 exclude_repo 规则：文件/README 条件全部满足才排除。</summary>
    internal static bool MatchesCustomExclude(FeatureMatch match, List<string> fileTree, string? readme)
    {
        var hasCondition = match.HasFiles.Count > 0 || match.ReadmeContains.Count > 0 || match.NotReadmeContains.Count > 0;
        if (!hasCondition) return false;
        if (match.HasFiles.Count > 0)
        {
            foreach (var file in match.HasFiles)
            {
                var name = file.ToLowerInvariant();
                if (!fileTree.Any(f =>
                    string.Equals(f, file, StringComparison.OrdinalIgnoreCase) ||
                    f.EndsWith("/" + file, StringComparison.OrdinalIgnoreCase) ||
                    f.ToLowerInvariant().EndsWith(name)))
                    return false;
            }
        }
        var text = readme ?? "";
        if (match.ReadmeContains.Count > 0 &&
            !match.ReadmeContains.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (match.NotReadmeContains.Count > 0 &&
            match.NotReadmeContains.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase)))
            return false;
        return true;
    }
}
