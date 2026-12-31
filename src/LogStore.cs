using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace ProxyNodeHub;

/// <summary>
/// 日志持久化存储
/// </summary>
public static class LogStore
{
    /// <summary>测试用路径覆盖；为空时使用默认 AppData 路径。</summary>
    internal static string? PathOverride;

    private static string LogPath => PathOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ProxyNodeHub", "log.txt");

    // 并发分析时后台线程会同时调 Append；「删除日志」也可能在搜索进行中点击，
    // 与 Append 竞争。文件操作统一串行化，避免 FileShare 冲突导致日志丢失。
    private static readonly object _gate = new();
    // 日志先写入内存缓冲，达到阈值或定时器触发时批量落盘，避免每条日志同步 IO。
    private static readonly StringBuilder _buffer = new();
    private const int FlushThreshold = 8192;
    private static readonly System.Threading.Timer _flushTimer = new(_ => Flush(), null, 500, 500);

    /// <summary>日志保存天数（超过则自动清理）</summary>
    public static int SaveDays { get; set; } = 1;

    /// <summary>加载日志（按每行内容时间戳清理过期日志，避免持续写入导致文件无限增长）</summary>
    public static string Load()
    {
        lock (_gate)
        {
            FlushLocked();
            try
            {
                if (!File.Exists(LogPath)) return "";

                var cutoff = DateTime.Now.AddDays(-Math.Max(1, SaveDays));
                var lines = File.ReadAllLines(LogPath);
                var kept = new List<string>(lines.Length);
                foreach (var line in lines)
                {
                    // 旧格式（无日期）无法判断时间，按过期处理，避免永久残留
                    if (TryParseTimestamp(line, out var at) && at >= cutoff)
                        kept.Add(line);
                }
                if (kept.Count == 0)
                {
                    File.Delete(LogPath);
                    return "";
                }
                var text = string.Join(Environment.NewLine, kept) + Environment.NewLine;
                if (kept.Count != lines.Length)
                    File.WriteAllText(LogPath, text);
                return text;
            }
            catch { return ""; }
        }
    }

    /// <summary>解析行首时间戳 [yyyy-MM-dd HH:mm:ss]。</summary>
    internal static bool TryParseTimestamp(string line, out DateTime at)
    {
        at = default;
        if (line.Length < 22 || line[0] != '[') return false;
        var end = line.IndexOf(']');
        if (end < 0) return false;
        return DateTime.TryParseExact(line[1..end], "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
    }

    /// <summary>追加日志到文件</summary>
    public static void Append(string message)
    {
        lock (_gate)
        {
            _buffer.Append(message);
            if (_buffer.Length >= FlushThreshold) FlushLocked();
        }
    }

    /// <summary>把缓冲中的日志立即写入文件。</summary>
    public static void Flush()
    {
        lock (_gate) FlushLocked();
    }

    private static void FlushLocked()
    {
        if (_buffer.Length == 0) return;
        try
        {
            var dir = Path.GetDirectoryName(LogPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.AppendAllText(LogPath, _buffer.ToString());
        }
        catch { }
        finally { _buffer.Clear(); }
    }

    /// <summary>清空日志</summary>
    public static void Clear()
    {
        lock (_gate)
        {
            _buffer.Clear();
            try
            {
                if (File.Exists(LogPath)) File.Delete(LogPath);
            }
            catch { }
        }
    }
}
