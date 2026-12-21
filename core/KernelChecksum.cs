using System.Text.RegularExpressions;

namespace ProxyNodeHub;

/// <summary>Parse a release checksum manifest without trusting unverified download metadata.</summary>
public static class KernelChecksum
{
    public static string? Parse(string manifest, string assetName)
    {
        if (string.IsNullOrWhiteSpace(manifest) || string.IsNullOrWhiteSpace(assetName)) return null;
        var exact = Regex.Match(manifest, @"(?im)^([0-9a-f]{64})\s+\*?" + Regex.Escape(assetName) + @"\s*$");
        if (exact.Success) return exact.Groups[1].Value;
        var prefixed = Regex.Match(manifest, @"(?im)^([0-9a-f]{64})\s+" + Regex.Escape(assetName));
        return prefixed.Success ? prefixed.Groups[1].Value : null;
    }
}
