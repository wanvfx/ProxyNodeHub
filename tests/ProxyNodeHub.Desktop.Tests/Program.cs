using System.Reflection;
using System.Windows.Forms;
using ProxyNodeHub;

internal static class Program
{
    [STAThread]
    private static async Task Main()
    {
        var root = Directory.CreateTempSubdirectory("proxynodehub-desktop-tests-").FullName;
        SpeedTestConfig.RootDirOverride = Path.Combine(root, "subcheck");
        SpeedTestConfig.KernelPathOverride = Path.Combine(SpeedTestConfig.RootDirOverride, "subs-check.exe");
        try
        {
            CheckConfigRoundTrip();
            CheckModernButtonAccessibility();
            CheckExtraSourceDefinitions();
            await CheckRunnerSessionAndHistory();
            await CheckKernelInstallGate();
            CheckDiskFailure();
            CheckCountryFilter();
        CheckSpeedPanelState();
        var defaults = new AppSettings();
        Check(!defaults.EnableGist && !defaults.EnableJsDelivr && !defaults.EnableGitLab && !defaults.EnableCodeberg,
            "Desktop external sources are disabled by default");
        using (var about = new AboutDialog())
        {
            var expected = "v" + typeof(AboutDialog).Assembly
                .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
            Check(Controls(about).OfType<Label>().Any(label => label.Text == expected),
                "About dialog displays the current assembly version");
        }
        Check(MainForm.SourceHealthRank("valid") > MainForm.SourceHealthRank("unknown") &&
            MainForm.SourceHealthRank("unknown") > MainForm.SourceHealthRank("invalid"),
            "Desktop source health sort order");
        Check(KernelDialog.ShouldApplyMissingKernelDir(DialogResult.Yes) &&
            !KernelDialog.ShouldApplyMissingKernelDir(DialogResult.No) &&
            !KernelDialog.ShouldApplyMissingKernelDir(DialogResult.OK) &&
            !KernelDialog.ShouldApplyMissingKernelDir(DialogResult.Cancel),
            "Kernel directory confirmation applies only when the user picks Yes");
        var gridRepo = new RepoInfo
        {
            FullName = "fixture/grid", Stars = 12, LastPush = DateTime.UtcNow.ToString("O"),
            DaysInactive = 0, CommitsLast7Days = 5, AgeDays = 100, ProcessingType = "自动处理",
            Score = 80, TotalNodes = 42, SourceStatus = "valid"
        };
        gridRepo.Links.Add(new SubscriptionLink { Name = "sub", Url = "https://example.test/sub" });
        var rowValues = MainForm.BuildRowValues(gridRepo, null);
        Check(rowValues.Length == 13, "Desktop grid row supplies one value per column (13)");
        Check(rowValues[3] is "活跃中" && rowValues[4] is "● 有效" && rowValues[5] is "5",
            "Desktop grid columns align: Status, Health, Commits");
        Check(rowValues[6] is "100" && rowValues[7] is "自动处理" && rowValues[8] is "80" &&
            rowValues[9] is "42" && rowValues[10] is "1",
            "Desktop grid columns align: Age, Processing, Score, Nodes, Links");
        Check(rowValues[11] is "—" && rowValues[12] is "—",
            "Desktop grid columns align: Usable, AvgSpeed placeholders");
        Check(MainForm.HealthText(new RepoInfo { SourceStatus = "invalid" }) == "● 失效" &&
            MainForm.HealthText(new RepoInfo { SourceStatus = "unknown" }) == "● 未知",
            "Desktop source health text mapping");
        var survivalRepo = new RepoInfo
        {
            SourceStatus = "valid", SourceChecks = 4, SourceValidChecks = 3,
            SourceValidSince = DateTimeOffset.UtcNow.AddDays(-2).AddMinutes(-5)
        };
        Check(MainForm.SourceSurvivalText(survivalRepo).Contains("连续有效 2 天") &&
            MainForm.SourceSurvivalText(survivalRepo).Contains("存活率 75%") &&
            MainForm.SourceSurvivalText(survivalRepo).Contains("3/4"),
            "Desktop source survival tooltip shows uptime, rate and counts");
        Check(MainForm.SourceSurvivalText(new RepoInfo()).Contains("尚无存活统计"),
            "Desktop source survival tooltip handles untracked repos");
        var qualityNode = new SpeedTestNode
        {
            Name = "fixture", Speed = 2048,
            Media = [new MediaTag { Platform = "netflix", Tag = "NF" }]
        };
        Check(qualityNode.QualityScore == 52 && new SpeedTestNode().QualityScore == 0,
            "SpeedTestNode exposes node quality score");
        var latencyNode = new SpeedTestNode
        {
            Name = "latency", Speed = 2048,
            Details = [new NodeDetail { K = "延迟", V = "150ms" }]
        };
        Check(latencyNode.LatencyMs == 150 && latencyNode.QualityScore == 53,
            "SpeedTestNode parses latency and applies extended quality score");
        var intelNode = new SpeedTestNode { IpRisk = "IP 风险 23%", IpOrg = "Chinanet Jiangsu" };
        Check(intelNode.FraudScore == 23 && intelNode.IpCategory == IpCategory.Residential &&
            intelNode.IpIntelLabel.Contains("家宽") && intelNode.IpIntelLabel.Contains("欺诈分 23"),
            "SpeedTestNode exposes residential classification and fraud score");
        var detailNode = new SpeedTestNode { Details = [new NodeDetail { K = "ASN", V = "AS14061 DigitalOcean" }] };
        Check(detailNode.IpCategory == IpCategory.Datacenter,
            "SpeedTestNode classifies datacenter from details org");
        CheckLogStoreCleanup(root);
        CheckSearchHistoryConcurrency(root);
        CheckSpeedTestStoreConcurrency(root);
        CheckKernelRollback(root);
        CheckSettingsErrorObservability(root);
            Console.WriteLine("Desktop regression checks passed.");
        }
        finally
        {
            SpeedTestConfig.RootDirOverride = null;
            SpeedTestConfig.KernelPathOverride = null;
            Directory.Delete(root, recursive: true);
        }
    }

