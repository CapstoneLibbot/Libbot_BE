using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Robot;

namespace LiBot.Application.Services;

public sealed class RobotModelService(
    IRobotModelRepository repository,
    IRobotSessionRegistry sessions,
    IRobotCommandClient robotCommands) : IRobotModelService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<RobotModelResponse>> GetAllAsync(
        bool includeInactive,
        CancellationToken cancellationToken)
    {
        var items = await repository.GetAllAsync(includeInactive, cancellationToken);
        return items.Select(ToResponse).ToList();
    }

    public async Task<RobotModelResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var model = await repository.GetByIdAsync(id, tracking: false, cancellationToken);
        return model is null ? null : ToResponse(model);
    }

    public async Task<RobotOperationResult<RobotModelResponse>> CreateAsync(
        RobotModelUpsertRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Code))
            return RobotOperationResult<RobotModelResponse>.BadRequest("Model code is required.");

        var normalizedCode = request.Code.Trim().ToUpperInvariant();
        if (await repository.ExistsByCodeAsync(normalizedCode, excludeId: null, cancellationToken))
            return RobotOperationResult<RobotModelResponse>.Conflict($"Robot model '{normalizedCode}' already exists.");

        var capabilitiesJson = request.Capabilities is not null
            ? JsonSerializer.Serialize(request.Capabilities, JsonOptions)
            : RobotModel.DefaultCapabilitiesJson;
        var defaultParamsJson = request.DefaultParams is not null
            ? JsonSerializer.Serialize(request.DefaultParams, JsonOptions)
            : RobotModel.DefaultParamsJson;

        var model = new RobotModel(normalizedCode, capabilitiesJson, defaultParamsJson, request.IsActive ?? true);
        await repository.AddAsync(model, cancellationToken);
        await repository.SaveChangesAsync(cancellationToken);

        return RobotOperationResult<RobotModelResponse>.Created(ToResponse(model));
    }

    public async Task<RobotOperationResult<RobotModelResponse>> UpdateAsync(
        Guid id,
        RobotModelUpsertRequest request,
        CancellationToken cancellationToken)
    {
        var model = await repository.GetByIdAsync(id, tracking: true, cancellationToken);
        if (model is null)
            return RobotOperationResult<RobotModelResponse>.NotFound();

        if (string.IsNullOrWhiteSpace(request.Code))
            return RobotOperationResult<RobotModelResponse>.BadRequest("Model code is required.");

        var normalizedCode = request.Code.Trim().ToUpperInvariant();
        if (await repository.ExistsByCodeAsync(normalizedCode, excludeId: id, cancellationToken))
            return RobotOperationResult<RobotModelResponse>.Conflict($"Robot model '{normalizedCode}' already exists.");

        var capabilitiesJson = request.Capabilities is not null
            ? JsonSerializer.Serialize(request.Capabilities, JsonOptions)
            : model.Capabilities;
        var defaultParamsJson = request.DefaultParams is not null
            ? JsonSerializer.Serialize(request.DefaultParams, JsonOptions)
            : model.DefaultParams;

        model.Update(normalizedCode, capabilitiesJson, defaultParamsJson, request.IsActive ?? model.IsActive);
        await repository.SaveChangesAsync(cancellationToken);

        var affectedRobots = await repository.GetActiveRobotIdsByModelAsync(id, cancellationToken);
        foreach (var robotId in affectedRobots)
        {
            var session = sessions.Get(robotId);
            if (session?.ConnectionState == RobotConnectionStates.Online)
            {
                try
                {
                    await robotCommands.PublishCommandAsync(robotId, "sync_config", new { reason = "model_updated" }, 30, cancellationToken);
                }
                catch
                {
                    // Best-effort push; offline/disconnected robots sync on next boot.
                }
            }
        }

        return RobotOperationResult<RobotModelResponse>.Ok(ToResponse(model));
    }

    private static RobotModelResponse ToResponse(RobotModel model) => new(
        model.Id,
        model.Code,
        model.GetCapabilities(),
        model.GetEffectiveParams(null),
        model.IsActive,
        model.CreatedAt,
        model.UpdatedAt);
}
