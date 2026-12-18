using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiBot.Domain.Robot;

public sealed record RobotCapabilities(
    [property: JsonPropertyName("has_camera")] bool HasCamera = true,
    [property: JsonPropertyName("has_speaker")] bool HasSpeaker = true,
    [property: JsonPropertyName("has_auto_dock")] bool HasAutoDock = true);

public sealed record RobotEffectiveParams(
    [property: JsonPropertyName("max_linear_speed")] double MaxLinearSpeed = 0.5,
    [property: JsonPropertyName("max_angular_speed")] double MaxAngularSpeed = 1.0,
    [property: JsonPropertyName("footprint_radius")] double FootprintRadius = 0.3,
    [property: JsonPropertyName("battery_low_pct")] int BatteryLowPct = 20,
    [property: JsonPropertyName("telemetry_hz")] int TelemetryHz = 5,
    [property: JsonPropertyName("book_detect_conf_threshold")] double BookDetectConfThreshold = 0.50,
    [property: JsonPropertyName("shelf_clearance_m")] double ShelfClearanceM = 0.40,
    [property: JsonPropertyName("amcl_localization_timeout_sec")] double AmclLocalizationTimeoutSec = 20.0,
    [property: JsonPropertyName("idle_return_park_sec")] int IdleReturnParkSec = 20);

public class RobotModel
{
    public static readonly Guid DefaultModelId = Guid.Parse("11111111-1111-4111-8111-111111111101");
    public const string DefaultModelCode = "LIBBOT-M1";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static readonly string DefaultCapabilitiesJson =
        JsonSerializer.Serialize(new RobotCapabilities(), JsonOptions);

    public static readonly string DefaultParamsJson =
        JsonSerializer.Serialize(new RobotEffectiveParams(), JsonOptions);

    public Guid Id { get; private set; } = Guid.NewGuid();
    public string Code { get; private set; } = string.Empty;
    public string Capabilities { get; private set; } = DefaultCapabilitiesJson;
    public string DefaultParams { get; private set; } = DefaultParamsJson;
    public bool IsActive { get; private set; } = true;
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; private set; } = DateTime.UtcNow;

    private RobotModel() { }

    public RobotModel(string code, string capabilitiesJson, string defaultParamsJson, bool isActive = true, Guid? id = null)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException("Robot model code is required.", nameof(code));

        if (id is Guid explicitId && explicitId != Guid.Empty)
            Id = explicitId;

        Code = code.Trim().ToUpperInvariant();
        Capabilities = NormalizeCapabilitiesJson(capabilitiesJson);
        DefaultParams = NormalizeParamsJson(defaultParamsJson);
        IsActive = isActive;
        CreatedAt = DateTime.UtcNow;
        UpdatedAt = CreatedAt;
    }

    public void Update(string code, string capabilitiesJson, string defaultParamsJson, bool isActive)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException("Robot model code is required.", nameof(code));

        Code = code.Trim().ToUpperInvariant();
        Capabilities = NormalizeCapabilitiesJson(capabilitiesJson);
        DefaultParams = NormalizeParamsJson(defaultParamsJson);
        IsActive = isActive;
        UpdatedAt = DateTime.UtcNow;
    }

    public RobotCapabilities GetCapabilities() =>
        ParseCapabilities(Capabilities);

    public RobotEffectiveParams GetEffectiveParams(string? paramOverridesJson) =>
        MergeParams(DefaultParams, paramOverridesJson);

    public static RobotCapabilities ParseCapabilities(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new RobotCapabilities();

        return JsonSerializer.Deserialize<RobotCapabilities>(json, JsonOptions) ?? new RobotCapabilities();
    }

    public static RobotEffectiveParams MergeParams(string? defaultParamsJson, string? paramOverridesJson)
    {
        var baseParams = string.IsNullOrWhiteSpace(defaultParamsJson)
            ? new RobotEffectiveParams()
            : JsonSerializer.Deserialize<RobotEffectiveParams>(defaultParamsJson, JsonOptions) ?? new RobotEffectiveParams();

        if (string.IsNullOrWhiteSpace(paramOverridesJson))
            return baseParams;

        using var doc = JsonDocument.Parse(paramOverridesJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Param overrides must be a JSON object.", nameof(paramOverridesJson));

        var root = doc.RootElement;
        return new RobotEffectiveParams(
            MaxLinearSpeed: TryGetDouble(root, "max_linear_speed") ?? baseParams.MaxLinearSpeed,
            MaxAngularSpeed: TryGetDouble(root, "max_angular_speed") ?? baseParams.MaxAngularSpeed,
            FootprintRadius: TryGetDouble(root, "footprint_radius") ?? baseParams.FootprintRadius,
            BatteryLowPct: TryGetInt(root, "battery_low_pct") ?? baseParams.BatteryLowPct,
            TelemetryHz: TryGetInt(root, "telemetry_hz") ?? baseParams.TelemetryHz,
            BookDetectConfThreshold: TryGetDouble(root, "book_detect_conf_threshold") ?? baseParams.BookDetectConfThreshold,
            ShelfClearanceM: TryGetDouble(root, "shelf_clearance_m") ?? baseParams.ShelfClearanceM,
            AmclLocalizationTimeoutSec: TryGetDouble(root, "amcl_localization_timeout_sec") ?? baseParams.AmclLocalizationTimeoutSec,
            IdleReturnParkSec: TryGetInt(root, "idle_return_park_sec") ?? baseParams.IdleReturnParkSec);
    }

    public static string NormalizeCapabilitiesJson(string? json)
    {
        var parsed = ParseCapabilities(json);
        return JsonSerializer.Serialize(parsed, JsonOptions);
    }

    public static string NormalizeParamsJson(string? json)
    {
        var parsed = MergeParams(json, null);
        return JsonSerializer.Serialize(parsed, JsonOptions);
    }

    private static double? TryGetDouble(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            ? number
            : null;

    private static int? TryGetInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;
}
