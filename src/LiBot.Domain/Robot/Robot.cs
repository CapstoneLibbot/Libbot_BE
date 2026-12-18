using System.Text.Json;

namespace LiBot.Domain.Robot;

public class Robot
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid ModelId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string SerialNumber { get; private set; } = string.Empty;
    public string ProvisioningState { get; private set; } = RobotProvisioningStates.Registered;
    public string? ParamOverrides { get; private set; }
    public Guid? DesiredActiveMapId { get; private set; }
    public Guid? ReportedActiveMapId { get; private set; }
    public string LocalizationState { get; private set; } = RobotLocalizationStates.Unlocalized;
    public string ConnectionState { get; private set; } = RobotConnectionStates.Offline;
    public DateTime? LastSeenAt { get; private set; }
    public DateTime CreateAt { get; private set; } = DateTime.UtcNow;
    public DateTime UpdateAt { get; private set; } = DateTime.UtcNow;

    private Robot() { }

    public Robot(Guid modelId, string name, string serialNumber, string? paramOverrides = null)
    {
        if (modelId == Guid.Empty)
            throw new ArgumentException("Robot model id is required.", nameof(modelId));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Robot name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(serialNumber))
            throw new ArgumentException("Serial number is required.", nameof(serialNumber));

        ModelId = modelId;
        Name = name.Trim();
        SerialNumber = serialNumber.Trim().ToUpperInvariant();
        ParamOverrides = NormalizeParamOverrides(paramOverrides);
        ProvisioningState = RobotProvisioningStates.Registered;
        LocalizationState = RobotLocalizationStates.Unlocalized;
        ConnectionState = RobotConnectionStates.Offline;
        CreateAt = DateTime.UtcNow;
        UpdateAt = CreateAt;
    }

    public void UpdateDetails(Guid modelId, string name, string? paramOverrides)
    {
        if (modelId == Guid.Empty)
            throw new ArgumentException("Robot model id is required.", nameof(modelId));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Robot name is required.", nameof(name));

        ModelId = modelId;
        Name = name.Trim();
        ParamOverrides = NormalizeParamOverrides(paramOverrides);
        UpdateAt = DateTime.UtcNow;
    }

    public void MarkActive()
    {
        if (ProvisioningState == RobotProvisioningStates.Decommissioned)
            throw new InvalidOperationException("Cannot activate a decommissioned robot.");

        if (ProvisioningState != RobotProvisioningStates.Active)
        {
            ProvisioningState = RobotProvisioningStates.Active;
            UpdateAt = DateTime.UtcNow;
        }
    }

    public void Decommission()
    {
        ProvisioningState = RobotProvisioningStates.Decommissioned;
        ConnectionState = RobotConnectionStates.Offline;
        LocalizationState = RobotLocalizationStates.Unlocalized;
        UpdateAt = DateTime.UtcNow;
    }

    public void FactoryReset()
    {
        ProvisioningState = RobotProvisioningStates.Registered;
        DesiredActiveMapId = null;
        ReportedActiveMapId = null;
        LocalizationState = RobotLocalizationStates.Unlocalized;
        ConnectionState = RobotConnectionStates.Offline;
        UpdateAt = DateTime.UtcNow;
    }

    public void SetDesiredActiveMap(Guid? mapId)
    {
        DesiredActiveMapId = mapId == Guid.Empty ? null : mapId;
        UpdateAt = DateTime.UtcNow;
    }

    public bool UpdateRuntimeState(
        string? connectionState,
        string? localizationState,
        Guid? reportedActiveMapId,
        DateTime? lastSeenAtUtc,
        bool updateLastSeen)
    {
        var changed = false;

        if (!string.IsNullOrWhiteSpace(connectionState))
        {
            var normalizedConn = connectionState.Trim().ToUpperInvariant();
            if (RobotConnectionStates.IsValid(normalizedConn) && ConnectionState != normalizedConn)
            {
                ConnectionState = normalizedConn;
                changed = true;
            }
        }

        if (!string.IsNullOrWhiteSpace(localizationState))
        {
            var normalizedLoc = localizationState.Trim().ToUpperInvariant();
            if (RobotLocalizationStates.IsValid(normalizedLoc) && LocalizationState != normalizedLoc)
            {
                LocalizationState = normalizedLoc;
                changed = true;
            }
        }

        if (ReportedActiveMapId != reportedActiveMapId)
        {
            ReportedActiveMapId = reportedActiveMapId;
            changed = true;
        }

        if (updateLastSeen && lastSeenAtUtc is DateTime seen)
        {
            LastSeenAt = seen;
            changed = true;
        }

        if (changed)
            UpdateAt = DateTime.UtcNow;

        return changed;
    }

    private static string? NormalizeParamOverrides(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Param overrides must be a JSON object.", nameof(json));

        return doc.RootElement.GetRawText();
    }
}
