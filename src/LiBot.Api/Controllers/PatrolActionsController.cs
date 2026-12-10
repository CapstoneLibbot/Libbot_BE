using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Services.Robot;
using LiBot.Api.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
[Route("api/workflow-data/patrol/actions")]
public sealed class PatrolActionsController(
    IWorkflowDataService dataService,
    IRobotRuntimeService runtimes,
    IPatrolNotificationPublisher patrolNotifications,
    ILogger<PatrolActionsController> logger) : ControllerBase
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ActionLocks = new(StringComparer.Ordinal);
    private static readonly HashSet<string> SupportedActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "PATROL_SCOPE",
        "BUILD_PATROL_COVERAGE_PLAN",
        "CAPTURE_PATROL_ENDPOINT",
        "CLASSIFY_PATROL_OBSERVATIONS",
        "UPDATE_PATH_COVERAGE",
        "GENERATE_PATROL_REPORT"
    };

    [HttpPost]
    public async Task<IActionResult> Execute(PatrolActionRequest request, CancellationToken cancellationToken)
    {
        if (request.JobId == Guid.Empty || string.IsNullOrWhiteSpace(request.RuntimeId)
            || string.IsNullOrWhiteSpace(request.Action) || request.Payload.ValueKind != JsonValueKind.Object
            || string.IsNullOrWhiteSpace(request.IdempotencyKey))
            return BadRequest(new { message = "jobId, runtimeId, action, object payload and idempotencyKey are required." });

        var action = request.Action.Trim().ToUpperInvariant();
        if (!SupportedActions.Contains(action))
            return BadRequest(new { message = $"Unsupported patrol action '{action}'." });
        var runtimeId = request.RuntimeId.Trim().ToLowerInvariant();
        if (runtimeId is not ("real" or "sim"))
            return BadRequest(new { message = "runtimeId must be 'real' or 'sim'." });

        var job = await dataService.GetJobAsync(request.JobId, cancellationToken);
        var activeSimulation = runtimeId == "sim"
            && SimulationExecutionStore.TryGetExecution(request.JobId, out _, out var activeRuntime)
            && string.Equals(activeRuntime, "sim", StringComparison.OrdinalIgnoreCase);
        if (job is null && !activeSimulation) return NotFound(new { message = "Job task not found." });
        if (job is not null && !string.Equals(job.RuntimeId, runtimeId, StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message = "Runtime does not match the job." });
        if (runtimeId == "sim" && !activeSimulation)
            return Conflict(new { message = "No active in-memory simulation exists for this job." });

        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            action + ":" + request.Payload.GetRawText())));
        var cacheKey = $"{request.JobId:N}:{request.IdempotencyKey.Trim()}";
        var gate = ActionLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var cached = await FindCachedActionAsync(request.JobId, runtimeId, request.IdempotencyKey.Trim(), cancellationToken);
            if (cached is not null)
            {
                if (!string.Equals(cached.Fingerprint, fingerprint, StringComparison.Ordinal))
                    return Conflict(new { message = "idempotencyKey was already used with a different action or payload." });
                return Ok(cached.Response);
            }

            ActionResult result;
            try
            {
                result = await RunActionAsync(action, request, runtimeId, cancellationToken);
            }
            catch (PatrolActionException exception)
            {
                return StatusCode(exception.StatusCode, new { message = exception.Message });
            }

            var response = new
            {
                action_status = "SUCCEEDED",
                data = result.Data,
                request_id = Guid.NewGuid(),
                affected_records = result.AffectedRecords
            };
            var idempotencyRecord = JsonSerializer.Serialize(new
            {
                key = request.IdempotencyKey.Trim(),
                fingerprint,
                result = response
            });
            if (runtimeId == "sim")
                SimulationWorkflowDataStore.AddPatrolAction(request.JobId, request.IdempotencyKey.Trim(), fingerprint, response);
            else
                await dataService.AppendJobStepDataAsync(request.JobId, "PATROL_ACTION_IDEMPOTENCY", idempotencyRecord, cancellationToken);
            return Ok(response);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<ActionResult> RunActionAsync(
        string action,
        PatrolActionRequest request,
        string runtimeId,
        CancellationToken cancellationToken) => action switch
    {
        "PATROL_SCOPE" => await ResolveScopeAsync(request, runtimeId, cancellationToken),
        "BUILD_PATROL_COVERAGE_PLAN" => await BuildCoveragePlanAsync(request, runtimeId, cancellationToken),
        "CAPTURE_PATROL_ENDPOINT" => await CaptureEndpointAsync(request, runtimeId, cancellationToken),
        "CLASSIFY_PATROL_OBSERVATIONS" => await ClassifyObservationsAsync(request, runtimeId, cancellationToken),
        "UPDATE_PATH_COVERAGE" => await UpdateCoverageAsync(request, runtimeId, cancellationToken),
        "GENERATE_PATROL_REPORT" => await GenerateReportAsync(request, runtimeId, cancellationToken),
        _ => throw new PatrolActionException(StatusCodes.Status400BadRequest, "Unsupported patrol action.")
    };

    private async Task<ActionResult> CaptureEndpointAsync(
        PatrolActionRequest request, string runtimeId, CancellationToken cancellationToken)
    {
        var payload = request.Payload;
        var endpointId = OptionalGuid(payload, "endpoint_id");
        var endpointName = ReadString(payload, "endpoint_name");
        var pathId = ReadString(payload, "path_id");
        var moveStatus = ReadString(payload, "move_status") ?? "COMPLETED";
        var captureRecord = JsonSerializer.Serialize(new
        {
            execution_id = ReadString(payload, "execution_id"),
            path_id = pathId,
            endpoint_id = endpointId,
            endpoint_name = endpointName,
            move_status = moveStatus,
            captured_at_utc = DateTime.UtcNow,
            capture = TryGet(payload, "capture", out var captureInfo) ? captureInfo : default
        });
        if (runtimeId != "sim")
            await dataService.AppendJobStepDataAsync(request.JobId, "PATROL_ENDPOINT_CAPTURE", captureRecord, cancellationToken);

        return new ActionResult(new
        {
            captured = true,
            endpoint_id = endpointId,
            endpoint_name = endpointName,
            path_id = pathId,
            move_status = moveStatus
        }, 1);
    }

    private async Task<ActionResult> ResolveScopeAsync(
        PatrolActionRequest request, string runtimeId, CancellationToken cancellationToken)
    {
        var payload = request.Payload;
        var mapId = RequiredGuid(payload, "map_id");
        var map = await dataService.GetPatrolMapAsync(mapId, cancellationToken)
            ?? throw new PatrolActionException(StatusCodes.Status400BadRequest, "map_id does not identify a configured library map.");
        EnsureRuntimeMap(runtimeId, mapId);
        if (!string.Equals(map.Status, "Active", StringComparison.OrdinalIgnoreCase))
            throw new PatrolActionException(StatusCodes.Status409Conflict, "Patrol map is not active.");

        var requestedFloorId = OptionalGuid(payload, "floor_id");
        if (requestedFloorId is not null && requestedFloorId != map.FloorId)
            throw new PatrolActionException(StatusCodes.Status400BadRequest, "floor_id does not match the selected map.");
        var scopeType = ReadString(payload, "scope_type")?.Trim().ToUpperInvariant() ?? "ENDPOINTS";
        if (scopeType != "ENDPOINTS")
            throw new PatrolActionException(StatusCodes.Status400BadRequest, "Only ENDPOINTS patrol scope is supported.");

        var endpointIds = ReadGuidArray(payload, "target_endpoints");
        if (endpointIds.Count == 0)
            throw new PatrolActionException(StatusCodes.Status400BadRequest, "target_endpoints must contain at least one endpoint id.");
        if (endpointIds.Distinct().Count() != endpointIds.Count)
            throw new PatrolActionException(StatusCodes.Status400BadRequest, "target_endpoints must not contain duplicates.");
        await ValidateEndpointsAsync(mapId, endpointIds, cancellationToken);

        return new ActionResult(new
        {
            map_id = mapId,
            floor_id = requestedFloorId ?? map.FloorId,
            scope_type = scopeType,
            target_endpoints = endpointIds
        }, 0);
    }

    private async Task<ActionResult> BuildCoveragePlanAsync(
        PatrolActionRequest request, string runtimeId, CancellationToken cancellationToken)
    {
        var payload = request.Payload;
        var mapId = RequiredGuid(payload, "map_id");
        EnsureRuntimeMap(runtimeId, mapId);
        var targetIds = ReadGuidArray(payload, "target_endpoints");
        if (targetIds.Count == 0)
            throw new PatrolActionException(StatusCodes.Status400BadRequest, "target_endpoints must contain at least one endpoint id.");
        var endpointRecords = await ValidateEndpointsAsync(mapId, targetIds, cancellationToken);
        var endpointById = endpointRecords.ToDictionary(item => item.Id);

        List<JsonElement> remainingPaths;
        var suppliedRemainingPaths = TryGet(payload, "remaining_paths", out var suppliedPaths)
            && suppliedPaths.ValueKind == JsonValueKind.Array;
        var routeIds = suppliedRemainingPaths
            ? suppliedPaths.EnumerateArray()
                .Select(item => TryGet(item, "target", out var targetElement) && TryGet(targetElement, "endpoint_id", out var idElement)
                    && idElement.ValueKind == JsonValueKind.String && Guid.TryParse(idElement.GetString(), out var id) ? id : Guid.Empty)
                .Where(id => id != Guid.Empty).ToList()
            : targetIds.ToList();
        if (suppliedRemainingPaths && routeIds.Count == 0)
            remainingPaths = [];
        else
        {
            var pose = TryGet(payload, "current_pose", out var poseValue) && poseValue.ValueKind == JsonValueKind.Object
                ? poseValue
                : runtimes.Get(runtimeId)?.Telemetry is { } telemetry
                    ? JsonSerializer.SerializeToElement(new { x = telemetry.Pose.X, y = telemetry.Pose.Y, theta = telemetry.Pose.Yaw })
                    : default;
            if (pose.ValueKind != JsonValueKind.Object && suppliedRemainingPaths)
            {
                // Older workflow clients do not send the updated pose after a skipped path.
                remainingPaths = suppliedPaths.EnumerateArray().Select(item => item.Clone()).ToList();
                goto RouteReady;
            }
            if (pose.ValueKind != JsonValueKind.Object)
                throw new PatrolActionException(StatusCodes.Status409Conflict, "Robot current pose is unavailable for patrol route planning.");
            var startX = RequiredFiniteNumber(pose, "x");
            var startY = RequiredFiniteNumber(pose, "y");
            var startTheta = OptionalFiniteNumber(pose, "theta") ?? OptionalFiniteNumber(pose, "yaw") ?? 0d;
            var route = new List<object>(routeIds.Count);
            Guid? previousEndpoint = null;
            var previousName = "Current robot pose";
            var previousX = startX;
            var previousY = startY;
            var previousTheta = startTheta;
            for (var index = 0; index < routeIds.Count; index++)
            {
                var endpoint = endpointById[routeIds[index]];
                var fromEndpoint = new
                {
                    endpoint_id = previousEndpoint,
                    name = previousName,
                    x = previousX,
                    y = previousY,
                    theta = previousTheta
                };
                var destination = new
                {
                    endpoint_id = endpoint.Id,
                    name = endpoint.Name,
                    x = endpoint.X,
                    y = endpoint.Y,
                    theta = endpoint.Theta
                };
                route.Add(new
                {
                    path_id = Guid.NewGuid(),
                    from_endpoint_id = previousEndpoint,
                    to_endpoint_id = endpoint.Id,
                    from_endpoint = fromEndpoint,
                    target = destination,
                    path_index = index + 1,
                    total_paths = targetIds.Count
                });
                previousEndpoint = endpoint.Id;
                previousName = endpoint.Name;
                previousX = endpoint.X;
                previousY = endpoint.Y;
                previousTheta = endpoint.Theta;
            }
            remainingPaths = route.Select(item => JsonSerializer.SerializeToElement(item)).ToList();
        }

    RouteReady:
        if (remainingPaths.Count == 0)
            throw new PatrolActionException(StatusCodes.Status409Conflict, "There are no remaining patrol paths to dispatch.");
        var currentPath = remainingPaths[0];
        var rest = remainingPaths.Skip(1).ToArray();
        var currentEndpoint = TryGet(currentPath, "from_endpoint", out var currentPathStart)
            ? currentPathStart.Clone()
            : JsonSerializer.SerializeToElement(new { });
        var nextEndpoint = TryGet(currentPath, "target", out var target) ? target.Clone() : JsonSerializer.SerializeToElement(new { });
        var totalPaths = TryGet(currentPath, "total_paths", out var total) && total.TryGetInt32(out var totalCount) ? totalCount : targetIds.Count;
        var data = new
        {
            current_endpoint = currentEndpoint,
            next_endpoint = nextEndpoint,
            current_path = currentPath,
            remaining_paths = rest,
            remaining_paths_count = rest.Length,
            total_paths = totalPaths
        };
        return new ActionResult(data, 0);
    }

    private async Task<ActionResult> ClassifyObservationsAsync(
        PatrolActionRequest request, string runtimeId, CancellationToken cancellationToken)
    {
        var pathId = RequiredString(request.Payload, "path_id");
        var executionId = ReadString(request.Payload, "execution_id");
        var observations = TryGet(request.Payload, "observations", out var values) && values.ValueKind == JsonValueKind.Array
            ? values.EnumerateArray().ToArray()
            : Array.Empty<JsonElement>();
        var events = new List<object>(observations.Length);
        foreach (var observation in observations)
        {
            var category = ReadObservationCategory(observation);
            var existingEvidenceId = OptionalGuid(observation, "evidence_id");
            var requestedSeverity = ReadString(observation, "severity")?.Trim().ToUpperInvariant();
            var severity = requestedSeverity is "LOW" or "MEDIUM" or "HIGH" or "CRITICAL"
                ? requestedSeverity
                : category is "FALLEN_BOOK" or "OBSTACLE_BLOCKING" or "OBSTACLE" ? "HIGH" : "MEDIUM";
            var item = new
            {
                event_id = Guid.NewGuid(),
                evidence_id = existingEvidenceId,
                job_id = request.JobId,
                runtime_id = runtimeId,
                execution_id = executionId,
                path_id = pathId,
                category,
                severity,
                observation,
                observed_at = DateTime.UtcNow
            };
            events.Add(item);
            // Observations uploaded via /api/workflow-data/patrol/evidence already have a full PATROL_OBSERVATION row.
            if (existingEvidenceId.HasValue && existingEvidenceId.Value != Guid.Empty)
                continue;
            if (runtimeId == "sim")
            {
                SimulationWorkflowDataStore.AddPatrolObservation(request.JobId, item);
                SimulationWorkflowDataStore.AddPatrolCategory(request.JobId, category);
            }
            else
            {
                await dataService.AppendJobStepDataAsync(request.JobId, "PATROL_OBSERVATION", JsonSerializer.Serialize(item), cancellationToken);
            }
        }

        var classificationData = JsonSerializer.Serialize(new { job_id = request.JobId, runtime_id = runtimeId, execution_id = executionId, path_id = pathId, events });
        var jobEventId = runtimeId == "sim"
            ? Guid.NewGuid()
            : await dataService.AppendJobStepDataAsync(request.JobId, "PATROL_OBSERVATIONS_CLASSIFIED", classificationData, cancellationToken);
        if (runtimeId == "sim")
            SimulationWorkflowDataStore.AddPatrolObservation(request.JobId, new { event_type = "PATROL_OBSERVATIONS_CLASSIFIED", job_event_id = jobEventId, execution_id = executionId, path_id = pathId, events });
        return new ActionResult(new { events, job_event_id = jobEventId }, events.Count);
    }

    private async Task<ActionResult> UpdateCoverageAsync(
        PatrolActionRequest request, string runtimeId, CancellationToken cancellationToken)
    {
        var pathId = RequiredString(request.Payload, "path_id");
        var requestedStatus = ReadString(request.Payload, "status")?.Trim().ToUpperInvariant() ?? "AUTO";
        var moveStatus = ReadString(request.Payload, "move_status")?.Trim().ToUpperInvariant();
        var status = requestedStatus == "AUTO"
            ? moveStatus == "COMPLETED" ? "COVERED" : "SKIPPED"
            : requestedStatus;
        if (status is not ("COVERED" or "SKIPPED"))
            throw new PatrolActionException(StatusCodes.Status400BadRequest, "Path coverage status must be COVERED, SKIPPED or AUTO.");
        if (status == "COVERED" && moveStatus is not null && moveStatus != "COMPLETED")
            throw new PatrolActionException(StatusCodes.Status400BadRequest, "A path can only be COVERED after a successful MOVE.");
        var jobEventId = RequiredGuid(request.Payload, "job_event_id");
        var executionId = ReadString(request.Payload, "execution_id");
        var fromEndpointId = OptionalGuid(request.Payload, "from_endpoint_id");
        var fromEndpointName = ReadString(request.Payload, "from_endpoint_name");
        var toEndpointId = OptionalGuid(request.Payload, "to_endpoint_id");
        var toEndpointName = ReadString(request.Payload, "to_endpoint_name");
        var actualDistance = OptionalFiniteNumber(request.Payload, "actual_distance_m") ?? 0d;
        if (actualDistance < 0)
            throw new PatrolActionException(StatusCodes.Status400BadRequest, "actual_distance_m cannot be negative.");
        var durationSec = OptionalFiniteNumber(request.Payload, "duration_sec");
        var avoidedObstaclesCount = Math.Max(0, ReadInt(request.Payload, "avoided_obstacles_count") ?? 0);
        var remaining = TryGet(request.Payload, "remaining_paths", out var remainingValue) && remainingValue.ValueKind == JsonValueKind.Array
            ? remainingValue.EnumerateArray().Select(item => item.Clone()).ToArray()
            : Array.Empty<JsonElement>();
        var planned = Math.Max(1, ReadInt(request.Payload, "planned_path_count") ?? 1);

        var priorCoverage = runtimeId == "sim"
            ? SimulationWorkflowDataStore.GetPatrolCoverage(request.JobId)
            : (await dataService.GetJobEventDataAsync(request.JobId, "PATROL_PATH_COVERAGE", cancellationToken))
                .Where(data => MatchesExecution(data, executionId)).Where(data => !string.IsNullOrWhiteSpace(data))
                .Select(data => ParseElement(data!)).Where(item => item.ValueKind == JsonValueKind.Object).ToArray();
        var priorCount = priorCoverage.Count(item => ReadString(item, "status") == "COVERED");
        var coveredAt = DateTime.UtcNow;
        var coverageEvent = new
        {
            job_id = request.JobId,
            runtime_id = runtimeId,
            execution_id = executionId,
            job_event_id = jobEventId,
            path_id = pathId,
            from_endpoint_id = fromEndpointId,
            from_endpoint_name = fromEndpointName,
            to_endpoint_id = toEndpointId,
            to_endpoint_name = toEndpointName,
            status,
            actual_distance_m = actualDistance,
            duration_sec = durationSec,
            avoided_obstacles_count = avoidedObstaclesCount,
            failure_message = status == "SKIPPED" ? ReadString(request.Payload, "move_message") : null,
            covered_at = coveredAt,
            planned_path_count = planned
        };
        Guid coverageEventId;
        if (runtimeId == "sim")
        {
            SimulationWorkflowDataStore.AddPatrolCoverage(request.JobId, coverageEvent);
            coverageEventId = Guid.NewGuid();
        }
        else
        {
            coverageEventId = await dataService.AppendJobStepDataAsync(request.JobId, "PATROL_PATH_COVERAGE", JsonSerializer.Serialize(coverageEvent), cancellationToken);
        }
        var covered = priorCount + (status == "COVERED" ? 1 : 0);
        return new ActionResult(new
        {
            coverage = new
            {
                coverage_event_id = coverageEventId,
                job_event_id = jobEventId,
                path_id = pathId,
                from_endpoint_name = fromEndpointName,
                to_endpoint_name = toEndpointName,
                status,
                covered_paths = covered,
                total_paths = planned,
                coverage_percent = Math.Min(100d, 100d * covered / planned),
                actual_distance_m = actualDistance,
                duration_sec = durationSec,
                avoided_obstacles_count = avoidedObstaclesCount,
                covered_at = coveredAt
            },
            remaining_paths = remaining,
            remaining_paths_count = remaining.Length,
            total_paths = planned
        }, 1);
    }

    private async Task<ActionResult> GenerateReportAsync(
        PatrolActionRequest request, string runtimeId, CancellationToken cancellationToken)
    {
        var executionId = ReadString(request.Payload, "execution_id");
        var requestedStatus = ReadString(request.Payload, "status")?.Trim().ToUpperInvariant();
        var plannedEndpointIds = ReadGuidArray(request.Payload, "target_endpoints");
        var observationData = runtimeId == "sim"
            ? SimulationWorkflowDataStore.GetPatrolObservations(request.JobId)
                .Where(item => ReadString(item, "event_type") is null
                    && string.Equals(ReadString(item, "execution_id"), executionId, StringComparison.Ordinal))
                .ToArray()
            : (await dataService.GetJobEventDataAsync(request.JobId, "PATROL_OBSERVATION", cancellationToken))
                .Where(data => MatchesExecution(data, executionId)).Where(data => !string.IsNullOrWhiteSpace(data))
                .Select(data => ParseElement(data!)).ToArray();
        var captureData = runtimeId == "sim"
            ? SimulationWorkflowDataStore.GetPatrolObservations(request.JobId)
                .Where(item => string.Equals(ReadString(item, "event_type"), "PATROL_ENDPOINT_CAPTURE", StringComparison.OrdinalIgnoreCase))
                .Where(item => string.Equals(ReadString(item, "execution_id"), executionId, StringComparison.Ordinal))
                .ToArray()
            : (await dataService.GetJobEventDataAsync(request.JobId, "PATROL_ENDPOINT_CAPTURE", cancellationToken))
                .Where(data => MatchesExecution(data, executionId)).Where(data => !string.IsNullOrWhiteSpace(data))
                .Select(data => ParseElement(data!)).ToArray();
        observationData = observationData.Concat(captureData
            .Where(item => !string.IsNullOrWhiteSpace(ReadString(item, "category")))).ToArray();
        var coverageData = runtimeId == "sim"
            ? SimulationWorkflowDataStore.GetPatrolCoverage(request.JobId)
                .Where(item => string.Equals(ReadString(item, "execution_id"), executionId, StringComparison.Ordinal)).ToArray()
            : (await dataService.GetJobEventDataAsync(request.JobId, "PATROL_PATH_COVERAGE", cancellationToken))
                .Where(data => MatchesExecution(data, executionId)).Where(data => !string.IsNullOrWhiteSpace(data))
                .Select(data => ParseElement(data!)).ToArray();
        var coveredCount = coverageData.Count(item => ReadString(item, "status") == "COVERED");
        var coveredEndpointIds = coverageData.Where(item => ReadString(item, "status") == "COVERED")
            .Select(item => OptionalGuid(item, "to_endpoint_id")).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray();
        var skippedEndpointIds = coverageData.Where(item => ReadString(item, "status") == "SKIPPED")
            .Select(item => OptionalGuid(item, "to_endpoint_id")).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray();
        var totalPaths = Math.Max(coverageData.Select(item => ReadInt(item, "planned_path_count") ?? 0).DefaultIfEmpty(0).Max(),
            plannedEndpointIds.Count);
        var endpointCaptureCount = captureData.Count(item =>
            string.Equals(ReadString(item, "upload_status"), "UPLOADED", StringComparison.OrdinalIgnoreCase)
            || runtimeId == "sim" && string.Equals(ReadString(item, "capture_status"), "SIMULATED", StringComparison.OrdinalIgnoreCase));
        var captureFailureCount = captureData.Count(item =>
            string.Equals(ReadString(item, "upload_status"), "FAILED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ReadString(item, "capture_status"), "FAILED", StringComparison.OrdinalIgnoreCase));
        var visitedEndpointCount = coveredEndpointIds.Length;
        var skippedEndpointCount = Math.Max(skippedEndpointIds.Length, Math.Max(0, plannedEndpointIds.Count - visitedEndpointCount));
        var plannedEndpointCount = Math.Max(plannedEndpointIds.Count, visitedEndpointCount + skippedEndpointCount);
        var coveragePercent = totalPaths == 0 ? 0 : Math.Min(100d, 100d * coveredCount / totalPaths);
        var completedAt = DateTime.UtcNow;
        var reportStatus = requestedStatus is "PARTIAL" or "FAILED" ? requestedStatus
            : skippedEndpointCount > 0 || captureFailureCount > 0 || (plannedEndpointCount > 0 && visitedEndpointCount < plannedEndpointCount)
                ? "PARTIAL" : "COMPLETED";
        var images = observationData.Concat(captureData)
            .Select(item => new
            {
                evidence_id = ReadString(item, "evidence_id"),
                object_key = ReadString(item, "object_key"),
                category = ReadString(item, "category"),
                observed_at_utc = ReadString(item, "observed_at") ?? ReadString(item, "observed_at_utc")
            })
            .Where(item => !string.IsNullOrWhiteSpace(item.evidence_id) && !string.IsNullOrWhiteSpace(item.object_key))
            .DistinctBy(item => item.evidence_id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var observations = observationData.Select(item =>
        {
            var category = ReadObservationCategory(item);
            var severity = ReadString(item, "severity")?.Trim().ToUpperInvariant();
            if (severity is not ("LOW" or "MEDIUM" or "HIGH" or "CRITICAL"))
                severity = category is "FALLEN_BOOK" or "OBSTACLE_BLOCKING" or "OBSTACLE" ? "HIGH" : "MEDIUM";
            return new
            {
                evidence_id = ReadString(item, "evidence_id"),
                object_key = ReadString(item, "object_key"),
                upload_status = ReadString(item, "upload_status") ?? "UPLOADED",
                category,
                severity,
                path_id = ReadString(item, "path_id"),
                nearest_endpoint_name = ReadString(item, "endpoint_name") ?? ReadString(item, "nearest_endpoint_name"),
                robot_pose = TryGet(item, "robot_pose", out var pose) ? pose.Clone() : (JsonElement?)null,
                object_pose = TryGet(item, "object_pose", out var objPose) ? objPose.Clone() : (JsonElement?)null,
                object_label = ReadString(item, "object_label"),
                confidence = OptionalFiniteNumber(item, "confidence"),
                qr_code = ReadString(item, "qr_code"),
                sensor_sources = TryGet(item, "sensor_sources", out var sources) ? sources.Clone() : (JsonElement?)null,
                message = ReadString(item, "message"),
                resolution_status = ReadString(item, "resolution_status") ?? "OPEN",
                classification_error = ReadString(item, "classification_error"),
                observed_at_utc = ReadString(item, "observed_at") ?? ReadString(item, "observed_at_utc")
            };
        }).ToArray();
        var paths = coverageData.Select(item => new
        {
            path_id = ReadString(item, "path_id"),
            from_endpoint_id = OptionalGuid(item, "from_endpoint_id"),
            from_endpoint_name = ReadString(item, "from_endpoint_name"),
            to_endpoint_id = OptionalGuid(item, "to_endpoint_id"),
            to_endpoint_name = ReadString(item, "to_endpoint_name"),
            status = ReadString(item, "status"),
            duration_sec = OptionalFiniteNumber(item, "duration_sec"),
            actual_distance_m = OptionalFiniteNumber(item, "actual_distance_m") ?? 0d,
            avoided_obstacles_count = ReadInt(item, "avoided_obstacles_count") ?? 0,
            failure_message = ReadString(item, "failure_message"),
            covered_at_utc = ReadString(item, "covered_at")
        }).ToArray();

        var job = await dataService.GetJobAsync(request.JobId, cancellationToken);
        var mapId = OptionalGuid(request.Payload, "map_id");
        var map = mapId.HasValue ? await dataService.GetMapAsync(mapId.Value, cancellationToken) : null;
        var startedAtUtc = job?.StartedAtUtc;
        var totalDurationSec = OptionalFiniteNumber(request.Payload, "duration_sec")
            ?? (startedAtUtc.HasValue ? Math.Max(0d, (completedAt - startedAtUtc.Value).TotalSeconds) : paths.Sum(p => p.duration_sec ?? 0d));
        var totalDistanceM = Math.Round(paths.Sum(p => p.actual_distance_m), 3);
        var fallenCount = observations.Count(o => o.category == "FALLEN_BOOK");
        var avoidedCount = Math.Max(observations.Count(o => o.category == "OBSTACLE_AVOIDED"), paths.Sum(p => p.avoided_obstacles_count));
        var blockingCount = observations.Count(o => o.category is "OBSTACLE_BLOCKING" or "OBSTACLE");
        var leaningCount = observations.Count(o => o.category == "LEANING_BOOK");
        var otherCount = observations.Count(o => o.category is not ("FALLEN_BOOK" or "OBSTACLE_AVOIDED" or "OBSTACLE_BLOCKING" or "OBSTACLE" or "LEANING_BOOK"));
        var failedUploadsCount = observations.Count(o => string.Equals(o.upload_status, "FAILED", StringComparison.OrdinalIgnoreCase))
            + (ReadInt(request.Payload, "failed_uploads_count") ?? 0);

        var summary = new
        {
            job_id = request.JobId,
            execution_id = executionId,
            runtime_id = runtimeId,
            map_id = mapId,
            map_name = map?.Name,
            status = reportStatus,
            started_at_utc = startedAtUtc,
            completed_at_utc = completedAt,
            duration_sec = Math.Round(totalDurationSec, 2),
            planned_endpoints = plannedEndpointCount,
            visited_endpoints = visitedEndpointCount,
            skipped_endpoints = skippedEndpointCount,
            planned_paths = totalPaths,
            covered_paths = coveredCount,
            coverage_percent = Math.Round(coveragePercent, 2),
            total_distance_m = totalDistanceM,
            battery_start_pct = OptionalFiniteNumber(request.Payload, "battery_start_pct"),
            battery_end_pct = OptionalFiniteNumber(request.Payload, "battery_end_pct"),
            anomaly_counts = new
            {
                fallen_books = fallenCount,
                obstacles_avoided = avoidedCount,
                obstacles_blocking = blockingCount,
                leaning_books = leaningCount,
                other_warnings = otherCount
            },
            total_evidence_images = images.Length
        };
        var diagnostics = new
        {
            failed_uploads_count = failedUploadsCount
        };
        var reportData = JsonSerializer.Serialize(new
        {
            schema_version = "2.0",
            summary,
            paths,
            observations,
            images,
            diagnostics
        });

        Guid reportId;
        if (runtimeId == "sim")
        {
            reportId = Guid.NewGuid();
            var simulationReport = new
            {
                report_id = reportId,
                status = reportStatus,
                schema_version = "2.0",
                summary,
                paths,
                observations,
                images,
                diagnostics
            };
            SimulationWorkflowDataStore.SetPatrolReport(request.JobId, simulationReport);
            await PublishReportNotificationAsync(new PatrolCompletedNotification(
                request.JobId, reportId, "SIMULATION_PATROL", runtimeId, observationData.Length,
                0, 0, 0, completedAt, reportStatus, plannedEndpointCount, visitedEndpointCount, skippedEndpointCount,
                endpointCaptureCount, captureFailureCount, coveredCount, totalPaths, coveragePercent), cancellationToken);
            return new ActionResult(simulationReport, 1);
        }

        reportId = await dataService.SavePatrolReportAsync(request.JobId,
            new PatrolReportWriteData(reportStatus, reportData), cancellationToken);
        var result = new
        {
            report_id = reportId,
            status = reportStatus,
            schema_version = "2.0",
            summary,
            paths,
            observations,
            images,
            diagnostics
        };
        await PublishReportNotificationAsync(new PatrolCompletedNotification(
            request.JobId, reportId, "PATROL", runtimeId, observationData.Length,
            0, 0, 0, completedAt, reportStatus, plannedEndpointCount, visitedEndpointCount, skippedEndpointCount,
            endpointCaptureCount, captureFailureCount, coveredCount, totalPaths, coveragePercent), cancellationToken);
        return new ActionResult(result, 1);
    }

    private async Task PublishReportNotificationAsync(
        PatrolCompletedNotification notification, CancellationToken cancellationToken)
    {
        try
        {
            await patrolNotifications.PublishPatrolCompletedAsync(notification, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not notify librarians about patrol report {ReportId}.", notification.ReportId);
        }
    }

    private async Task<IReadOnlyList<PatrolEndpointRecord>> ValidateEndpointsAsync(
        Guid mapId, IReadOnlyCollection<Guid> endpointIds, CancellationToken cancellationToken)
    {
        var map = await dataService.GetPatrolMapAsync(mapId, cancellationToken)
            ?? throw new PatrolActionException(StatusCodes.Status400BadRequest, "map_id does not identify a configured library map.");
        if (!string.Equals(map.Status, "Active", StringComparison.OrdinalIgnoreCase))
            throw new PatrolActionException(StatusCodes.Status409Conflict, "Patrol map is not active.");
        var endpoints = await dataService.GetPatrolEndpointsAsync(endpointIds, cancellationToken);
        var byId = endpoints.ToDictionary(item => item.Id);
        foreach (var id in endpointIds)
        {
            if (!byId.TryGetValue(id, out var endpoint))
                throw new PatrolActionException(StatusCodes.Status400BadRequest, $"Endpoint '{id}' does not exist.");
            if (!endpoint.IsActive)
                throw new PatrolActionException(StatusCodes.Status409Conflict, $"Endpoint '{id}' is not active.");
            if (endpoint.MapId != mapId)
                throw new PatrolActionException(StatusCodes.Status400BadRequest, $"Endpoint '{id}' belongs to another map.");
        }
        return endpointIds.Select(id => byId[id]).ToArray();
    }

    private void EnsureRuntimeMap(string runtimeId, Guid mapId)
    {
        var runtime = runtimes.Get(runtimeId);
        if (runtime is null) throw new PatrolActionException(StatusCodes.Status400BadRequest, $"Robot runtime '{runtimeId}' is not configured.");
        var activeMap = runtime.Telemetry?.ActiveMapId;
        if (string.IsNullOrWhiteSpace(activeMap) || !Guid.TryParse(activeMap, out var activeMapId))
            throw new PatrolActionException(StatusCodes.Status409Conflict, "Robot runtime has no active map for patrol.");
        if (activeMapId != mapId)
            throw new PatrolActionException(StatusCodes.Status409Conflict, "map_id does not match the robot runtime's active map.");
    }

    private async Task<CachedAction?> FindCachedActionAsync(
        Guid jobId, string runtimeId, string key, CancellationToken cancellationToken)
    {
        if (runtimeId == "sim")
        {
            return SimulationWorkflowDataStore.TryGetPatrolAction(jobId, key, out var fingerprint, out var response)
                ? new CachedAction(fingerprint, response)
                : null;
        }
        var events = await dataService.GetJobEventDataAsync(jobId, "PATROL_ACTION_IDEMPOTENCY", cancellationToken);
        foreach (var data in events.Where(item => !string.IsNullOrWhiteSpace(item)))
        {
            var root = ParseElement(data!);
            if (!string.Equals(ReadString(root, "key"), key, StringComparison.Ordinal)) continue;
            if (!TryGet(root, "result", out var result) || result.ValueKind != JsonValueKind.Object) continue;
            return new CachedAction(ReadString(root, "fingerprint") ?? string.Empty, result.Clone());
        }
        return null;
    }

    private static bool MatchesExecution(string? data, string? executionId)
    {
        if (string.IsNullOrWhiteSpace(data)) return false;
        var element = ParseElement(data);
        return string.Equals(ReadString(element, "execution_id"), executionId, StringComparison.Ordinal);
    }

    private static JsonElement ParseElement(string data)
    {
        using var document = JsonDocument.Parse(data);
        return document.RootElement.Clone();
    }

    private static string ReadObservationCategory(JsonElement observation)
    {
        var candidate = observation.ValueKind == JsonValueKind.Object
            ? TryGet(observation, "category", out var category) ? category
                : TryGet(observation, "type", out var type) ? type : default
            : observation;
        var normalized = candidate.ValueKind == JsonValueKind.String
            ? candidate.GetString()?.Trim().Replace(' ', '_').Replace('-', '_').ToUpperInvariant()
            : "OTHER_WARNING";
        return normalized switch
        {
            "FALLEN_BOOK" or "BOOK_FALLEN" => "FALLEN_BOOK",
            "OBSTACLE_AVOIDED" => "OBSTACLE_AVOIDED",
            "OBSTACLE_BLOCKING" => "OBSTACLE_BLOCKING",
            "OBSTACLE" or "UNKNOWN_OBSTACLE" => "OBSTACLE",
            "LEANING_BOOK" or "LEANING_BOOK_PRESENT" => "LEANING_BOOK",
            "WARNING" => "WARNING",
            _ => "OTHER_WARNING"
        };
    }

    private static List<Guid> ReadGuidArray(JsonElement element, string name)
    {
        if (!TryGet(element, name, out var value) || value.ValueKind != JsonValueKind.Array) return [];
        var result = new List<Guid>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var id))
                throw new PatrolActionException(StatusCodes.Status400BadRequest, $"{name} must contain only GUIDs.");
            result.Add(id);
        }
        return result;
    }

    private static Guid RequiredGuid(JsonElement element, string name) =>
        OptionalGuid(element, name) is Guid id && id != Guid.Empty
            ? id
            : throw new PatrolActionException(StatusCodes.Status400BadRequest, $"{name} must be a valid GUID.");

    private static Guid? OptionalGuid(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id)
            ? id : null;

    private static string RequiredString(JsonElement element, string name) =>
        ReadString(element, name) is { Length: > 0 } value
            ? value
            : throw new PatrolActionException(StatusCodes.Status400BadRequest, $"{name} is required.");

    private static string? ReadString(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
        }
        value = default;
        return false;
    }

    private static double RequiredFiniteNumber(JsonElement element, string name) =>
        OptionalFiniteNumber(element, name) is double value
            ? value
            : throw new PatrolActionException(StatusCodes.Status400BadRequest, $"{name} must be a finite number.");

    private static double? OptionalFiniteNumber(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;

    private static int? ReadInt(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number : null;

    private sealed record ActionResult(object Data, int AffectedRecords);
    private sealed record CachedAction(string Fingerprint, JsonElement Response);
    private sealed class PatrolActionException(int statusCode, string message) : Exception(message)
    {
        public int StatusCode { get; } = statusCode;
    }
}
