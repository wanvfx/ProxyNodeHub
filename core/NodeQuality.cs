namespace ProxyNodeHub;

/// <summary>
/// 节点层质量评分（0-100）：基础权重 速度 70% + 媒体解锁 20% + 存活 10%。
/// 提供延迟/稳定性数据时改用 速度 55 + 媒体 15 + 存活 10 + 延迟 10 + 稳定性 10 并按已提供项归一化。
/// 与仓库层活跃度评分（GitHubAnalyzer.CalculateScore）互补。
/// </summary>
public static class NodeQuality
{
    /// <summary>4 MB/s 视为速度满分。</summary>
    public const int FullSpeedKbps = 4096;

    /// <summary>解锁 3 个及以上媒体平台视为媒体满分。</summary>
    public const int FullMediaCount = 3;

    /// <summary>延迟满分（毫秒）。</summary>
    public const int FullLatencyMs = 200;

    /// <summary>延迟零分（毫秒）。</summary>
    public const int ZeroLatencyMs = 2000;

    public static int Score(int speedKbps, int unlockedMediaCount, bool passed,
        int latencyMs = 0, double stability = -1)
    {
        var speed = speedKbps <= 0 ? 0 : System.Math.Min(100, speedKbps * 100 / FullSpeedKbps);
        var media = unlockedMediaCount <= 0 ? 0 : System.Math.Min(100, unlockedMediaCount * 100 / FullMediaCount);
        var alive = passed ? 100 : 0;
        if (latencyMs <= 0 && stability < 0)
            return (int)System.Math.Round(0.7 * speed + 0.2 * media + 0.1 * alive);

        var total = 55.0 * speed + 15.0 * media + 10.0 * alive;
        var weight = 55.0 + 15.0 + 10.0;
        if (latencyMs > 0)
        {
            var latencyScore = latencyMs <= FullLatencyMs ? 100
                : latencyMs >= ZeroLatencyMs ? 0
                : 100 - (latencyMs - FullLatencyMs) * 100 / (ZeroLatencyMs - FullLatencyMs);
            total += 10.0 * latencyScore;
            weight += 10.0;
        }
        if (stability >= 0)
        {
            total += 10.0 * System.Math.Clamp(stability, 0, 1) * 100;
            weight += 10.0;
        }
        return (int)System.Math.Round(total / weight);
    }
}
