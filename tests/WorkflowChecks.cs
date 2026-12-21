using YamlDotNet.Serialization;

public static class WorkflowChecks
{
    public static Task RunAsync()
    {
        var parser = new DeserializerBuilder().Build();
        foreach (var file in Directory.EnumerateFiles(".github/workflows", "*.yml"))
            parser.Deserialize(File.ReadAllText(file));
        Console.WriteLine("Workflow YAML syntax checks passed.");
        return Task.CompletedTask;
    }
}
