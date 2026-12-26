using System.Globalization;
using System.Text;
using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Robot;
using RobotEntity = LiBot.Domain.Robot.Robot;

namespace LiBot.Application.Services;

public sealed class RobotManagementService(
    IRobotManagementRepository repository,
    IRobotSessionRegistry sessions,
    IRobotCommandClient robotCommands) : IRobotManagementService
{
    public async Task<IReadOnlyList<RobotSummaryResponse>> GetAllAsync(
        string? provisioningState,
        string? connectionState,
        CancellationToken cancellationToken,
        string? search = null,
        Guid? activeMapId = null,
        string? localizationState = null)
    {
        var rows = await repository.GetAllWithModelsAsync(provisioningState, cancellationToken);
        var result = new List<RobotSummaryResponse>(rows.Count);
        var searchTerm = string.IsNullOrWhiteSpace(search) ? null : search.Trim();

        foreach (var (robot, model) in rows)
        {
            var live = sessions.Get(robot.Id);
            var effectiveConn = live?.ConnectionState ?? robot.ConnectionState;
            if (!string.IsNullOrWhiteSpace(connectionState)
                && !string.Equals(effectiveConn, connectionState.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (searchTerm is not null
                && !robot.Name.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)
                && !robot.SerialNumber.Contains(searchTerm, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var effectiveMapId = live?.ReportedActiveMapId ?? live?.DesiredActiveMapId ?? robot.DesiredActiveMapId;
            if (activeMapId.HasValue && activeMapId.Value != Guid.Empty && effectiveMapId != activeMapId.Value)
            {
                continue;
            }

            var effectiveLoc = live?.LocalizationState ?? robot.LocalizationState;
            if (!string.IsNullOrWhiteSpace(localizationState)
                && !string.Equals(effectiveLoc, localizationState.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(ToSummary(robot, model, live));
        }

        return result;
    }

    public async Task<RobotSummaryResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var row = await repository.GetWithModelAsync(id, cancellationToken);
        return row is null ? null : ToSummary(row.Value.Robot, row.Value.Model, sessions.Get(row.Value.Robot.Id));
    }

    public async Task<RobotOperationResult<RobotProvisioningResponse>> CreateAsync(
        CreateRobotRequest request,
        DeviceJsonEndpointOptions endpointOptions,
        CancellationToken cancellationToken)
    {
        if (request.ModelId == Guid.Empty)
            return RobotOperationResult<RobotProvisioningResponse>.BadRequest("ModelId is required.");
        if (string.IsNullOrWhiteSpace(request.Name))
            return RobotOperationResult<RobotProvisioningResponse>.BadRequest("Name is required.");

        var model = await repository.GetActiveModelAsync(request.ModelId, cancellationToken);
        if (model is null)
            return RobotOperationResult<RobotProvisioningResponse>.BadRequest("Active robot model not found.");

        var normalizedSerial = await GenerateNextSerialNumberAsync(model.Code, cancellationToken);

        string? overridesJson = null;
        if (request.ParamOverrides is JsonElement overridesEl
            && overridesEl.ValueKind != JsonValueKind.Null
            && overridesEl.ValueKind != JsonValueKind.Undefined)
        {
            if (overridesEl.ValueKind != JsonValueKind.Object)
                return RobotOperationResult<RobotProvisioningResponse>.BadRequest("param_overrides must be a JSON object.");
            overridesJson = overridesEl.GetRawText();
        }

        var robot = new RobotEntity(model.Id, request.Name, normalizedSerial, overridesJson);
        var rawSecret = RobotCredentialHasher.GenerateSecret();
        var credential = new RobotCredential(robot.Id, RobotCredentialHasher.HashSecret(rawSecret));

        await repository.AddRobotAsync(robot, cancellationToken);
        await repository.AddCredentialAsync(credential, cancellationToken);
        await repository.SaveChangesAsync(cancellationToken);

        var deviceJson = BuildDeviceJson(robot, rawSecret, endpointOptions);
        return RobotOperationResult<RobotProvisioningResponse>.Created(
            new RobotProvisioningResponse(ToSummary(robot, model, null), deviceJson));
    }

    public async Task<RobotOperationResult<RobotSummaryResponse>> UpdateAsync(
        Guid id,
        UpdateRobotRequest request,
        CancellationToken cancellationToken)
    {
        var robot = await repository.GetRobotForUpdateAsync(id, cancellationToken);
        if (robot is null)
            return RobotOperationResult<RobotSummaryResponse>.NotFound();
        if (robot.ProvisioningState == RobotProvisioningStates.Decommissioned)
            return RobotOperationResult<RobotSummaryResponse>.Conflict("Cannot update a decommissioned robot.");

        var targetModelId = request.ModelId != Guid.Empty ? request.ModelId : robot.ModelId;
        var model = await repository.GetActiveModelAsync(targetModelId, cancellationToken);
        if (model is null)
            return RobotOperationResult<RobotSummaryResponse>.BadRequest("Active robot model not found.");

        var name = string.IsNullOrWhiteSpace(request.Name) ? robot.Name : request.Name;
        string? overridesJson = robot.ParamOverrides;
        if (request.ParamOverrides is JsonElement overridesEl)
        {
            if (overridesEl.ValueKind == JsonValueKind.Null)
                overridesJson = null;
            else if (overridesEl.ValueKind == JsonValueKind.Object)
                overridesJson = overridesEl.GetRawText();
            else if (overridesEl.ValueKind != JsonValueKind.Undefined)
                return RobotOperationResult<RobotSummaryResponse>.BadRequest("param_overrides must be a JSON object or null.");
        }

        robot.UpdateDetails(model.Id, name, overridesJson);
        await repository.SaveChangesAsync(cancellationToken);

        var live = sessions.Get(robot.Id);
        if (live?.ConnectionState == RobotConnectionStates.Online)
        {
            try
            {
                await robotCommands.PublishCommandAsync(robot.Id, "sync_config", new { reason = "robot_updated" }, 30, cancellationToken);
            }
            catch
            {
                // Best-effort push; offline/disconnected robots sync on next boot.
            }
        }

        return RobotOperationResult<RobotSummaryResponse>.Ok(ToSummary(robot, model, live));
    }

    public async Task<RobotOperationResult<RobotProvisioningResponse>> ReissueCredentialsAsync(
        Guid id,
        DeviceJsonEndpointOptions endpointOptions,
        CancellationToken cancellationToken)
    {
        var robot = await repository.GetRobotForUpdateAsync(id, cancellationToken);
        if (robot is null)
            return RobotOperationResult<RobotProvisioningResponse>.NotFound();

        if (robot.ProvisioningState != RobotProvisioningStates.Registered)
            return RobotOperationResult<RobotProvisioningResponse>.Conflict(
                "Credentials can only be reissued while the robot is in REGISTERED state. Use Factory Reset for ACTIVE robots.");

        var model = await repository.GetModelByIdAsync(robot.ModelId, cancellationToken)
            ?? throw new InvalidOperationException("Robot model not found.");

        await RevokeAllActiveCredentialsAsync(id, cancellationToken);

        var rawSecret = RobotCredentialHasher.GenerateSecret();
        await repository.AddCredentialAsync(new RobotCredential(robot.Id, RobotCredentialHasher.HashSecret(rawSecret)), cancellationToken);
        await repository.SaveChangesAsync(cancellationToken);

        var deviceJson = BuildDeviceJson(robot, rawSecret, endpointOptions);
        return RobotOperationResult<RobotProvisioningResponse>.Ok(
            new RobotProvisioningResponse(ToSummary(robot, model, sessions.Get(robot.Id)), deviceJson));
    }

    public async Task<RobotOperationResult<RobotProvisioningResponse>> FactoryResetAsync(
        Guid id,
        DeviceJsonEndpointOptions endpointOptions,
        CancellationToken cancellationToken)
    {
        var robot = await repository.GetRobotForUpdateAsync(id, cancellationToken);
        if (robot is null)
            return RobotOperationResult<RobotProvisioningResponse>.NotFound();
        if (robot.ProvisioningState == RobotProvisioningStates.Decommissioned)
            return RobotOperationResult<RobotProvisioningResponse>.Conflict("Cannot factory-reset a decommissioned robot.");

        var model = await repository.GetModelByIdAsync(robot.ModelId, cancellationToken)
            ?? throw new InvalidOperationException("Robot model not found.");
        var wasOnline = sessions.Get(robot.Id)?.ConnectionState == RobotConnectionStates.Online;

        await RevokeAllActiveCredentialsAsync(id, cancellationToken);

        robot.FactoryReset();
        var rawSecret = RobotCredentialHasher.GenerateSecret();
        await repository.AddCredentialAsync(new RobotCredential(robot.Id, RobotCredentialHasher.HashSecret(rawSecret)), cancellationToken);
        await repository.SaveChangesAsync(cancellationToken);
        sessions.Evict(robot.Id);

        if (wasOnline)
        {
            try
            {
                await robotCommands.PublishCommandAsync(robot.Id, "factory_reset", new { reason = "admin_factory_reset" }, 30, cancellationToken);
            }
            catch
            {
                // Best-effort push; offline/disconnected robots reset locally via 192.168.4.1.
            }
        }

        var deviceJson = BuildDeviceJson(robot, rawSecret, endpointOptions);
        return RobotOperationResult<RobotProvisioningResponse>.Ok(
            new RobotProvisioningResponse(ToSummary(robot, model, null), deviceJson));
    }

    public async Task<RobotOperationResult<RobotSummaryResponse>> DecommissionAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var robot = await repository.GetRobotForUpdateAsync(id, cancellationToken);
        if (robot is null)
            return RobotOperationResult<RobotSummaryResponse>.NotFound();

        var model = await repository.GetModelByIdAsync(robot.ModelId, cancellationToken)
            ?? throw new InvalidOperationException("Robot model not found.");

        await RevokeAllActiveCredentialsAsync(id, cancellationToken);

        robot.Decommission();
        await repository.SaveChangesAsync(cancellationToken);
        sessions.Evict(robot.Id);

        return RobotOperationResult<RobotSummaryResponse>.Ok(ToSummary(robot, model, null));
    }

    public async Task<RobotOperationResult<DeviceConfigResponse>> GetDeviceConfigAsync(
        Guid robotId,
        string? headerSecret,
        bool authenticatedByRobotJwt,
        CancellationToken cancellationToken)
    {
        if (!authenticatedByRobotJwt)
        {
            if (string.IsNullOrWhiteSpace(headerSecret))
                return RobotOperationResult<DeviceConfigResponse>.Unauthorized("Invalid or revoked robot credentials.");

            var credentials = await repository.GetActiveCredentialsAsync(robotId, tracking: false, cancellationToken);
            if (!credentials.Any(c => RobotCredentialHasher.VerifySecret(headerSecret, c.SecretHash)))
                return RobotOperationResult<DeviceConfigResponse>.Unauthorized("Invalid or revoked robot credentials.");
        }

        var row = await repository.GetWithModelAsync(robotId, cancellationToken);
        if (row is null)
            return RobotOperationResult<DeviceConfigResponse>.NotFound("Robot not found.");

        var (robot, model) = row.Value;
        if (robot.ProvisioningState == RobotProvisioningStates.Decommissioned)
            return RobotOperationResult<DeviceConfigResponse>.Forbidden("Robot is decommissioned.");

        sessions.MarkConfigSynced(robot.Id);

        DeviceMapConfig? desiredActiveMap = null;
        if (robot.DesiredActiveMapId is Guid mapId)
            desiredActiveMap = await repository.GetDesiredMapConfigAsync(mapId, cancellationToken);

        return RobotOperationResult<DeviceConfigResponse>.Ok(new DeviceConfigResponse(
            robot.Id,
            robot.SerialNumber,
            robot.Name,
            robot.ProvisioningState,
            model.Code,
            model.GetCapabilities(),
            model.GetEffectiveParams(robot.ParamOverrides),
            desiredActiveMap));
    }

    public async Task<bool> VerifyMqttCredentialsAsync(
        Guid robotId,
        string rawSecret,
        CancellationToken cancellationToken)
    {
        var row = await repository.GetWithModelAsync(robotId, cancellationToken);
        if (row is null || row.Value.Robot.ProvisioningState == RobotProvisioningStates.Decommissioned)
            return false;

        var credentials = await repository.GetActiveCredentialsAsync(robotId, tracking: false, cancellationToken);
        return credentials.Any(c => RobotCredentialHasher.VerifySecret(rawSecret, c.SecretHash));
    }

    private async Task<string> GenerateNextSerialNumberAsync(string modelCode, CancellationToken cancellationToken)
    {
        var prefix = $"{SanitizeModelCodeForSerial(modelCode)}-";
        var existingSerials = await repository.GetSerialNumbersByPrefixAsync(prefix, cancellationToken);

        var maxSeq = 0;
        foreach (var serial in existingSerials)
        {
            if (!serial.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            var suffix = serial[prefix.Length..];
            if (int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var seq) && seq > maxSeq)
                maxSeq = seq;
        }

        var nextSeq = maxSeq + 1;
        var candidate = $"{prefix}{nextSeq:D4}";
        while (await repository.ExistsBySerialAsync(candidate, cancellationToken))
        {
            nextSeq++;
            candidate = $"{prefix}{nextSeq:D4}";
        }

        return candidate;
    }

    private static string SanitizeModelCodeForSerial(string modelCode)
    {
        var sb = new StringBuilder(modelCode.Length);
        var lastWasDash = false;
        foreach (var ch in modelCode.Trim().ToUpperInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(ch);
                lastWasDash = false;
            }
            else if ((ch == '-' || ch == '_' || char.IsWhiteSpace(ch)) && !lastWasDash && sb.Length > 0)
            {
                sb.Append('-');
                lastWasDash = true;
            }
        }

        var sanitized = sb.ToString().Trim('-');
        return string.IsNullOrEmpty(sanitized) ? "LIBBOT" : sanitized;
    }

    private async Task RevokeAllActiveCredentialsAsync(Guid robotId, CancellationToken cancellationToken)
    {
        var activeCreds = await repository.GetActiveCredentialsAsync(robotId, tracking: true, cancellationToken);
        var now = DateTime.UtcNow;
        foreach (var cred in activeCreds)
            cred.Revoke(now);
    }

    private static DeviceJsonPayload BuildDeviceJson(RobotEntity robot, string rawSecret, DeviceJsonEndpointOptions endpointOptions) => new(
        robot.Id,
        robot.SerialNumber,
        rawSecret,
        endpointOptions.BrokerHost,
        endpointOptions.BrokerPort,
        endpointOptions.BrokerUseTls,
        endpointOptions.ApiBaseUrl);

    private static RobotSummaryResponse ToSummary(RobotEntity robot, RobotModel model, RobotSessionSnapshot? live)
    {
        JsonElement? overrides = null;
        if (!string.IsNullOrWhiteSpace(robot.ParamOverrides))
        {
            using var doc = JsonDocument.Parse(robot.ParamOverrides);
            overrides = doc.RootElement.Clone();
        }

        return new RobotSummaryResponse(
            robot.Id,
            robot.ModelId,
            model.Code,
            robot.SerialNumber,
            robot.Name,
            robot.ProvisioningState,
            live?.ConnectionState ?? robot.ConnectionState,
            live?.LocalizationState ?? robot.LocalizationState,
            robot.DesiredActiveMapId,
            live?.ReportedActiveMapId ?? robot.ReportedActiveMapId,
            live?.NavigationReady ?? false,
            live?.MappingActive ?? false,
            live?.NavigationActive ?? false,
            live?.BatteryPct,
            live?.LastSeenAtUtc ?? robot.LastSeenAt,
            model.GetCapabilities(),
            model.GetEffectiveParams(robot.ParamOverrides),
            overrides);
    }
}
