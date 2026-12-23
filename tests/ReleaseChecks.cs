public static class ReleaseChecks
{
    public static Task RunAsync()
    {
        const string workflow = ".github/workflows/release.yml";
        if (!File.Exists(workflow))
        {
            Console.WriteLine("Release workflow checks skipped (not in build context).");
            return Task.CompletedTask;
        }
        var text = File.ReadAllText(workflow);
        if (!text.Contains("path: dist/release/self-contained", StringComparison.Ordinal) ||
            !text.Contains("path: dist/release/framework-dependent", StringComparison.Ordinal) ||
            !text.Contains("sbom-self-contained.spdx.json", StringComparison.Ordinal) ||
            !text.Contains("sbom-framework-dependent.spdx.json", StringComparison.Ordinal))
            throw new Exception("Release SBOMs must scan both published directories instead of ZIP files.");
        if (!text.Contains("actions/attest-build-provenance@v2", StringComparison.Ordinal) ||
            !text.Contains("SHA256SUMS.txt", StringComparison.Ordinal))
            throw new Exception("Release workflow must retain provenance and checksum assets.");
        if (!text.Contains("workflow_dispatch:", StringComparison.Ordinal) ||
            !text.Contains("github.event_name == 'push' || inputs.publish", StringComparison.Ordinal))
            throw new Exception("Release workflow must support non-publishing manual validation.");
        if (!text.Contains("StartsWith('v')", StringComparison.Ordinal) ||
            !text.Contains("\"ProxyNodeHub $tag\"", StringComparison.Ordinal) ||
            !text.Contains("gh release edit", StringComparison.Ordinal))
            throw new Exception("Release workflow must enforce v-prefixed tags and the Project Version title shape.");
        Console.WriteLine("Release SBOM and provenance checks passed.");
        return Task.CompletedTask;
    }
}