    private static void CheckConfigRoundTrip()
    {
        const string yaml = """
            # user comment stays
            concurrent: 20
            listen-port: 0.0.0.0:8199
            unknown-future-key: keep-me
            sub-urls:
              - https://example.test/old
            """;
        var updated = SpeedTestConfig.SetScalar(yaml, SpeedTestConfig.KeyListenPort, "127.0.0.1:19090");
        updated = SpeedTestConfig.SetStringList(updated, SpeedTestConfig.KeySubUrls,
            ["https://example.test/a", "https://example.test/b"]);
        Check(SpeedTestConfig.GetScalar(updated, SpeedTestConfig.KeyListenPort) == "127.0.0.1:19090",
            "Managed scalar replacement");
        Check(updated.Contains("# user comment stays") && updated.Contains("unknown-future-key: keep-me"),
            "Unknown keys and comments survive session generation");
        Check(updated.Contains("https://example.test/a") && updated.Contains("https://example.test/b"),
            "Managed string list replacement");
        var withComment = "concurrent: 20\n# top-level comment\nfilter: custom\n";
        var commentBlock = SpeedTestConfig.GetBlock(withComment, "concurrent");
        Check(commentBlock != null && commentBlock.Contains("# top-level comment") &&
            !commentBlock.Contains("filter: custom"),
            "GetBlock keeps top-level comment lines inside the block");
    }

