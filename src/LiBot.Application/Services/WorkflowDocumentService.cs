using System.Text.Json;
using LiBot.Application.Models;
using LiBot.Application.Services.Workflow;
using LiBot.Application.Workflow;
using LiBot.Domain.Workflow;

namespace LiBot.Application.Services;

public sealed class WorkflowDocumentService(IWorkflowDocumentRepository repository) : IWorkflowDocumentService
{
    private static readonly HashSet<string> SupportedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "MOVE", "SCAN", "PROCESS_DATA", "EVALUATE", "DISPLAY", "WAIT", "NOTIFY", "OPEN_CAMERA", "CAPTURE_IMAGE", "END"
    };

    public IReadOnlyList<WorkflowTemplateResponse> GetTemplates() => WorkflowTemplates.All;

    public WorkflowTemplateResponse? GetTemplate(string templateId) =>
        WorkflowTemplates.All.FirstOrDefault(item =>
            item.Id.Equals(templateId, StringComparison.OrdinalIgnoreCase));

    public string? ValidateSteps(IReadOnlyList<WorkflowStepWriteRequest> steps)
    {
        if (steps.Count == 0) return "A workflow must contain at least one step.";
        if (steps.Any(item => !SupportedTypes.Contains(item.Type ?? string.Empty)))
            return "Workflow contains an unsupported step type. Supported types: " + string.Join(", ", SupportedTypes.Order());
        if (steps.Any(item => item.Sequence < 1)) return "Step sequence numbers must be positive.";
        if (steps.Select(item => item.Sequence).Distinct().Count() != steps.Count)
            return "Step sequence numbers must be unique.";

        var ordered = steps.OrderBy(item => item.Sequence).ToList();
        var ids = ordered.Select((item, index) => GetStepId(item.Configuration, item.Name, index)).ToList();
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Count)
            return "Workflow step ids must be unique.";

        for (var index = 0; index < ordered.Count; index++)
        {
            var step = ordered[index];
            var config = step.Configuration;
            if (config is null || config is { ValueKind: not JsonValueKind.Object })
                return $"Step '{ids[index]}' configuration must be a JSON object.";
            var objectConfiguration = config.Value;
            var stepConfiguration = objectConfiguration;
            if (objectConfiguration.TryGetProperty("params", out var parameters))
            {
                if (parameters.ValueKind != JsonValueKind.Object)
                    return $"Step '{ids[index]}' params must be a JSON object.";
                var hasId = objectConfiguration.TryGetProperty("id", out var envelopeId)
                    && envelopeId.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(envelopeId.GetString());
                var hasSequence = TryReadStepReference(objectConfiguration, "sequence", out _);
                if (!hasId && !hasSequence)
                    return $"Step '{ids[index]}' envelope id or sequence is required.";
                if (!objectConfiguration.TryGetProperty("type", out var envelopeType)
                    || envelopeType.ValueKind != JsonValueKind.String
                    || !string.Equals(envelopeType.GetString(), step.Type, StringComparison.OrdinalIgnoreCase))
                    return $"Step '{ids[index]}' envelope type must match the configured step type.";
                if (hasId && !hasSequence
                    && (!objectConfiguration.TryGetProperty("name", out var envelopeName)
                        || envelopeName.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(envelopeName.GetString())))
                    return $"Step '{ids[index]}' envelope name is required.";
                if (!objectConfiguration.TryGetProperty("output_mapping", out var outputMapping)
                    || outputMapping.ValueKind != JsonValueKind.Object)
                    return $"Step '{ids[index]}' output_mapping must be an object.";
                if (!objectConfiguration.TryGetProperty("transitions", out var envelopeTransitions)
                    || envelopeTransitions.ValueKind != JsonValueKind.Object)
                    return $"Step '{ids[index]}' transitions must be an object.";
                if (!objectConfiguration.TryGetProperty("policy", out var policy)
                    || policy.ValueKind != JsonValueKind.Object)
                    return $"Step '{ids[index]}' policy must be an object.";
                stepConfiguration = parameters;
            }
            if (string.Equals(step.Type, "MOVE", StringComparison.OrdinalIgnoreCase))
            {
                var targetMode = ReadString(stepConfiguration, "target_mode");
                var isRuntimeTargetMode = string.Equals(targetMode, "RUNTIME", StringComparison.OrdinalIgnoreCase);
                var hasTarget = stepConfiguration.TryGetProperty("target", out var target);
                var hasEndpointId = stepConfiguration.TryGetProperty("endpoint_id", out var endpointId);
                var hasEndpointName = stepConfiguration.TryGetProperty("endpoint_name", out var endpointName);
                var hasX = stepConfiguration.TryGetProperty("x", out var x);
                var hasY = stepConfiguration.TryGetProperty("y", out var y);
                if (!isRuntimeTargetMode && !hasTarget && !hasEndpointId && !hasEndpointName && !(hasX && hasY))
                    return $"MOVE step '{ids[index]}' needs target, endpoint_id, endpoint_name, or x/y coordinates.";
                if (hasEndpointId && endpointId.ValueKind != JsonValueKind.Null && (endpointId.ValueKind != JsonValueKind.String || !Guid.TryParse(endpointId.GetString(), out _)))
                    return $"MOVE step '{ids[index]}' endpoint_id must be a valid GUID.";
                if (hasEndpointName && endpointName.ValueKind != JsonValueKind.Null && (endpointName.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(endpointName.GetString())))
                    return $"MOVE step '{ids[index]}' endpoint_name cannot be empty.";
                if (hasX != hasY || (hasX && (!IsFiniteNumber(x) || !IsFiniteNumber(y))))
                    return $"MOVE step '{ids[index]}' coordinates must include finite numeric x and y values.";
                if (!isRuntimeTargetMode && hasTarget && target.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                    return $"MOVE step '{ids[index]}' target cannot be empty.";
                if (!isRuntimeTargetMode && hasTarget && target.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(target.GetString()))
                    return $"MOVE step '{ids[index]}' target cannot be empty.";
                if (!isRuntimeTargetMode && hasTarget && target.ValueKind == JsonValueKind.Object
                    && !(target.TryGetProperty("endpoint_id", out _) || target.TryGetProperty("id", out _)
                         || (target.TryGetProperty("x", out var targetX) && target.TryGetProperty("y", out var targetY)
                             && IsFiniteNumber(targetX) && IsFiniteNumber(targetY))))
                    return $"MOVE step '{ids[index]}' target must contain endpoint_id, id, or finite x/y coordinates.";
            }

            if (string.Equals(step.Type, "WAIT", StringComparison.OrdinalIgnoreCase))
            {
                var waitFor = ReadString(stepConfiguration, "wait_for") ?? "DURATION";
                if (waitFor is not ("USER_TOUCH" or "CONTEXT" or "DURATION" or "TIMEOUT"))
                    return $"WAIT step '{ids[index]}' has unsupported wait_for '{waitFor}'.";
                if (waitFor == "USER_TOUCH" && string.IsNullOrWhiteSpace(ReadString(stepConfiguration, "event_type")))
                    return $"WAIT step '{ids[index]}' with USER_TOUCH requires event_type.";
                if (stepConfiguration.TryGetProperty("allowed_values", out var allowedValues)
                    && allowedValues.ValueKind != JsonValueKind.Array)
                    return $"WAIT step '{ids[index]}' allowed_values must be an array.";
            }

            if (string.Equals(step.Type, "PROCESS_DATA", StringComparison.OrdinalIgnoreCase))
            {
                var action = ReadString(stepConfiguration, "action") ?? ReadString(stepConfiguration, "operation");
                var supportedActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "SEARCH_BOOK", "GET_BOOK_DETAIL", "SAVE_RATING", "SEARCH_FACILITY", "GET_FACILITY_DETAIL",
                    "SAVE_FACILITY_RATING", "RECORD_INVENTORY", "ADD_INVENTORY_ISSUE", "FINALIZE_INVENTORY",
                    "RECORD_PATROL_OBSERVATION", "GENERATE_PATROL_REPORT", "FINALIZE_PATROL", "IDENTITY",
                    "RESOLVE_INVENTORY_SCOPE", "ADVANCE_INVENTORY_SCOPE", "VERIFY_BOOK",
                    "UPDATE_BOOK_ITEM_INVENTORY_STATUS", "GENERATE_REPORT",
                    "ADVANCE_PATROL_ENDPOINT", "PATROL_SCOPE", "BUILD_PATROL_COVERAGE_PLAN", "CAPTURE_PATROL_ENDPOINT",
                    "CLASSIFY_PATROL_OBSERVATIONS", "UPDATE_PATH_COVERAGE"
                };
                if (string.IsNullOrWhiteSpace(action) || !supportedActions.Contains(action))
                    return $"PROCESS_DATA step '{ids[index]}' has unsupported action '{action ?? "<missing>"}'.";
            }

            if (string.Equals(step.Type, "EVALUATE", StringComparison.OrdinalIgnoreCase))
            {
                var operation = ReadString(stepConfiguration, "operator") ?? "EQUAL";
                if (operation.ToUpperInvariant() is not ("EQUAL" or "NOT_EQUAL" or "IN" or "LESS_THAN_OR_EQUAL" or "GREATER_THAN"))
                    return $"EVALUATE step '{ids[index]}' has unsupported operator '{operation}'.";
            }

            if (string.Equals(step.Type, "NOTIFY", StringComparison.OrdinalIgnoreCase))
            {
                var channel = ReadString(stepConfiguration, "channel") ?? "LOG";
                if (channel.ToUpperInvariant() is not ("LOG" or "SPEAKER_TTS" or "LIBRARIAN_WS" or "SYSTEM"))
                    return $"NOTIFY step '{ids[index]}' has unsupported channel '{channel}'.";
            }

            if (string.Equals(step.Type, "OPEN_CAMERA", StringComparison.OrdinalIgnoreCase))
            {
                if (stepConfiguration.TryGetProperty("fps", out var fpsElement))
                {
                    if (fpsElement.ValueKind != JsonValueKind.Number || !fpsElement.TryGetInt32(out var fps) || fps is < 1 or > 30)
                        return $"OPEN_CAMERA step '{ids[index]}' fps must be an integer between 1 and 30.";
                }
            }

            if (string.Equals(step.Type, "CAPTURE_IMAGE", StringComparison.OrdinalIgnoreCase))
            {
                if (stepConfiguration.TryGetProperty("filename_prefix", out var prefixElement)
                    && (prefixElement.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prefixElement.GetString())))
                {
                    return $"CAPTURE_IMAGE step '{ids[index]}' filename_prefix must be a non-empty string.";
                }
            }

            if (string.Equals(step.Type, "END", StringComparison.OrdinalIgnoreCase))
            {
                var status = ReadString(stepConfiguration, "result_status") ?? ReadString(stepConfiguration, "status") ?? "SUCCEEDED";
                if (status.ToUpperInvariant() is not ("SUCCEEDED" or "FAILED" or "CANCELLED"))
                    return $"END step '{ids[index]}' has unsupported status '{status}'.";
            }

            var transitionError = ValidateTransitions(objectConfiguration, ids, ids[index]);
            if (transitionError is not null) return transitionError;
        }

        return null;
    }

    public string? ValidateTasks(IReadOnlyList<WorkflowTaskWriteRequest> tasks)
    {
        if (tasks.Count == 0) return "A workflow must contain at least one task.";
        if (tasks.Any(item => item.Sequence < 1)) return "Workflow task sequence numbers must be positive.";
        if (tasks.Select(item => item.Sequence).Distinct().Count() != tasks.Count)
            return "Workflow task sequence numbers must be unique.";
        if (tasks.Any(item => string.IsNullOrWhiteSpace(item.Name)))
            return "Workflow task names are required.";
        if (tasks.Any(item => item.Steps is null || item.Steps.Count == 0))
            return "Every workflow task must contain at least one step.";

        var flattened = new List<WorkflowStepWriteRequest>();
        var sequence = 1;
        foreach (var task in tasks.OrderBy(item => item.Sequence))
        {
            if (task.Steps.Any(item => item.Sequence < 1))
                return $"Task '{task.Name}' step sequence numbers must be positive.";
            if (task.Steps.Select(item => item.Sequence).Distinct().Count() != task.Steps.Count)
                return $"Task '{task.Name}' step sequence numbers must be unique.";
            flattened.AddRange(task.Steps.OrderBy(item => item.Sequence).Select(step => step with { Sequence = sequence++ }));
        }
        return ValidateSteps(flattened);
    }

    public string? ValidateTasksForWorkflowType(string workflowType, IReadOnlyList<WorkflowTaskWriteRequest> tasks)
    {
        var taskError = ValidateTasks(tasks);
        if (taskError is not null) return taskError;

        if (!WorkflowTypeCatalog.IsSystemWorkflow(workflowType))
        {
            var customSteps = tasks.SelectMany(task => task.Steps).ToList();
            var disallowed = customSteps
                .Select(step => step.Type?.Trim().ToUpperInvariant() ?? string.Empty)
                .FirstOrDefault(type => !WorkflowTypeCatalog.IsCustomStepAllowed(type));
            if (disallowed is not null)
            {
                return $"Custom workflows only support basic steps ({string.Join(", ", WorkflowTypeCatalog.CustomAllowedStepTypes)}). Step type '{disallowed}' is not allowed.";
            }

            foreach (var step in customSteps)
            {
                var customError = ValidateCustomStepParameters(step);
                if (customError is not null) return customError;
            }
        }

        return null;
    }

    private static string? ValidateCustomStepParameters(WorkflowStepWriteRequest step)
    {
        if (step.Configuration is not { ValueKind: JsonValueKind.Object } config)
            return null;

        var stepConfig = config.TryGetProperty("params", out var parameters) && parameters.ValueKind == JsonValueKind.Object
            ? parameters
            : config;
        var stepType = step.Type?.Trim().ToUpperInvariant() ?? string.Empty;

        switch (stepType)
        {
            case "MOVE":
            {
                var targetMode = ReadString(stepConfig, "target_mode");
                if (!string.IsNullOrWhiteSpace(targetMode) &&
                    targetMode.ToUpperInvariant() is not ("RUNTIME" or "FIXED"))
                {
                    return $"MOVE step '{step.Name}' has unsupported target_mode '{targetMode}'. Allowed: RUNTIME, FIXED.";
                }

                if (string.Equals(targetMode, "FIXED", StringComparison.OrdinalIgnoreCase))
                {
                    if (!stepConfig.TryGetProperty("target", out var targetEl) || targetEl.ValueKind != JsonValueKind.Object ||
                        !targetEl.TryGetProperty("x", out var xEl) || !IsFiniteNumber(xEl) ||
                        !targetEl.TryGetProperty("y", out var yEl) || !IsFiniteNumber(yEl) ||
                        !targetEl.TryGetProperty("theta", out var thetaEl) || !IsFiniteNumber(thetaEl))
                    {
                        return $"MOVE step '{step.Name}' with target_mode 'FIXED' requires numeric target (x, y, theta).";
                    }

                    var mapIdStr = ReadString(stepConfig, "map_id");
                    if (!string.IsNullOrWhiteSpace(mapIdStr) && (!Guid.TryParse(mapIdStr, out var mapGuid) || mapGuid == Guid.Empty))
                    {
                        return $"MOVE step '{step.Name}' has invalid map_id.";
                    }
                }

                var speed = ReadString(stepConfig, "speed_mode") ?? ReadString(stepConfig, "speed");
                if (!string.IsNullOrWhiteSpace(speed) &&
                    speed.ToUpperInvariant() is not ("NORMAL" or "SLOW_GUIDE" or "PATROL"))
                {
                    return $"MOVE step '{step.Name}' has unsupported speed_mode '{speed}'. Allowed: NORMAL, SLOW_GUIDE, PATROL.";
                }

                var policy = ReadString(stepConfig, "obstacle_policy");
                if (!string.IsNullOrWhiteSpace(policy) &&
                    policy.ToUpperInvariant() is not ("WAIT_RESUME" or "WAIT" or "REROUTE" or "DETECT_AND_WAIT"))
                {
                    return $"MOVE step '{step.Name}' has unsupported obstacle_policy '{policy}'. Allowed: WAIT_RESUME, REROUTE, DETECT_AND_WAIT.";
                }
                break;
            }
            case "WAIT":
            {
                var waitFor = ReadString(stepConfig, "wait_for") ?? "DURATION";
                if (!string.Equals(waitFor, "DURATION", StringComparison.OrdinalIgnoreCase))
                {
                    return $"Custom WAIT step '{step.Name}' only supports wait_for 'DURATION'.";
                }

                var hasSeconds = stepConfig.TryGetProperty("time", out var secEl) ||
                                 stepConfig.TryGetProperty("seconds", out secEl) ||
                                 stepConfig.TryGetProperty("duration_sec", out secEl);
                if (!hasSeconds || !IsFiniteNumber(secEl) || secEl.GetDouble() <= 0 || secEl.GetDouble() > 3600)
                {
                    return $"Custom WAIT step '{step.Name}' requires duration_sec between 1 and 3600 seconds.";
                }
                break;
            }
            case "NOTIFY":
            {
                var channel = ReadString(stepConfig, "channel") ?? "SPEAKER_TTS";
                if (channel.ToUpperInvariant() is not ("SPEAKER_TTS" or "SYSTEM" or "LIBRARIAN_WS"))
                {
                    return $"Custom NOTIFY step '{step.Name}' only supports channels SPEAKER_TTS, SYSTEM, or LIBRARIAN_WS.";
                }

                var content = ReadString(stepConfig, "content") ?? ReadString(stepConfig, "message");
                if (string.IsNullOrWhiteSpace(content))
                {
                    return $"Custom NOTIFY step '{step.Name}' requires non-empty content.";
                }
                break;
            }
        }

        return null;
    }

    public string? ValidateStructurePreserved(WorkflowAggregate existing, IReadOnlyList<WorkflowTaskWriteRequest> updatedTasks)
    {
        var existingTasks = existing.Tasks.OrderBy(task => task.SequenceNumber).ToList();
        var incomingTasks = updatedTasks.OrderBy(task => task.Sequence).ToList();
        if (existingTasks.Count != incomingTasks.Count)
            return $"System workflow '{existing.Workflow.Type}' has a fixed structure and cannot add or remove tasks/steps.";

        for (var i = 0; i < existingTasks.Count; i++)
        {
            var existingTask = existingTasks[i];
            var incomingTask = incomingTasks[i];
            if (existingTask.SequenceNumber != incomingTask.Sequence)
                return $"System workflow '{existing.Workflow.Type}' cannot reorder task sequence {existingTask.SequenceNumber}.";

            var existingSteps = (existing.Steps.GetValueOrDefault(existingTask.Id) ?? [])
                .OrderBy(step => step.SequenceNo)
                .ToList();
            var incomingSteps = incomingTask.Steps.OrderBy(step => step.Sequence).ToList();
            if (existingSteps.Count != incomingSteps.Count)
                return $"System workflow '{existing.Workflow.Type}' has a fixed structure and cannot add or remove steps.";

            for (var j = 0; j < existingSteps.Count; j++)
            {
                if (!string.Equals(existingSteps[j].StepType, incomingSteps[j].Type?.Trim(), StringComparison.OrdinalIgnoreCase))
                    return $"System workflow '{existing.Workflow.Type}' cannot change step type '{existingSteps[j].StepType}' to '{incomingSteps[j].Type}'. Only step parameters may be updated.";
            }
        }

        return null;
    }

    public async Task<RobotWorkflowDocument?> BuildRobotDocumentAsync(
        Guid workflowId,
        CancellationToken cancellationToken)
    {
        var source = await repository.GetDocumentSourceAsync(workflowId, cancellationToken);
        if (source is null) return null;
        var workflow = source.Workflow;
        var tasks = source.Tasks;
        var taskSteps = source.Steps;
        var stepsByTask = taskSteps.GroupBy(item => item.Id)
            .ToDictionary(group => group.Key, group => group.ToList());

        var exportedTasks = new List<RobotWorkflowTaskDocument>(tasks.Count);
        var writeSteps = new List<WorkflowStepWriteRequest>();
        var globalIndex = 0;
        foreach (var task in tasks.OrderBy(item => item.SequenceNumber))
        {
            if (!stepsByTask.TryGetValue(task.Id, out var matching) || matching.Count == 0)
                throw new InvalidWorkflowDefinitionException(
                    $"Task '{task.Name}' must contain at least one configured step.");

            var exportedSteps = new List<RobotWorkflowStepDocument>(matching.Count);
            foreach (var taskStep in matching.OrderBy(item => item.SequenceNo))
            {
                if (!SupportedTypes.Contains(taskStep.StepType))
                    throw new InvalidWorkflowDefinitionException(
                        $"Step '{task.Name}' uses unsupported type '{taskStep.StepType}'.");

                var stepConfig = ParseConfiguration(taskStep.Configuration, task.Name);
                var stepName = ReadString(stepConfig, "name")
                    ?? (matching.Count == 1 ? task.Name : $"{task.Name} {taskStep.SequenceNo}");
                var stepId = GetStepId(stepConfig, stepName, globalIndex);
                var definition = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in stepConfig.EnumerateObject()) definition[property.Name] = property.Value.Clone();
                definition["id"] = JsonSerializer.SerializeToElement(stepId);
                definition["name"] = JsonSerializer.SerializeToElement(stepName);
                definition["type"] = JsonSerializer.SerializeToElement(taskStep.StepType.ToUpperInvariant());

                var nestedParameters = stepConfig.TryGetProperty("params", out var configuredParams);
                var movementConfig = nestedParameters ? configuredParams : stepConfig;
                var endpointId = ReadGuid(movementConfig, "endpoint_id");
                var endpointName = ReadString(movementConfig, "endpoint_name");
                var targetText = ReadString(movementConfig, "target");
                if (endpointId is null && endpointName is null && !string.IsNullOrWhiteSpace(targetText)
                    && !targetText.Contains("${", StringComparison.Ordinal))
                {
                    if (Guid.TryParse(targetText, out var targetId)) endpointId = targetId;
                    else endpointName = targetText;
                }
                if (endpointId is not null || endpointName is not null)
                {
                    var endpoint = await repository.GetActiveEndpointAsync(endpointId, endpointName, cancellationToken);
                    if (endpoint is null)
                        throw new InvalidWorkflowDefinitionException(
                            $"MOVE step '{stepName}' refers to an inactive or unknown endpoint.");
                    var updatedParameters = movementConfig.EnumerateObject()
                        .Where(property => !property.Name.Equals("endpoint_id", StringComparison.OrdinalIgnoreCase)
                            && !property.Name.Equals("endpoint_name", StringComparison.OrdinalIgnoreCase))
                        .ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.OrdinalIgnoreCase);
                    updatedParameters["target"] = JsonSerializer.SerializeToElement(new
                    {
                        x = endpoint.PositionX,
                        y = endpoint.PositionY,
                        theta = endpoint.Theta
                    });
                    if (nestedParameters) definition["params"] = JsonSerializer.SerializeToElement(updatedParameters);
                    else
                    {
                        definition.Remove("endpoint_id");
                        definition.Remove("endpoint_name");
                        definition["target"] = updatedParameters["target"];
                    }
                }
                else if (movementConfig.TryGetProperty("x", out var x) && movementConfig.TryGetProperty("y", out var y))
                {
                    var updatedParameters = movementConfig.EnumerateObject()
                        .Where(property => !property.Name.Equals("x", StringComparison.OrdinalIgnoreCase)
                            && !property.Name.Equals("y", StringComparison.OrdinalIgnoreCase)
                            && !property.Name.Equals("theta", StringComparison.OrdinalIgnoreCase))
                        .ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.OrdinalIgnoreCase);
                    updatedParameters["target"] = JsonSerializer.SerializeToElement(new
                    {
                        x = x.GetDouble(),
                        y = y.GetDouble(),
                        theta = movementConfig.TryGetProperty("theta", out var theta) ? theta.GetDouble() : 0d
                    });
                    if (nestedParameters) definition["params"] = JsonSerializer.SerializeToElement(updatedParameters);
                    else
                    {
                        definition["target"] = updatedParameters["target"];
                        definition.Remove("x");
                        definition.Remove("y");
                        definition.Remove("theta");
                    }
                }

                var exportedConfiguration = JsonSerializer.SerializeToElement(definition);
                exportedSteps.Add(new RobotWorkflowStepDocument(
                    taskStep.Id,
                    taskStep.SequenceNo,
                    taskStep.StepType.ToUpperInvariant(),
                    exportedConfiguration));
                writeSteps.Add(new WorkflowStepWriteRequest(
                    ++globalIndex,
                    taskStep.StepType,
                    stepName,
                    stepConfig,
                    taskStep.Description)
                {
                    Id = stepId
                });
            }
            exportedTasks.Add(new RobotWorkflowTaskDocument(
                task.Id,
                task.SequenceNumber,
                task.Name,
                task.Description,
                exportedSteps));
        }

        var validationError = ValidateSteps(writeSteps);
        if (validationError is not null) throw new InvalidWorkflowDefinitionException(validationError);

        return new RobotWorkflowDocument(
            1,
            workflow.Id,
            workflow.Name,
            workflow.Code ?? workflow.Type,
            exportedTasks);
    }

    private static JsonElement ParseConfiguration(string? configuration, string stepName)
    {
        if (string.IsNullOrWhiteSpace(configuration)) return JsonSerializer.SerializeToElement(new { });
        try
        {
            using var document = JsonDocument.Parse(configuration);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidWorkflowDefinitionException($"Step '{stepName}' configuration must be a JSON object.");
            return document.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            throw new InvalidWorkflowDefinitionException($"Step '{stepName}' contains invalid JSON configuration.", exception);
        }
    }

    private static string GetStepId(JsonElement? configuration, string? name, int index)
    {
        if (configuration is { ValueKind: JsonValueKind.Object } config)
        {
            if (config.TryGetProperty("id", out var configuredId)
                && configuredId.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(configuredId.GetString()))
                return configuredId.GetString()!;
            if (TryReadStepReference(config, "sequence", out var configuredSequence))
                return configuredSequence;
        }
        return string.IsNullOrWhiteSpace(name) ? $"step-{index + 1}" : name;
    }

    private static IEnumerable<string> TransitionTargets(JsonElement config)
    {
        var transitionProperties = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "on_success", "on_error", "on_timeout", "on_event", "on_cancel",
            "on_true", "on_false", "on_true_step", "on_false_step", "on_timeout_step", "on_cancel_step"
        };
        foreach (var property in config.EnumerateObject())
        {
            if (property.Name.Equals("transitions", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var transition in property.Value.EnumerateObject())
                    if (transitionProperties.Contains(transition.Name)
                        && TryReadStepReference(transition.Value, out var target))
                        yield return target;
            }
            else if (transitionProperties.Contains(property.Name)
                     && TryReadStepReference(property.Value, out var target))
            {
                yield return target;
            }
        }
    }

    private static string? ValidateTransitions(JsonElement config, IReadOnlyList<string> ids, string stepId)
    {
        var transitionProperties = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "on_success", "on_error", "on_timeout", "on_event", "on_cancel",
            "on_true", "on_false", "on_true_step", "on_false_step", "on_timeout_step", "on_cancel_step"
        };
        foreach (var property in config.EnumerateObject())
        {
            if (property.Name.Equals("transitions", StringComparison.OrdinalIgnoreCase))
            {
                if (property.Value.ValueKind != JsonValueKind.Object)
                    return $"Step '{stepId}' transitions must be an object.";
                foreach (var transition in property.Value.EnumerateObject())
                {
                    if (!transitionProperties.Contains(transition.Name))
                        return $"Step '{stepId}' has unsupported transition '{transition.Name}'.";
                    if (transition.Name != transition.Name.ToLowerInvariant())
                        return $"Step '{stepId}' transition names must use lowercase snake_case.";
                    if (!TryReadStepReference(transition.Value, out var target))
                        return $"Step '{stepId}' transition '{transition.Name}' must be a step id or sequence number.";
                    if (!ids.Contains(target, StringComparer.Ordinal) && !IsWorkflowCompletion(target, ids))
                        return $"Step '{stepId}' has a transition to unknown step '{target}'.";
                }
            }
            else if (transitionProperties.Contains(property.Name))
            {
                if (property.Name != property.Name.ToLowerInvariant())
                    return $"Step '{stepId}' transition names must use lowercase snake_case.";
                if (!TryReadStepReference(property.Value, out var target))
                    return $"Step '{stepId}' transition '{property.Name}' must be a step id or sequence number.";
                if (!ids.Contains(target, StringComparer.Ordinal) && !IsWorkflowCompletion(target, ids))
                    return $"Step '{stepId}' has a transition to unknown step '{target}'.";
            }
            else if (property.Name.StartsWith("on_", StringComparison.OrdinalIgnoreCase))
            {
                return $"Step '{stepId}' has unsupported transition '{property.Name}'.";
            }
        }
        return null;
    }

    private static bool IsFiniteNumber(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number);

    private static bool TryReadStepReference(JsonElement element, out string reference)
    {
        if (element.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(element.GetString()))
        {
            reference = element.GetString()!;
            return true;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var sequence) && sequence > 0)
        {
            reference = sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        reference = string.Empty;
        return false;
    }

    private static bool TryReadStepReference(JsonElement configuration, string propertyName, out string reference)
    {
        reference = string.Empty;
        return configuration.TryGetProperty(propertyName, out var value) && TryReadStepReference(value, out reference);
    }

    private static bool IsWorkflowCompletion(string target, IReadOnlyList<string> ids) =>
        int.TryParse(target, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
            out var targetSequence)
        && ids.All(id => int.TryParse(id, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out _))
        && targetSequence == ids.Max(id => int.Parse(id, System.Globalization.CultureInfo.InvariantCulture)) + 1;

    private static Guid? ReadGuid(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && Guid.TryParse(value.GetString(), out var parsed) ? parsed : null;

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}

