namespace ProxyNodeHub;

/// <summary>集中管理的运行时上限与超时常量，避免魔法数字散落在各处。</summary>
public static class Limits
{
    /// <summary>单轮发现任务的总超时时间。</summary>
    public static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(15);

    /// <summary>内存日志队列上限。</summary>
    public const int MaxWorkerLogs = 200;

    /// <summary>历史运行记录保留条数（含本轮）。</summary>
    public const int MaxHistoryRuns = 20;

    /// <summary>快照新鲜度阈值（小时）。</summary>
    public const int SnapshotFreshHours = 25;

    /// <summary>下载缓存条目上限，超出时逐项淘汰最旧的条目。</summary>
    public const int DownloadCacheMaxEntries = 256;

    /// <summary>下载缓存单次淘汰的条目数。</summary>
    public const int DownloadCacheEvictCount = 64;
}
