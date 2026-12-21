using ProxyNodeHub;

public static class KernelChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static Task RunAsync()
    {
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        Check(KernelChecksum.Parse($"{hash}  subs-check_Windows_x86_64.zip", "subs-check_Windows_x86_64.zip") == hash,
            "Standard checksum manifests are accepted.");
        Check(KernelChecksum.Parse($"{hash} *subs-check_Windows_x86_64.zip", "subs-check_Windows_x86_64.zip") == hash,
            "Binary checksum markers are accepted.");
        Check(KernelChecksum.Parse($"{hash}  other.zip", "subs-check_Windows_x86_64.zip") is null,
            "A missing target asset fails closed.");
        Check(KernelChecksum.Parse("invalid", "subs-check_Windows_x86_64.zip") is null,
            "Malformed manifests fail closed.");
        Console.WriteLine("Kernel checksum manifest checks passed.");
        return Task.CompletedTask;
    }
}
