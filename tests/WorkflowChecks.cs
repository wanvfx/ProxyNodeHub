using YamlDotNet.Serialization;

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
            parser.Deserialize(File.ReadAllText(file));
        Console.WriteLine("Workflow YAML syntax checks passed.");
        return Task.CompletedTask;
    }
}
