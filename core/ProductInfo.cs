using System.Reflection;

namespace ProxyNodeHub;

/// <summary>
/// 产品版本与 User-Agent 的唯一来源。版本号来自 Directory.Build.props，
/// 通过程序集 InformationalVersion 读取，避免各处硬编码漂移。
/// </summary>
public static class ProductInfo
{
    public static string Version { get; } = ReadVersion();

    public static string UserAgent => $"ProxyNodeHub/{Version}";

    private static string ReadVersion()
    {
        var raw = typeof(ProductInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        var plus = raw.IndexOf('+');
        return plus >= 0 ? raw[..plus] : raw;
    }
}
