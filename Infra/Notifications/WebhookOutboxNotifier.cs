using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ExamOps.BLL;
using ExamOps.Model.Entities;
using Microsoft.Extensions.Configuration;

namespace ExamOps.Infra.Notifications;

/// <summary>
/// Outbox 群通知适配器：未配置 Webhook 时零开销 No-Op；凭据只从环境变量/配置读取，绝不进入日志与错误体。
/// </summary>
public sealed class WebhookOutboxNotifier(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<WebhookOutboxNotifier> logger) : IOutboxNotifier
{
    private static readonly HashSet<string> ValidFormats = new(StringComparer.OrdinalIgnoreCase)
        { "wecom", "dingtalk", "feishu", "generic" };

    private static readonly HashSet<string> HighValueTypes = new(StringComparer.Ordinal)
        { "exam_task.published", "exam_task.closed", "exam_result.published" };

    // 群消息需要可读中文，避免默认编码器把中文转成 \uXXXX。
    private static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>显式格式优先；否则按机器人域名自动识别，未知域名归类 generic。</summary>
    public static string DetectFormat(string url, string? configuredFormat)
    {
        if (!string.IsNullOrWhiteSpace(configuredFormat))
        {
            var requested = configuredFormat.Trim().ToLowerInvariant();
            if (ValidFormats.Contains(requested)) return requested;
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "generic";
        return uri.Host.ToLowerInvariant() switch
        {
            "qyapi.weixin.qq.com" => "wecom",
            "oapi.dingtalk.com" => "dingtalk",
            "open.feishu.cn" or "open.larksuite.com" => "feishu",
            _ => "generic"
        };
    }

    /// <summary>为高价值事件生成脱敏中文消息体；内部细节事件返回 null（不发 HTTP）。</summary>
    public static string? BuildPayloadJson(string format, OutboxMessage message, string? publicBaseUrl)
    {
        if (!HighValueTypes.Contains(message.Type)) return null;
        var normalized = (format ?? "").Trim().ToLowerInvariant();
        if (!ValidFormats.Contains(normalized)) return null;

        long taskId = message.AggregateId;
        string? examTitle = null;
        var endedAssignmentCount = 0;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(message.PayloadJson) ? "{}" : message.PayloadJson);
            var root = doc.RootElement;
            taskId = ReadLong(root, "taskId") ?? ReadLong(root, "examTaskId") ?? message.AggregateId;
            examTitle = ReadString(root, "title") ?? ReadString(root, "taskTitle");
            endedAssignmentCount = ReadLong(root, "endedAssignmentCount") is { } count && count > 0 && count <= int.MaxValue
                ? (int)count : 0;
        }
        catch (JsonException)
        {
            // 载荷异常时退化为任务 ID 摘要，绝不把原始载荷透传给外部群。
        }

        var label = string.IsNullOrWhiteSpace(examTitle) ? $"任务 {taskId}" : Truncate(examTitle, 60);
        var title = message.Type switch
        {
            "exam_task.published" => "考试发布通知",
            "exam_task.closed" => "考试关考通知",
            _ => "成绩公布通知"
        };
        var summary = message.Type switch
        {
            "exam_task.published" => $"考试《{label}》已发布，请留意开考时间。",
            "exam_task.closed" => endedAssignmentCount > 0
                ? $"考试《{label}》已关考，共结束 {endedAssignmentCount} 条考生安排。"
                : $"考试《{label}》已关考。",
            _ => $"考试《{label}》成绩已公布。"
        };

        // 只取公开基址的 origin，丢弃可能携带 query/fragment 凭据的部分。
        string? url = null;
        if (!string.IsNullOrWhiteSpace(publicBaseUrl)
            && Uri.TryCreate(publicBaseUrl, UriKind.Absolute, out var publicUri)
            && (publicUri.Scheme == Uri.UriSchemeHttp || publicUri.Scheme == Uri.UriSchemeHttps))
            url = publicUri.GetLeftPart(UriPartial.Authority) + $"/exams/my?taskId={taskId}";

        var markdown = $"### {title}\n{summary}" + (url is null ? "" : $"\n\n[查看考试]({url})");
        var plain = $"{title}\n{summary}" + (url is null ? "" : $"\n{url}");
        return normalized switch
        {
            "wecom" => JsonSerializer.Serialize(new { msgtype = "markdown", markdown = new { content = markdown } }, PayloadJsonOptions),
            "dingtalk" => JsonSerializer.Serialize(new { msgtype = "markdown", markdown = new { title, text = markdown } }, PayloadJsonOptions),
            "feishu" => JsonSerializer.Serialize(new { msg_type = "text", content = new { text = plain } }, PayloadJsonOptions),
            _ => JsonSerializer.Serialize(new { @event = message.Type, title, summary, taskId, url }, PayloadJsonOptions)
        };
    }

    public async Task NotifyAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        var url = Resolve("EXAMOPS_WEBHOOK_URL", "Notifications:WebhookUrl");
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            // 不打印原始 URL：其中可能含 group robot 的 key/access_token。
            logger.LogWarning("Webhook 地址配置无效，已跳过本次推送");
            return;
        }

        var format = DetectFormat(url, Resolve("EXAMOPS_WEBHOOK_FORMAT", "Notifications:WebhookFormat"));
        var json = BuildPayloadJson(format, message, Resolve("EXAMOPS_PUBLIC_URL", "App:PublicBaseUrl"));
        if (json is null) return;

        HttpResponseMessage response;
        try
        {
            var client = httpClientFactory.CreateClient("ExamOpsWebhook");
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            response = await client.PostAsync(uri, content, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // 不记录异常对象：堆栈或内部异常可能携带完整 Webhook 地址。
            logger.LogWarning("Webhook 推送网络异常，已按 Outbox 重试策略处理");
            throw new InvalidOperationException("Webhook 推送失败（网络或超时）");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                logger.LogWarning("Webhook 推送返回非成功状态：HTTP {StatusCode}", status);
                throw new InvalidOperationException($"Webhook 推送失败（HTTP {status}）");
            }
        }
    }

    private string? Resolve(string environmentName, string configurationKey)
    {
        var value = Environment.GetEnvironmentVariable(environmentName);
        return string.IsNullOrWhiteSpace(value) ? configuration[configurationKey] : value;
    }

    private static long? ReadLong(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number : null;

    private static string? ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..max] + "…";
}
