using System;
using System.IO;

namespace ProxyNodeHub;

/// <summary>
/// 日志持久化存储
/// </summary>
public static class LogStore
{
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ProxyNodeHub", "log.txt");

    // 并发分析时后台线程会同时调 Append；「删除日志」也可能在搜索进行中点击，
    // 与 Append 竞争。文件操作统一串行化，避免 FileShare 冲突导致日志丢失。
    private static readonly object _gate = new();

    /// <summary>日志保存天数（超过则自动清理）</summary>
    public static int SaveDays { get; set; } = 1;

    /// <summary>加载日志（自动清理过期日志）</summary>
    public static string Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(LogPath)) return "";

                // 自动清理过期日志
                var lastWrite = File.GetLastWriteTime(LogPath);
                if ((DateTime.Now - lastWrite).TotalDays > SaveDays)
                {
                    File.Delete(LogPath);
                    return "";
                }

                return File.ReadAllText(LogPath);
            }
            catch { return ""; }
        }
    }

    /// <summary>追加日志到文件</summary>
    public static void Append(string message)
    {
        lock (_gate)
        {
            try
            {
                var dir = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(LogPath, message);
            }
            catch { }
        }
    }

    /// <summary>清空日志</summary>
    public static void Clear()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(LogPath)) File.Delete(LogPath);
            }
            catch { }
        }
    }
}
