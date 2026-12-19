using System.Text.Json;
using System.Text.Json.Serialization;
using LiBot.Domain.Robot;

namespace LiBot.Application.Models;

public sealed record RobotModelUpsertRequest(
    string Code,
    RobotCapabilities? Capabilities = null,
    [property: JsonPropertyName("default_params")] RobotEffectiveParams? DefaultParams = null,
    [property: JsonPropertyName("is_active")] bool? IsActive = null);

public sealed record RobotModelResponse(
    Guid Id,
    string Code,
    RobotCapabilities Capabilities,
    [property: JsonPropertyName("default_params")] RobotEffectiveParams DefaultParams,
    [property: JsonPropertyName("is_active")] bool IsActive,
    [property: JsonPropertyName("created_at")] DateTime CreatedAt,
    [property: JsonPropertyName("updated_at")] DateTime UpdatedAt);

public sealed record CreateRobotRequest(
    [property: JsonPropertyName("model_id")] Guid ModelId,
    [property: JsonPropertyName("serial_number")] string SerialNumber,
    string Name,
    [property: JsonPropertyName("param_overrides")] JsonElement? ParamOverrides = null);

public sealed record UpdateRobotRequest(
    [property: JsonPropertyName("model_id")] Guid ModelId,
    string? Name,
    [property: JsonPropertyName("param_overrides")] JsonElement? ParamOverrides = null);

public sealed record DeviceJsonPayload(
    [property: JsonPropertyName("robot_id")] Guid RobotId,
    [property: JsonPropertyName("serial_number")] string SerialNumber,
    [property: JsonPropertyName("mqtt_secret")] string MqttSecret,
    [property: JsonPropertyName("broker_host")] string BrokerHost,
    [property: JsonPropertyName("broker_port")] int BrokerPort,
    [property: JsonPropertyName("broker_use_tls")] bool BrokerUseTls,
    [property: JsonPropertyName("api_base_url")] string ApiBaseUrl);

public sealed record RobotSummaryResponse(
    Guid Id,
    [property: JsonPropertyName("model_id")] Guid ModelId,
    [property: JsonPropertyName("model_code")] string ModelCode,
    [property: JsonPropertyName("serial_number")] string SerialNumber,
    string Name,
    [property: JsonPropertyName("provisioning_state")] string ProvisioningState,
    [property: JsonPropertyName("connection_state")] string ConnectionState,
    [property: JsonPropertyName("localization_state")] string LocalizationState,
    [property: JsonPropertyName("desired_active_map_id")] Guid? DesiredActiveMapId,
    [property: JsonPropertyName("reported_active_map_id")] Guid? ReportedActiveMapId,
    [property: JsonPropertyName("navigation_ready")] bool NavigationReady,
    [property: JsonPropertyName("mapping_active")] bool MappingActive,
    [property: JsonPropertyName("navigation_active")] bool NavigationActive,
    [property: JsonPropertyName("battery_pct")] double? BatteryPct,
    [property: JsonPropertyName("last_seen_at")] DateTime? LastSeenAt,
    RobotCapabilities Capabilities,
    [property: JsonPropertyName("effective_params")] RobotEffectiveParams EffectiveParams,
    [property: JsonPropertyName("param_overrides")] JsonElement? ParamOverrides);

public sealed record DeviceJsonEndpointOptions(
    string BrokerHost,
    int BrokerPort,
    bool BrokerUseTls,
    string ApiBaseUrl);

public sealed record RobotProvisioningResponse(
    RobotSummaryResponse Robot,
    [property: JsonPropertyName("device_json")] DeviceJsonPayload DeviceJson);

public sealed record DeviceZoneConfig(
    Guid Id,
    string Name,
    [property: JsonPropertyName("zone_type")] string ZoneType,
    [property: JsonPropertyName("max_speed")] double MaxSpeed,
    [property: JsonPropertyName("min_x")] double MinX,
    [property: JsonPropertyName("min_y")] double MinY,
    [property: JsonPropertyName("max_x")] double MaxX,
    [property: JsonPropertyName("max_y")] double MaxY);

public sealed record DeviceEndpointConfig(
    Guid Id,
    string Name,
    [property: JsonPropertyName("endpoint_type")] string EndpointType,
    double X,
    double Y,
    double Theta);

public sealed record DeviceMapConfig(
    [property: JsonPropertyName("map_id")] Guid MapId,
    [property: JsonPropertyName("floor_id")] Guid FloorId,
    [property: JsonPropertyName("checksum_sha256")] string? ChecksumSha256,
    [property: JsonPropertyName("zones_checksum")] string? ZonesChecksum,
    [property: JsonPropertyName("download_url")] string DownloadUrl,
    IReadOnlyList<DeviceZoneConfig> Zones,
    IReadOnlyList<DeviceEndpointConfig> Endpoints);

public sealed record DeviceConfigResponse(
    [property: JsonPropertyName("robot_id")] Guid RobotId,
    [property: JsonPropertyName("serial_number")] string SerialNumber,
    string Name,
    [property: JsonPropertyName("provisioning_state")] string ProvisioningState,
    [property: JsonPropertyName("model_code")] string ModelCode,
    RobotCapabilities Capabilities,
    [property: JsonPropertyName("effective_params")] RobotEffectiveParams EffectiveParams,
    [property: JsonPropertyName("desired_active_map")] DeviceMapConfig? DesiredActiveMap);

public sealed record RobotOperationResult<T>(
    int StatusCode,
    T? Value,
    string? ErrorMessage = null)
{
    public bool IsSuccess => StatusCode is >= 200 and < 300;
    public static RobotOperationResult<T> Ok(T value) => new(200, value);
    public static RobotOperationResult<T> Created(T value) => new(201, value);
    public static RobotOperationResult<T> BadRequest(string message) => new(400, default, message);
    public static RobotOperationResult<T> Unauthorized(string message) => new(401, default, message);
    public static RobotOperationResult<T> Forbidden(string message) => new(403, default, message);
    public static RobotOperationResult<T> NotFound(string? message = null) => new(404, default, message);
    public static RobotOperationResult<T> Conflict(string message) => new(409, default, message);
}
