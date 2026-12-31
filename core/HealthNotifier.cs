using System.Text;
using System.Text.Json;

namespace ProxyNodeHub;

/// <summary>来源健康事件类型常量。</summary>
public static class HealthEvents
{
    public const string Invalid = "invalid";
    public const string Recovered = "recovered";
    public const string New = "new";
}

public sealed record HealthEvent(string FullName, string Kind, string Message, DateTimeOffset At);

/// <summary>
/// 来源健康事件检测与 Webhook 通知：
/// 对比上一轮与新一轮仓库来源状态，识别「失效 / 恢复 / 新有效来源」，
/// 生成可读文本与机读 JSON，并 POST 到用户配置的 Webhook。
/// </summary>
public static class HealthNotifier
{
    public const string Schema = "proxynodehub.health.v1";

    public static IReadOnlyList<HealthEvent> DetectChanges(RepoInfo[] previous, RepoInfo[] current, DateTimeOffset at)
    {
        var prevByName = new Dictionary<string, RepoInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var repo in previous) prevByName[repo.FullName] = repo;
        var events = new List<HealthEvent>();
        foreach (var repo in current)
        {
            prevByName.TryGetValue(repo.FullName, out var prev);
            var wasValid = prev?.SourceStatus == "valid";
            var wasInvalid = prev?.SourceStatus == "invalid";
            var isValid = repo.SourceStatus == "valid";
            if (wasValid && repo.SourceStatus == "invalid")
                events.Add(new(repo.FullName, HealthEvents.Invalid,
                    $"{repo.FullName} 来源失效：{(string.IsNullOrWhiteSpace(repo.SourceFailureReason) ? "未发现有效订阅" : repo.SourceFailureReason)}", at));
            else if (wasInvalid && isValid)
                events.Add(new(repo.FullName, HealthEvents.Recovered, $"{repo.FullName} 来源恢复有效", at));
            else if (prev is null && isValid)
                events.Add(new(repo.FullName, HealthEvents.New, $"{repo.FullName} 新来源有效", at));
        }
        return events;
    }

    public static string BuildText(IReadOnlyList<HealthEvent> events)
    {
        if (events.Count == 0) return "来源健康无变化。";
        var lines = events.Select(e => e.Kind switch
        {
            HealthEvents.Invalid => $"✗ {e.Message}",
            HealthEvents.Recovered => $"✓ {e.Message}",
            HealthEvents.New => $"＋ {e.Message}",
            _ => $"· {e.Message}"
        });
        return $"ProxyNodeHub 来源健康变化（{events.Count}）：\n" + string.Join('\n', lines);
    }

    public static string BuildPayload(IReadOnlyList<HealthEvent> events, DateTimeOffset at)
    {
        var payload = new
        {
            schema = Schema,
            at,
            count = events.Count,
            text = BuildText(events),
            events = events.Select(e => new { fullName = e.FullName, kind = e.Kind, message = e.Message, at = e.At }).ToArray()
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    public static bool IsValidWebhook(string? url) =>
        !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrWhiteSpace(uri.Host);

    public static async Task<bool> SendAsync(string webhookUrl, string payload, HttpMessageHandler? handler = null,
        CancellationToken ct = default)
    {
        if (!IsValidWebhook(webhookUrl)) return false;
        try
        {
            using var client = handler is null
                ? new HttpClient(CreateHandler(webhookUrl)) { Timeout = TimeSpan.FromSeconds(10) }
                : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(10) };
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(webhookUrl, content, ct);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[HealthNotifier] {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 回环地址（127.0.0.1 / localhost / ::1）的 Webhook 不走系统代理，
    /// 避免本地通知被代理软件拦截；公网地址仍沿用系统代理设置。
    /// </summary>
    private static SocketsHttpHandler CreateHandler(string webhookUrl)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10) };
        if (Uri.TryCreate(webhookUrl, UriKind.Absolute, out var uri) && uri.IsLoopback)
            handler.UseProxy = false;
        return handler;
    }
}
