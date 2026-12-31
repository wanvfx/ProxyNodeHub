using System.Text.RegularExpressions;

namespace ProxyNodeHub;

/// <summary>IP 归属类型：家宽 / 机房 / 未知。</summary>
public enum IpCategory
{
    Unknown = 0,
    Residential = 1,
    Datacenter = 2
}

/// <summary>IP 情报评估结果。</summary>
public sealed record IpIntelResult(int? FraudScore, IpCategory Category, string CategoryText, string FraudLevel);

/// <summary>
/// 节点 IP 的家宽识别与欺诈分解析（离线启发式，无第三方依赖）：
/// <list type="bullet">
/// <item>fraudScore 从 subs-check 的 IpRisk 文本（如 "IP 风险 23%"、"23%"）解析，范围 0-100；</item>
/// <item>家宽 / 机房按组织名（ASN / ISP）关键词判定，先匹配机房再匹配住宅运营商。</item>
/// </list>
/// </summary>
public static class IpIntel
{
    private static readonly Regex NumberPattern = new(@"\d{1,3}", RegexOptions.Compiled);

    private static readonly string[] ResidentialKeywords =
    {
        "chinanet", "china telecom", "china unicom", "china mobile", "china169", "chinabroadnet", "cernet",
        "中国电信", "中国联通", "中国移动", "中国广电", "宽带",
        "comcast", "charter", "spectrum", "verizon", "at&t", "bellsouth", "cox communications",
        "bt group", "british telecom", "vodafone", "orange", "deutsche telekom", "kddi", "ntt",
        "softbank", "hkt", "pccw", "telstra", "rogers", "bell canada", "shaw", "viettel", "vnpt",
        "telefonica", "telenor", "swisscom", "telus", "t-mobile", "true internet", "ais", "singtel"
    };

    private static readonly string[] DatacenterKeywords =
    {
        "amazon", "aws", "google", "microsoft", "azure", "digitalocean", "vultr", "linode", "akamai",
        "ovh", "hetzner", "oracle", "cloudflare", "alibaba", "aliyun", "tencent cloud", "huawei cloud",
        "bandwagon", "bandwidth", "leaseweb", "contabo", "hostinger", "m247", "scaleway", "upcloud",
        "ionos", "fastly", "choopa", "frantech", "buyvm", "pacificrack", "quadranet", "colocrossing",
        "psychz", "tzulo", "serverhub", "cogent", "gcore", "selectel", "timeweb", "kamatera", "interserver",
        "namecheap", "hostwinds", "hosthatch", "racknerd", "dedipath", "dreamhost", "godaddy", "softlayer",
        "ibm cloud", "tencent", "huawei", "vps", "hosting", "datacenter", "data center"
    };

    /// <summary>从 IpRisk 文本解析欺诈分（0-100）；无数字返回 null。</summary>
    public static int? ParseFraudScore(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var match = NumberPattern.Match(raw);
        if (!match.Success || !int.TryParse(match.Value, out var score)) return null;
        return Math.Clamp(score, 0, 100);
    }

    /// <summary>按组织名（ASN / ISP）判定 IP 归属类型。</summary>
    public static IpCategory ClassifyOrg(string? org)
    {
        if (string.IsNullOrWhiteSpace(org)) return IpCategory.Unknown;
        var text = org.Trim().ToLowerInvariant();
        foreach (var keyword in DatacenterKeywords)
            if (text.Contains(keyword, StringComparison.Ordinal)) return IpCategory.Datacenter;
        foreach (var keyword in ResidentialKeywords)
            if (text.Contains(keyword, StringComparison.Ordinal)) return IpCategory.Residential;
        return IpCategory.Unknown;
    }

    public static string CategoryText(IpCategory category) => category switch
    {
        IpCategory.Residential => "家宽",
        IpCategory.Datacenter => "机房",
        _ => "未知"
    };

    /// <summary>欺诈分等级：≤20 低，≤50 中，>50 高，无分数为未知。</summary>
    public static string FraudLevel(int? score) => score is null ? "未知" : score <= 20 ? "低" : score <= 50 ? "中" : "高";

    public static IpIntelResult Evaluate(string? ipRisk, string? org)
    {
        var score = ParseFraudScore(ipRisk);
        var category = ClassifyOrg(org);
        return new(score, category, CategoryText(category), FraudLevel(score));
    }
}
