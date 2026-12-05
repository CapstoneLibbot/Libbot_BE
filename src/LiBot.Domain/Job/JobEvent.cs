using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using LiBot.Domain.Common;

namespace LiBot.Domain.Job;

public class JobEvent : Entity
{
    public Guid JobStepId { get; private set; }

    [NotMapped]
    public string EventType => JobEventDataEnvelope.Read(Data).EventType;

    [System.ComponentModel.DataAnnotations.Schema.Column("EventTime")]
    public DateTime EventTimeUtc { get; private set; }
    public string? Data { get; private set; }

    private JobEvent() { }

    public JobEvent(Guid jobStepId, string eventType, string? data = null, DateTime eventTimeUtc = default)
    {
        if (jobStepId == Guid.Empty)
            throw new ArgumentException("Job step id is required.", nameof(jobStepId));
        if (string.IsNullOrWhiteSpace(eventType))
            throw new ArgumentException("Event type is required.", nameof(eventType));

        JobStepId = jobStepId;
        Data = JobEventDataEnvelope.Write(eventType.Trim(), data);
        EventTimeUtc = eventTimeUtc == default ? DateTime.UtcNow : eventTimeUtc;
    }

    public void ReplaceData(string eventType, string? data)
    {
        if (string.IsNullOrWhiteSpace(eventType))
            throw new ArgumentException("Event type is required.", nameof(eventType));
        Data = JobEventDataEnvelope.Write(eventType.Trim(), data);
        EventTimeUtc = DateTime.UtcNow;
    }
}

