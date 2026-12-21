using YamlDotNet.Serialization;
using YamlDotNet.RepresentationModel;

public static class WorkflowChecks
{
    public static Task RunAsync()
    {
        if (!Directory.Exists(".github/workflows"))
        {
            Console.WriteLine("Workflow YAML syntax checks skipped (not in build context).");
            return Task.CompletedTask;
        }
        var parser = new DeserializerBuilder().Build();
        foreach (var file in Directory.EnumerateFiles(".github/workflows", "*.yml"))
        {
            var text = File.ReadAllText(file);
            parser.Deserialize(text);
            var stream = new YamlStream();
            stream.Load(new StringReader(text));
            if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode root)
                throw new Exception($"Workflow must contain one YAML mapping: {file}");
            CheckDuplicateKeys(root, file);
            if (!root.Children.ContainsKey(new YamlScalarNode("jobs")))
                throw new Exception($"Workflow is missing jobs: {file}");
        }
        Console.WriteLine("Workflow YAML syntax checks passed.");
        return Task.CompletedTask;
    }

    private static void CheckDuplicateKeys(YamlMappingNode map, string file)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in map.Children)
        {
            if (pair.Key is not YamlScalarNode key || !keys.Add(key.Value ?? ""))
                throw new Exception($"Workflow contains a duplicate or complex key: {file}");
            if (pair.Value is YamlMappingNode child) CheckDuplicateKeys(child, file);
            if (pair.Value is YamlSequenceNode sequence)
                foreach (var item in sequence.Children)
                    if (item is YamlMappingNode itemMap) CheckDuplicateKeys(itemMap, file);
        }
    }
}
