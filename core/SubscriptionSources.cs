namespace ProxyNodeHub;

public static class SubscriptionSources
{
    public static string WithRepository(string url, string repository)
    {
        var fragment = url.IndexOf('#');
        return $"{(fragment >= 0 ? url[..fragment] : url)}#{repository}";
    }
}