public static class JobEventDataEnvelope
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly IReadOnlyDictionary<string, string> EventMessages =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["INVENTORY_SCAN"] = "Đã ghi nhận kết quả quét sách.",
            ["INVENTORY_ISSUE"] = "Đã ghi nhận vấn đề phát hiện trong quá trình kiểm kê.",
            ["INVENTORY_VISUAL_CHECK"] = "Đã ghi nhận kết quả kiểm tra hình ảnh kệ sách.",
            ["INVENTORY_TILT_OBSERVATION"] = "Đã ghi nhận kết quả quan sát độ nghiêng của kệ sách.",
            ["PATROL_OBSERVATION"] = "Đã ghi nhận quan sát trong lượt tuần tra.",
            ["PATROL_PATH_COVERAGE"] = "Đã cập nhật tiến độ tuyến tuần tra.",
            ["PATROL_OBSERVATIONS_CLASSIFIED"] = "Đã phân loại các quan sát trong lượt tuần tra.",
            ["PATROL_ACTION_IDEMPOTENCY"] = "Đã ghi nhận trạng thái xử lý thao tác tuần tra.",
            ["INVENTORY_ACTION_IDEMPOTENCY"] = "Đã ghi nhận trạng thái xử lý thao tác kiểm kê."
        };

    public static string Write(string eventType, string? data)
    {
        var normalizedEventType = eventType.Trim().ToUpperInvariant();
        var payload = ParsePayload(data);
        var message = CreateVietnameseMessage(normalizedEventType, payload);

        // Keep the envelope consistent and store JSON payloads as objects rather than
        // escaped strings. Readers receive the canonical payload with a single result field.
        return JsonSerializer.Serialize(new
        {
            event_type = normalizedEventType,
            message,
            data = payload
        }, SerializerOptions);
    }

    private static object? ParsePayload(string? data)
    {
        if (data is null) return null;
        data = NormalizeResponseField(data);
        try
        {
            using var document = JsonDocument.Parse(data);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return data;
        }
    }

    private static string NormalizeResponseField(string data)
    {
        try
        {
            if (JsonNode.Parse(data) is not JsonObject payload) return data;
            var responseProperty = payload.FirstOrDefault(property =>
                string.Equals(property.Key, "response", StringComparison.OrdinalIgnoreCase));
            if (responseProperty.Key is null) return data;

            var response = responseProperty.Value?.DeepClone();
            payload.Remove(responseProperty.Key);
            var resultProperty = payload.FirstOrDefault(property =>
                string.Equals(property.Key, "result", StringComparison.OrdinalIgnoreCase));
            if (resultProperty.Key is null || payload[resultProperty.Key] is null)
            {
                payload[resultProperty.Key ?? "result"] = response;
            }
            else if (payload[resultProperty.Key] is JsonObject resultObject && response is JsonObject responseObject)
            {
                foreach (var property in responseObject)
                {
                    if (!resultObject.Any(existing =>
                            string.Equals(existing.Key, property.Key, StringComparison.OrdinalIgnoreCase)))
                        resultObject[property.Key] = property.Value?.DeepClone();
                }
            }
            else if (response is not null)
            {
                payload[resultProperty.Key] = new JsonObject
                {
                    ["value"] = payload[resultProperty.Key]?.DeepClone(),
                    ["additional_data"] = response
                };
            }
            return payload.ToJsonString(SerializerOptions);
        }
        catch (JsonException)
        {
            return data;
        }
    }

    private static string CreateVietnameseMessage(string eventType, object? payload)
    {
        var root = payload is JsonElement element && element.ValueKind == JsonValueKind.Object
            ? element
            : (JsonElement?)null;

        if (string.Equals(eventType, "PATROL_ENDPOINT_CAPTURE", StringComparison.OrdinalIgnoreCase))
        {
            var uploadStatus = GetString(root, "upload_status", "uploadStatus");
            return uploadStatus?.ToUpperInvariant() switch
            {
                "FAILED" => "Không thể tải ảnh minh chứng tại điểm tuần tra lên kho lưu trữ.",
                "UPLOADED" => "Ảnh minh chứng tại điểm tuần tra đã được tải lên.",
                _ => "Đã ghi nhận ảnh minh chứng tại điểm tuần tra."
            };
        }

        if (EventMessages.TryGetValue(eventType, out var eventMessage)) return eventMessage;

        var stepType = GetString(root, "stepType", "step_type", "currentStepType") ?? eventType;
        var callbackStatus = GetString(root, "status");
        var result = GetProperty(root, "result");
        var resultStatus = GetString(result, "status");
        var moveStatus = GetString(result, "move_status", "moveStatus");

        if (string.Equals(stepType, "MOVE", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(moveStatus, "COMPLETED", StringComparison.OrdinalIgnoreCase))
                return "Robot đã đến điểm đích thành công.";
            if (string.Equals(moveStatus, "FAILED", StringComparison.OrdinalIgnoreCase))
                return "Robot không thể đến điểm đích.";
        }

        var failed = callbackStatus is not null
            && (callbackStatus.Equals("STEP_FAILED", StringComparison.OrdinalIgnoreCase)
                || callbackStatus.Equals("FAILED", StringComparison.OrdinalIgnoreCase))
            || resultStatus is not null
                && (resultStatus.Equals("error", StringComparison.OrdinalIgnoreCase)
                    || resultStatus.Equals("failed", StringComparison.OrdinalIgnoreCase)
                    || resultStatus.Equals("timeout", StringComparison.OrdinalIgnoreCase));

        var stepLabel = stepType.ToUpperInvariant() switch
        {
            "MOVE" => "di chuyển",
            "SCAN" => "quét",
            "PROCESS_DATA" => "xử lý dữ liệu",
            "EVALUATE" => "kiểm tra điều kiện",
            "WAIT" => "chờ sự kiện",
            "NOTIFY" => "gửi thông báo",
            "DISPLAY" => "hiển thị thông tin",
            "END" => "kết thúc quy trình",
            _ => null
        };

        if (stepLabel is not null)
            return failed ? $"Bước {stepLabel} không hoàn thành." : $"Bước {stepLabel} đã hoàn thành.";

        return $"Đã ghi nhận sự kiện {eventType}.";
    }

    private static JsonElement? GetProperty(JsonElement? source, string name)
    {
        if (!source.HasValue || source.Value.ValueKind != JsonValueKind.Object) return null;
        var value = source.Value;
        foreach (var property in value.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value.Clone();
        return null;
    }

    private static string? GetString(JsonElement? source, params string[] names)
    {
        if (!source.HasValue || source.Value.ValueKind != JsonValueKind.Object) return null;
        var value = source.Value;
        foreach (var property in value.EnumerateObject())
        {
            if (!names.Any(name => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)))
                continue;
            return property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => property.Value.GetRawText(),
                _ => null
            };
        }
        return null;
    }

    public static (string EventType, string? Data) Read(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return (string.Empty, null);
        try
        {
            using var document = JsonDocument.Parse(value);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("event_type", out var type)
                && type.ValueKind == JsonValueKind.String)
            {
                string? data = null;
                if (root.TryGetProperty("data", out var payload))
                    data = payload.ValueKind switch
                    {
                        JsonValueKind.String => payload.GetString(),
                        JsonValueKind.Null => null,
                        _ => payload.GetRawText()
                    };
                return (type.GetString() ?? string.Empty,
                    data is null ? null : NormalizeResponseField(data));
            }
        }
        catch (JsonException)
        {
            // Older rows can contain plain text event payloads.
        }

        return (string.Empty, value);
    }
}
