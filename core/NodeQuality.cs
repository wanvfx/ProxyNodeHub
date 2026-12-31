namespace ProxyNodeHub;

/// <summary>
/// 节点层质量评分（0-100）：速度 70% + 媒体解锁 20% + 存活 10%。
/// 与仓库层活跃度评分（GitHubAnalyzer.CalculateScore）互补。
/// </summary>
public static class NodeQuality
{
    /// <summary>4 MB/s 视为速度满分。</summary>
    public const int FullSpeedKbps = 4096;

    /// <summary>解锁 3 个及以上媒体平台视为媒体满分。</summary>
    public const int FullMediaCount = 3;

    public static int Score(int speedKbps, int unlockedMediaCount, bool passed)
    {
        var speed = speedKbps <= 0 ? 0 : System.Math.Min(100, speedKbps * 100 / FullSpeedKbps);
        var media = unlockedMediaCount <= 0 ? 0 : System.Math.Min(100, unlockedMediaCount * 100 / FullMediaCount);
        var alive = passed ? 100 : 0;
        return (int)System.Math.Round(0.7 * speed + 0.2 * media + 0.1 * alive);
    }
}