    private static void CheckModernButtonAccessibility()
    {
        // async Main 的续体在线程池（MTA）上运行，而 WinForms 无障碍对象需要 STA。
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var button = new ModernButton { Text = "测试按钮" };
                var acc = button.AccessibilityObject;
                Check(acc.Role == AccessibleRole.PushButton, "ModernButton exposes the PushButton accessible role");
                Check(acc.Name == "测试按钮", "ModernButton accessible name follows its Text");
                Check(!string.IsNullOrEmpty(acc.DefaultAction), "ModernButton exposes a default action");
                var clicked = 0;
                button.Click += (_, _) => clicked++;
                acc.DoDefaultAction();
                Check(clicked == 1, "ModernButton default action raises Click");
                button.Enabled = false;
                acc.DoDefaultAction();
                Check(clicked == 1, "Disabled ModernButton ignores the default action");
                button.Enabled = true;
                button.PerformClick();
                Check(clicked == 2, "ModernButton.PerformClick raises Click");
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(10))) throw new Exception("ModernButton accessibility test timed out");
        if (error is not null) throw error;
    }

    private static void CheckExtraSourceDefinitions()
    {
        Check(MainForm.ExtraSourceKeys.SequenceEqual(["Gist", "JsDelivr", "GitLab", "Codeberg"]),
            "Extra subscription sources keep the expected order and keys");
        Check(MainForm.AllExtraSourcesDisabledByDefault(),
            "All extra subscription sources are disabled by default");
    }

    private static void CheckSettingsErrorObservability(string root)
    {
        var settingsPath = Path.Combine(root, "settings-invalid.json");
        var logPath = Path.Combine(root, "settings-log.txt");
        AppSettings.PathOverride = settingsPath;
        LogStore.PathOverride = logPath;
        try
        {
            File.WriteAllText(settingsPath, "{ not valid json");
            AppSettings.Invalidate();
            var loaded = AppSettings.Load();
            Check(loaded.RepoCount == 30 && !string.IsNullOrEmpty(AppSettings.LastError),
                "Invalid settings file falls back to defaults and records the error");
            AppSettings.Invalidate();
            var ok = AppSettings.Load();
            ok.RepoCount = 31;
            ok.Save();
            Check(string.IsNullOrEmpty(AppSettings.LastError) && File.Exists(settingsPath) &&
                File.ReadAllText(settingsPath).Contains("31", StringComparison.Ordinal),
                "Saving settings clears the recorded error and writes the file");
        }
        finally
        {
            AppSettings.PathOverride = null;
            AppSettings.Invalidate();
            LogStore.PathOverride = null;
        }
    }

    private static void CheckKernelRollback(string root)
    {
        var previous = SpeedTestConfig.KernelPathOverride;
        var dir = Path.Combine(root, "rollback");
        Directory.CreateDirectory(dir);
        var kernel = Path.Combine(dir, "subs-check.exe");
        var bak = kernel + ".bak";
        var previousCopy = kernel + ".rollback";
        try
        {
            SpeedTestConfig.KernelPathOverride = kernel;
            File.WriteAllText(kernel, "current-kernel");
            File.WriteAllText(bak, "backup-kernel");
            Check(SubCheckKernel.Rollback(), "Kernel rollback succeeds when a backup exists");
            Check(File.ReadAllText(kernel) == "backup-kernel" && !File.Exists(bak) && !File.Exists(previousCopy),
                "Kernel rollback restores backup and cleans temporary copy");

            // 还原失败场景：目标位置被目录占用，Rollback 应返回 false 且不丢备份
            File.Delete(kernel);
            Directory.CreateDirectory(kernel);
            File.WriteAllText(bak, "backup-kernel-2");
            Check(!SubCheckKernel.Rollback() && File.Exists(bak) && File.ReadAllText(bak) == "backup-kernel-2",
                "Kernel rollback failure keeps the backup intact");
            Directory.Delete(kernel);
        }
        finally
        {
            SpeedTestConfig.KernelPathOverride = previous;
        }
    }

    private static void CheckSpeedTestStoreConcurrency(string root)
    {
        var path = Path.Combine(root, "speed-stats.json");
        SpeedTestStore.PathOverride = path;
        try
        {
            SpeedTestStore.Clear();
            var failures = 0;
            Parallel.For(0, 40, i =>
            {
                try
                {
                    SpeedTestStore.ApplyRounds(
                    [
                        new SpeedTestStore.RepoRound { FullName = $"fixture/repo-{i}", Total = 10, Alive = 8, Pass = 5, AvgKbps = 1024, BestKbps = 2048 }
                    ]);
                    _ = SpeedTestStore.Get($"fixture/repo-{i}");
                    _ = SpeedTestStore.All.Count();
                    _ = SpeedTestStore.SortScore($"fixture/repo-{i}");
                }
                catch { Interlocked.Increment(ref failures); }
            });
            Check(failures == 0, "Concurrent speed-test store access does not throw");
            Check(SpeedTestStore.All.Count() == 40 && SpeedTestStore.Get("fixture/repo-0")?.PassNodes == 5,
                "Concurrent speed-test store writes keep all entries");
            SpeedTestStore.Clear();
        }
        finally
        {
            SpeedTestStore.PathOverride = null;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    private static void CheckSearchHistoryConcurrency(string root)
    {
        var path = Path.Combine(root, "searched-repos.json");
        SearchHistory.PathOverride = path;
        try
        {
            SearchHistory.Clear();
            var failures = 0;
            Parallel.For(0, 40, i =>
            {
                try
                {
                    SearchHistory.AddRepos([$"fixture/repo-{i}"], 1);
                    _ = SearchHistory.IsExcluded($"fixture/repo-{i}");
                    _ = SearchHistory.GetExcludedCount();
                }
                catch { Interlocked.Increment(ref failures); }
            });
            Check(failures == 0, "Concurrent search history access does not throw");
            Check(SearchHistory.IsExcluded("fixture/repo-0") &&
                SearchHistory.GetExcludedCount() == 40,
                "Concurrent search history writes keep all entries");
            SearchHistory.Clear();
            Check(SearchHistory.GetExcludedCount() == 0, "Search history clear resets entries");
        }
        finally
        {
            SearchHistory.PathOverride = null;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    private static void CheckLogStoreCleanup(string root)
    {
        var path = Path.Combine(root, "log-cleanup.txt");
        LogStore.PathOverride = path;
        try
        {
            var old = DateTime.Now.AddDays(-5).ToString("yyyy-MM-dd HH:mm:ss");
            var recent = DateTime.Now.AddMinutes(-1).ToString("yyyy-MM-dd HH:mm:ss");
            File.WriteAllText(path,
                $"[{old}] old line{Environment.NewLine}" +
                $"[{recent}] recent line{Environment.NewLine}" +
                $"[12:34:56] legacy line without date{Environment.NewLine}");
            LogStore.SaveDays = 1;
            var loaded = LogStore.Load();
            Check(loaded.Contains("recent line") && !loaded.Contains("old line") &&
                !loaded.Contains("legacy line without date"),
                "Log cleanup drops expired and undated lines by content timestamp");
            var rewritten = File.ReadAllText(path);
            Check(rewritten.Contains("recent line") && !rewritten.Contains("old line"),
                "Log cleanup rewrites the log file without expired lines");
        Check(!LogStore.TryParseTimestamp("[12:34:56] no date", out _) &&
            LogStore.TryParseTimestamp($"[{recent}] ok", out _),
            "Log timestamp parser requires the full date prefix");
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        LogStore.Append($"[{stamp}] buffered line{Environment.NewLine}");
        LogStore.Flush();
        Check(File.ReadAllText(path).Contains("buffered line"),
            "LogStore.Flush persists buffered lines");
        LogStore.Append($"[{stamp}] load-flushed line{Environment.NewLine}");
        Check(LogStore.Load().Contains("load-flushed line"),
            "LogStore.Load flushes pending buffered lines");
        }
        finally
        {
            LogStore.PathOverride = null;
            LogStore.SaveDays = 1;
        }
    }

    private static async Task CheckRunnerSessionAndHistory()
    {
        SpeedTestConfig.EnsureDirs();
        SpeedTestConfig.WriteConfig("concurrent: 20\nunknown-future-key: keep-me\nfilter: custom-filter\n");
        using var runner = new SpeedTestRunner();
        await runner.PrepareAsync(["https://example.test/sub"], false, 0);
        var session = File.ReadAllText(SpeedTestConfig.SessionPath);
        Check(session.Contains($"127.0.0.1:{runner.Port}") && session.Contains(runner.ApiKey),
            "Session binds loopback and uses the generated API key");
        Check(session.Contains("https://example.test/sub") && session.Contains("unknown-future-key: keep-me"),
            "Session preserves user configuration and sources");
        Check(session.Contains("filter: custom-filter"), "Default export country preserves the configured filter");
        await runner.PrepareAsync(["https://example.test/sub"], false, 0, "US");
        session = File.ReadAllText(SpeedTestConfig.SessionPath);
        Check(session.Contains("filter:\n  - \"(^|[^A-Za-z])US([^A-Za-z]|$)\"") &&
            session.Contains("rename-node: true"),
            "US export writes the country filter and enables geographic naming");

        runner.SaveRound(new SpeedTestSnapshot
        {
            CheckedAt = DateTime.Now,
            SpeedTest = true,
            Nodes =
            [
                new() { BaseName = "passed", Type = "vless", Server = "pass.example", Port = "443", Speed = 1000 },
                new() { BaseName = "failed", Type = "vless", Server = "fail.example", Port = "443", Speed = 0 }
            ]
        });
        Check(runner.ListSnapshots().Count == 1, "Round snapshot is persisted");
        var history = runner.BuildHistoryMerged(3);
        Check(history.Contains("pass.example") && !history.Contains("fail.example"),
            "History reinjection only includes passed nodes");
        await runner.PrepareAsync(["https://example.test/sub"], false, 2);
        for (var i = 0; i < 3; i++)
            runner.SaveRound(new SpeedTestSnapshot
            {
                CheckedAt = DateTime.Now,
                SpeedTest = true,
                Nodes = [new() { BaseName = $"kept-{i}", Type = "vless", Server = $"kept{i}.example", Port = "443", Speed = 1000 }]
            });
        Check(runner.ListSnapshots().Count == 2 && runner.KeepRounds == 2,
            "SaveRound prunes snapshots using the configured keep-rounds");
    }

    private static async Task CheckKernelInstallGate()
    {
        SpeedTestConfig.EnsureDirs();
        File.WriteAllText(SpeedTestConfig.KernelPathOverride!, "old-kernel");
        var gate = (SemaphoreSlim)typeof(SubCheckKernel)
            .GetField("InstallGate", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var failed = false;
        try
        {
            await SubCheckKernel.InstallAsync(new SubCheckKernel.ReleaseInfo
            {
                Version = "synthetic",
                DownloadUrl = "http://127.0.0.1:1/sub.zip",
                ChecksumsUrl = ""
            }, _ => { }, CancellationToken.None);
        }
        catch { failed = true; }
        Check(failed && File.Exists(SpeedTestConfig.KernelPathOverride) && gate.CurrentCount == 1,
            "Failed kernel installation preserves the old binary and releases the install gate");
    }

    private static void CheckDiskFailure()
    {
        var blocked = Path.Combine(Path.GetTempPath(), "pnh-blocked-" + Guid.NewGuid().ToString("n"));
        File.WriteAllText(blocked, "not-a-directory");
        var previous = SpeedTestConfig.RootDirOverride;
        try
        {
            SpeedTestConfig.RootDirOverride = blocked;
            var failed = false;
            try { SpeedTestConfig.WriteConfig("concurrent: 1\n"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
            Check(failed, "Configuration disk failures remain observable");
        }
        finally
        {
            SpeedTestConfig.RootDirOverride = previous;
            File.Delete(blocked);
        }
    }

    private static void CheckCountryFilter()
    {
        var panel = new SpeedResultPanel();
        panel.SetNodes(
        [
            new() { BaseName = "US fast", Country = "US", Server = "us.example", Port = "443", Speed = 1000 },
            new() { BaseName = "US slow", Country = "us", Server = "us2.example", Port = "443", Speed = 0 },
            new() { BaseName = "JP fast", Country = "JP", Server = "jp.example", Port = "443", Speed = 500 },
            new() { BaseName = "Unknown", Country = null, Server = "unknown.example", Port = "443", Speed = 0 }
        ]);
        var combo = Field<ComboBox>(panel, "_cmbCountry");
        var list = Field<Panel>(panel, "_listHost");
        var onlyPassed = Field<CheckBox>(panel, "_chkOnlyPassed");
        Check(combo.Items.Contains("全部地区") && combo.Items.Contains("未知地区") &&
            combo.Items.Contains("US") && combo.Items.Contains("JP"), "Country options");
        Check(list.Controls.Count == 4, "All nodes");
        combo.SelectedItem = "US";
        Check(list.Controls.Count == 2, "US filter");
        onlyPassed.Checked = true;
        Check(list.Controls.Count == 1, "US plus passed");
        combo.SelectedItem = "未知地区";
        Check(list.Controls.Count == 1, "Unknown plus passed");
        onlyPassed.Checked = false;
        Check(list.Controls.Count == 1, "Unknown filter");
        panel.SetNodes([]);
        Check(list.Controls[0] is Label { Text: "尚未测速" }, "Zero-node empty state");
    }

    private static void CheckSpeedPanelState()
    {
        var panel = new SpeedTestPanel();
        var starting = typeof(SpeedTestPanel).GetField("_starting", BindingFlags.NonPublic | BindingFlags.Instance)!;
        starting.SetValue(panel, true);
        Check(panel.Running, "Starting state is exposed as running");
        starting.SetValue(panel, false);
        Check(!panel.Running, "Idle state is exposed as stopped");
    }

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static IEnumerable<Control> Controls(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Controls(child)) yield return nested;
        }
    }
}
