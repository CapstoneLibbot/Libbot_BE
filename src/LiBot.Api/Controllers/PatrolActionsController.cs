using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Services.Robot;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

[ApiController]
[Route("api/workflow-data/patrol/actions")]
public sealed class PatrolActionsController(
    IWorkflowDataService dataService,
    IRobotRuntimeService runtimes) : ControllerBase
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ActionLocks = new(StringComparer.Ordinal);
    private static readonly HashSet<string> SupportedActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "PATROL_SCOPE",
        "BUILD_PATROL_COVERAGE_PLAN",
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
                response
            });
            if (runtimeId == "sim")
                SimulationWorkflowDataStore.AddPatrolAction(request.JobId, request.IdempotencyKey.Trim(), fingerprint, response);
            else
                await dataService.AddJobEventAsync(request.JobId, "PATROL_ACTION_IDEMPOTENCY", idempotencyRecord, cancellationToken);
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
        "CLASSIFY_PATROL_OBSERVATIONS" => await ClassifyObservationsAsync(request, runtimeId, cancellationToken),
        "UPDATE_PATH_COVERAGE" => await UpdateCoverageAsync(request, runtimeId, cancellationToken),
        "GENERATE_PATROL_REPORT" => await GenerateReportAsync(request, runtimeId, cancellationToken),
        _ => throw new PatrolActionException(StatusCodes.Status400BadRequest, "Unsupported patrol action.")
    };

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
        if (TryGet(payload, "remaining_paths", out var suppliedPaths) && suppliedPaths.ValueKind == JsonValueKind.Array)
        {
            remainingPaths = suppliedPaths.EnumerateArray().Select(item => item.Clone()).ToList();
        }
        else
        {
            var pose = TryGet(payload, "current_pose", out var poseValue) && poseValue.ValueKind == JsonValueKind.Object
                ? poseValue
                : runtimes.Get(runtimeId)?.Telemetry is { } telemetry
                    ? JsonSerializer.SerializeToElement(new { x = telemetry.Pose.X, y = telemetry.Pose.Y, theta = telemetry.Pose.Yaw })
                    : default;
            if (pose.ValueKind != JsonValueKind.Object)
                throw new PatrolActionException(StatusCodes.Status409Conflict, "Robot current pose is unavailable for patrol route planning.");
            var startX = RequiredFiniteNumber(pose, "x");
            var startY = RequiredFiniteNumber(pose, "y");
            var startTheta = OptionalFiniteNumber(pose, "theta") ?? OptionalFiniteNumber(pose, "yaw") ?? 0d;
            var route = new List<object>(targetIds.Count);
            Guid? previousEndpoint = null;
            var previousName = "Current robot pose";
            var previousX = startX;
            var previousY = startY;
            var previousTheta = startTheta;
            for (var index = 0; index < targetIds.Count; index++)
            {
                var endpoint = endpointById[targetIds[index]];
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
            var item = new
            {
                event_id = Guid.NewGuid(),
                job_id = request.JobId,
                runtime_id = runtimeId,
                execution_id = executionId,
                path_id = pathId,
                category,
                severity = category == "FALLEN_BOOK" || category == "OBSTACLE" ? "HIGH" : "MEDIUM",
                observation,
                observed_at = DateTime.UtcNow
            };
            events.Add(item);
            if (runtimeId == "sim")
            {
                SimulationWorkflowDataStore.AddPatrolObservation(request.JobId, item);
                SimulationWorkflowDataStore.AddPatrolCategory(request.JobId, category);
            }
            else
            {
                await dataService.AddJobEventAsync(request.JobId, "PATROL_OBSERVATION", JsonSerializer.Serialize(item), cancellationToken);
            }
        }

        var classificationData = JsonSerializer.Serialize(new { job_id = request.JobId, runtime_id = runtimeId, execution_id = executionId, path_id = pathId, events });
        var jobEventId = runtimeId == "sim"
            ? Guid.NewGuid()
            : await dataService.AddJobEventAsync(request.JobId, "PATROL_OBSERVATIONS_CLASSIFIED", classificationData, cancellationToken);
        if (runtimeId == "sim")
            SimulationWorkflowDataStore.AddPatrolObservation(request.JobId, new { event_type = "PATROL_OBSERVATIONS_CLASSIFIED", job_event_id = jobEventId, execution_id = executionId, path_id = pathId, events });
        return new ActionResult(new { events, job_event_id = jobEventId }, events.Count);
    }

    private async Task<ActionResult> UpdateCoverageAsync(
        PatrolActionRequest request, string runtimeId, CancellationToken cancellationToken)
    {
        var pathId = RequiredString(request.Payload, "path_id");
        var status = RequiredString(request.Payload, "status").ToUpperInvariant();
        if (status != "COVERED")
            throw new PatrolActionException(StatusCodes.Status400BadRequest, "Path coverage status must be COVERED after a successful MOVE.");
        var jobEventId = RequiredGuid(request.Payload, "job_event_id");
        var executionId = ReadString(request.Payload, "execution_id");
        var fromEndpointId = OptionalGuid(request.Payload, "from_endpoint_id");
        var fromEndpointName = ReadString(request.Payload, "from_endpoint_name");
        var toEndpointId = OptionalGuid(request.Payload, "to_endpoint_id");
        var toEndpointName = ReadString(request.Payload, "to_endpoint_name");
        var actualDistance = OptionalFiniteNumber(request.Payload, "actual_distance_m") ?? 0d;
        if (actualDistance < 0)
            throw new PatrolActionException(StatusCodes.Status400BadRequest, "actual_distance_m cannot be negative.");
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
            coverageEventId = await dataService.AddJobEventAsync(request.JobId, "PATROL_PATH_COVERAGE", JsonSerializer.Serialize(coverageEvent), cancellationToken);
        }
        var covered = priorCount + 1;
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
        var observationData = runtimeId == "sim"
            ? SimulationWorkflowDataStore.GetPatrolObservations(request.JobId)
                .Where(item => ReadString(item, "event_type") is null)
                .ToArray()
            : (await dataService.GetJobEventDataAsync(request.JobId, "PATROL_OBSERVATION", cancellationToken))
                .Where(data => MatchesExecution(data, executionId)).Where(data => !string.IsNullOrWhiteSpace(data))
                .Select(data => ParseElement(data!)).ToArray();
        var coverageData = runtimeId == "sim"
            ? SimulationWorkflowDataStore.GetPatrolCoverage(request.JobId)
            : (await dataService.GetJobEventDataAsync(request.JobId, "PATROL_PATH_COVERAGE", cancellationToken))
                .Where(data => MatchesExecution(data, executionId)).Where(data => !string.IsNullOrWhiteSpace(data))
                .Select(data => ParseElement(data!)).ToArray();

        var pathEndpoints = await LoadPatrolPathEndpointsAsync(
            request.JobId, executionId, runtimeId, coverageData, cancellationToken);
        var endpointIds = new HashSet<Guid>();
        foreach (var observation in observationData)
            if (ReadObservationEndpointId(observation) is Guid endpointId) endpointIds.Add(endpointId);
        foreach (var path in pathEndpoints.Values)
        {
            if (path.FromEndpointId is Guid fromId) endpointIds.Add(fromId);
            if (path.ToEndpointId is Guid toId) endpointIds.Add(toId);
        }
        var endpointNames = (await dataService.GetPatrolEndpointsAsync(endpointIds, cancellationToken))
            .ToDictionary(endpoint => endpoint.Id, endpoint => endpoint.Name);
        var reportCoverage = coverageData
            .Select(item => AddPathEndpointNames(item, pathEndpoints, endpointNames))
            .ToArray();
        var namedObservations = observationData
            .Select(item => AddObservationLocationNames(item, pathEndpoints, endpointNames))
            .ToArray();
        var reportObservations = namedObservations.Select(RemoveImagePayload).ToArray();
        var visitedShelves = BuildVisitedShelfSummary(
            coverageData,
            namedObservations,
            pathEndpoints,
            endpointNames);

        var categories = observationData.Select(item => ReadString(item, "category") ?? "OTHER_WARNING").ToArray();
        var fallenBooks = categories.Count(item => item is "FALLEN_BOOK" or "BOOK_FALLEN");
        var obstacles = categories.Count(item => item is "OBSTACLE" or "UNKNOWN_OBSTACLE");
        var warnings = categories.Count(item => item is "WARNING" or "OTHER_WARNING");
        var leaningBooks = categories.Count(item => item is "LEANING_BOOK_PRESENT" or "TILTED_CARDBOARD_BOX");
        var coveredCount = coverageData.Count(item => ReadString(item, "status") == "COVERED");
        var totalPaths = coverageData.Select(item => ReadInt(item, "planned_path_count") ?? 0).DefaultIfEmpty(0).Max();
        var started = (await dataService.GetJobAsync(request.JobId, cancellationToken))?.StartedAtUtc;
        var durationSeconds = started is DateTime startedAt ? Math.Max(0, (int)(DateTime.UtcNow - startedAt).TotalSeconds) : 0;
        var reportData = new
        {
            report_type = runtimeId == "sim" ? "SIMULATION_PATROL" : "PATROL",
            job_id = request.JobId,
            runtime_id = runtimeId,
            execution_id = executionId,
            duration_seconds = durationSeconds,
            observation_count = observationData.Length,
            visited_shelf_count = visitedShelves.Count,
            fallen_book_count = fallenBooks,
            obstacle_count = obstacles,
            warning_count = warnings,
            leaning_book_count = leaningBooks,
            path_coverage = new
            {
                covered_paths = coveredCount,
                total_paths = totalPaths,
                coverage_percent = totalPaths == 0 ? 0 : Math.Min(100d, 100d * coveredCount / totalPaths),
                paths = reportCoverage
            },
            visited_shelves = visitedShelves,
            observations = reportObservations
        };

        Guid reportId;
        if (runtimeId == "sim")
        {
            reportId = Guid.NewGuid();
            var simulationReport = new { report_id = reportId, reportData.report_type, reportData.job_id, reportData.runtime_id, reportData.execution_id, reportData.duration_seconds, reportData.observation_count, reportData.visited_shelf_count, reportData.fallen_book_count, reportData.obstacle_count, reportData.warning_count, reportData.leaning_book_count, reportData.path_coverage, reportData.visited_shelves, reportData.observations };
            SimulationWorkflowDataStore.SetPatrolReport(request.JobId, simulationReport);
            return new ActionResult(simulationReport, 1);
        }

        reportId = await dataService.SavePatrolReportAsync(request.JobId, durationSeconds,
            observationData.Length, warnings + obstacles + leaningBooks, JsonSerializer.Serialize(reportData), cancellationToken);
        var result = new { report_id = reportId, reportData.report_type, reportData.job_id, reportData.runtime_id, reportData.execution_id, reportData.duration_seconds, reportData.observation_count, reportData.visited_shelf_count, reportData.fallen_book_count, reportData.obstacle_count, reportData.warning_count, reportData.leaning_book_count, reportData.path_coverage, reportData.visited_shelves, reportData.observations };
        return new ActionResult(result, 1);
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
            if (!TryGet(root, "response", out var response) || response.ValueKind != JsonValueKind.Object) continue;
            return new CachedAction(ReadString(root, "fingerprint") ?? string.Empty, response.Clone());
        }
        return null;
    }

    private static bool MatchesExecution(string? data, string? executionId)
    {
        if (string.IsNullOrWhiteSpace(data)) return false;
        var element = ParseElement(data);
        return string.Equals(ReadString(element, "execution_id"), executionId, StringComparison.Ordinal);
    }

    private static IReadOnlyList<object> BuildVisitedShelfSummary(
        IReadOnlyCollection<JsonElement> coverageData,
        IReadOnlyCollection<JsonElement> observations,
        IReadOnlyDictionary<string, PatrolPathEndpoints> pathEndpoints,
        IReadOnlyDictionary<Guid, string> endpointNames)
    {
        var shelves = new Dictionary<string, PatrolShelfSummaryBuilder>(StringComparer.OrdinalIgnoreCase);
        var nextOrder = 0;

        PatrolShelfSummaryBuilder GetOrCreate(Guid? endpointId, string? name, string? fallbackKey)
        {
            var shelfName = string.IsNullOrWhiteSpace(name) ? "Chưa xác định" : name.Trim();
            var key = endpointId is Guid id
                ? $"endpoint:{id:N}"
                : !string.IsNullOrWhiteSpace(name)
                    ? $"name:{shelfName.ToUpperInvariant()}"
                    : $"path:{fallbackKey ?? nextOrder.ToString()}";
            if (!shelves.TryGetValue(key, out var shelf))
            {
                shelf = new PatrolShelfSummaryBuilder(shelfName, nextOrder++);
                shelves[key] = shelf;
            }
            else if (shelf.ShelfName == "Chưa xác định" && shelfName != "Chưa xác định")
            {
                shelf.ShelfName = shelfName;
            }
            return shelf;
        }

        foreach (var coverage in coverageData)
        {
            if (!string.Equals(ReadString(coverage, "status"), "COVERED", StringComparison.OrdinalIgnoreCase))
                continue;
            var pathId = ReadString(coverage, "path_id");
            PatrolPathEndpoints? path = null;
            if (!string.IsNullOrWhiteSpace(pathId) && pathEndpoints.TryGetValue(pathId, out var plannedPath))
                path = plannedPath;

            var endpointId = path?.ToEndpointId ?? OptionalGuid(coverage, "to_endpoint_id");
            var shelfName = ReadString(coverage, "to_endpoint_name");
            if (string.IsNullOrWhiteSpace(shelfName)) shelfName = path?.ToEndpointName;
            if (string.IsNullOrWhiteSpace(shelfName) && endpointId is Guid id)
                endpointNames.TryGetValue(id, out shelfName);
            var shelf = GetOrCreate(endpointId, shelfName, pathId);
            shelf.VisitCount++;
        }

        foreach (var observation in observations)
        {
            var category = ReadString(observation, "category")?.Trim()
                .Replace(' ', '_').Replace('-', '_').ToUpperInvariant();
            var isLeaning = category is "LEANING_BOOK_PRESENT" or "TILTED_CARDBOARD_BOX";
            var isFallen = category is "FALLEN_BOOK" or "BOOK_FALLEN";
            if (!isLeaning && !isFallen) continue;

            var pathId = ReadString(observation, "path_id");
            PatrolPathEndpoints? path = null;
            if (!string.IsNullOrWhiteSpace(pathId) && pathEndpoints.TryGetValue(pathId, out var plannedPath))
                path = plannedPath;
            var endpointId = ReadObservationEndpointId(observation) ?? path?.ToEndpointId;
            var shelfName = ReadString(observation, "shelf_name");
            if (string.IsNullOrWhiteSpace(shelfName)) shelfName = path?.ToEndpointName;
            if (string.IsNullOrWhiteSpace(shelfName) && endpointId is Guid id)
                endpointNames.TryGetValue(id, out shelfName);

            var shelf = GetOrCreate(endpointId, shelfName, pathId);
            if (isLeaning) shelf.LeaningBookCount++;
            if (isFallen) shelf.FallenBookCount++;
        }

        return shelves.Values.OrderBy(shelf => shelf.VisitOrder)
            .Select(shelf => (object)new
            {
                shelf_name = shelf.ShelfName,
                visit_count = shelf.VisitCount,
                leaning_book_count = shelf.LeaningBookCount,
                fallen_book_count = shelf.FallenBookCount
            })
            .ToArray();
    }

    private async Task<Dictionary<string, PatrolPathEndpoints>> LoadPatrolPathEndpointsAsync(
        Guid jobId,
        string? executionId,
        string runtimeId,
        IReadOnlyCollection<JsonElement> coverageData,
        CancellationToken cancellationToken)
    {
        var paths = new Dictionary<string, PatrolPathEndpoints>(StringComparer.OrdinalIgnoreCase);
        if (runtimeId != "sim")
        {
            var actionMarker = string.IsNullOrWhiteSpace(executionId)
                ? ":BUILD_PATROL_COVERAGE_PLAN:"
                : $":{executionId}:BUILD_PATROL_COVERAGE_PLAN:";
            var actionEvents = await dataService.GetJobEventDataAsync(
                jobId, "PATROL_ACTION_IDEMPOTENCY", cancellationToken);
            foreach (var data in actionEvents.Where(item => !string.IsNullOrWhiteSpace(item)))
            {
                var root = ParseElement(data!);
                var key = ReadString(root, "key");
                if (key is null || !key.Contains(actionMarker, StringComparison.Ordinal)) continue;
                if (!TryGet(root, "response", out var response)
                    || !TryGet(response, "data", out var plan)
                    || plan.ValueKind != JsonValueKind.Object)
                    continue;

                if (TryGet(plan, "current_path", out var currentPath))
                    AddPathEndpoints(paths, currentPath);
                if (TryGet(plan, "remaining_paths", out var remainingPaths)
                    && remainingPaths.ValueKind == JsonValueKind.Array)
                    foreach (var path in remainingPaths.EnumerateArray())
                        AddPathEndpoints(paths, path);
            }
        }

        foreach (var coverage in coverageData)
        {
            var pathId = ReadString(coverage, "path_id");
            if (string.IsNullOrWhiteSpace(pathId)) continue;
            var current = ReadPathEndpoints(coverage);
            paths[pathId] = paths.TryGetValue(pathId, out var planned)
                ? MergePathEndpoints(current, planned)
                : current;
        }
        return paths;
    }

    private static void AddPathEndpoints(
        IDictionary<string, PatrolPathEndpoints> paths,
        JsonElement path)
    {
        var pathId = ReadString(path, "path_id");
        if (string.IsNullOrWhiteSpace(pathId)) return;
        var current = ReadPathEndpoints(path);
        paths[pathId] = paths.TryGetValue(pathId, out var existing)
            ? MergePathEndpoints(current, existing)
            : current;
    }

    private static PatrolPathEndpoints ReadPathEndpoints(JsonElement path)
    {
        var fromEndpoint = TryGet(path, "from_endpoint", out var fromValue) ? fromValue : default;
        var toEndpoint = TryGet(path, "target", out var targetValue) ? targetValue : default;
        var fromEndpointName = ReadString(path, "from_endpoint_name") ?? ReadString(fromEndpoint, "name");
        if (string.Equals(fromEndpointName, "Current robot pose", StringComparison.OrdinalIgnoreCase))
            fromEndpointName = "Vị trí bắt đầu";
        return new PatrolPathEndpoints(
            OptionalGuid(path, "from_endpoint_id") ?? OptionalGuid(fromEndpoint, "endpoint_id"),
            fromEndpointName,
            OptionalGuid(path, "to_endpoint_id") ?? OptionalGuid(toEndpoint, "endpoint_id"),
            ReadString(path, "to_endpoint_name") ?? ReadString(toEndpoint, "name"));
    }

    private static PatrolPathEndpoints MergePathEndpoints(
        PatrolPathEndpoints preferred,
        PatrolPathEndpoints fallback) => new(
            preferred.FromEndpointId ?? fallback.FromEndpointId,
            string.IsNullOrWhiteSpace(preferred.FromEndpointName) ? fallback.FromEndpointName : preferred.FromEndpointName,
            preferred.ToEndpointId ?? fallback.ToEndpointId,
            string.IsNullOrWhiteSpace(preferred.ToEndpointName) ? fallback.ToEndpointName : preferred.ToEndpointName);

    private static Guid? ReadObservationEndpointId(JsonElement observation)
    {
        if (OptionalGuid(observation, "endpoint_id") is Guid directId) return directId;
        if (TryGet(observation, "waypoint", out var waypoint)
            && OptionalGuid(waypoint, "endpoint_id") is Guid waypointId)
            return waypointId;
        if (TryGet(observation, "location", out var location)
            && OptionalGuid(location, "endpoint_id") is Guid locationId)
            return locationId;
        if (TryGet(observation, "observation", out var nestedObservation))
            return ReadObservationEndpointId(nestedObservation);
        return null;
    }

    private static JsonElement AddPathEndpointNames(
        JsonElement path,
        IReadOnlyDictionary<string, PatrolPathEndpoints> pathEndpoints,
        IReadOnlyDictionary<Guid, string> endpointNames)
    {
        var pathId = ReadString(path, "path_id");
        if (string.IsNullOrWhiteSpace(pathId) || !pathEndpoints.TryGetValue(pathId, out var endpoints))
            return path.Clone();

        var fromName = endpoints.FromEndpointName;
        if (string.IsNullOrWhiteSpace(fromName) && endpoints.FromEndpointId is Guid fromId
            && endpointNames.TryGetValue(fromId, out var resolvedFromName))
            fromName = resolvedFromName;
        if (string.IsNullOrWhiteSpace(fromName) && endpoints.FromEndpointId is null)
            fromName = "Vị trí bắt đầu";

        var toName = endpoints.ToEndpointName;
        if (string.IsNullOrWhiteSpace(toName) && endpoints.ToEndpointId is Guid toId
            && endpointNames.TryGetValue(toId, out var resolvedToName))
            toName = resolvedToName;

        var additions = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(fromName))
            additions["from_endpoint_name"] = JsonSerializer.SerializeToElement(fromName);
        if (!string.IsNullOrWhiteSpace(toName))
            additions["to_endpoint_name"] = JsonSerializer.SerializeToElement(toName);
        return AddJsonProperties(path, additions);
    }

    private static JsonElement AddObservationLocationNames(
        JsonElement observation,
        IReadOnlyDictionary<string, PatrolPathEndpoints> pathEndpoints,
        IReadOnlyDictionary<Guid, string> endpointNames)
    {
        var pathId = ReadString(observation, "path_id");
        PatrolPathEndpoints? path = null;
        if (!string.IsNullOrWhiteSpace(pathId) && pathEndpoints.TryGetValue(pathId, out var matchedPath))
            path = matchedPath;
        var endpointId = ReadObservationEndpointId(observation);
        string? shelfName = null;
        if (TryGet(observation, "waypoint", out var waypoint))
            shelfName = ReadString(waypoint, "name");
        if (string.IsNullOrWhiteSpace(shelfName) && endpointId is Guid id)
        {
            if (endpointNames.TryGetValue(id, out var resolvedShelfName))
                shelfName = resolvedShelfName;
        }
        if (string.IsNullOrWhiteSpace(shelfName) && path is not null)
            shelfName = path.ToEndpointName;

        var additions = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(shelfName))
            additions["shelf_name"] = JsonSerializer.SerializeToElement(shelfName);
        if (path is not null)
        {
            var fromName = path.FromEndpointName;
            if (string.IsNullOrWhiteSpace(fromName) && path.FromEndpointId is Guid fromId
                && endpointNames.TryGetValue(fromId, out var resolvedFromName))
                fromName = resolvedFromName;
            if (string.IsNullOrWhiteSpace(fromName) && path.FromEndpointId is null)
                fromName = "Vị trí bắt đầu";

            var toName = path.ToEndpointName;
            if (string.IsNullOrWhiteSpace(toName) && path.ToEndpointId is Guid toId
                && endpointNames.TryGetValue(toId, out var resolvedToName))
                toName = resolvedToName;
            if (!string.IsNullOrWhiteSpace(fromName))
                additions["from_endpoint_name"] = JsonSerializer.SerializeToElement(fromName);
            if (!string.IsNullOrWhiteSpace(toName))
                additions["to_endpoint_name"] = JsonSerializer.SerializeToElement(toName);
        }
        return AddJsonProperties(observation, additions);
    }

    private static JsonElement AddJsonProperties(
        JsonElement value,
        IReadOnlyDictionary<string, JsonElement> additions)
    {
        var properties = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var property in value.EnumerateObject())
                properties[property.Name] = property.Value.Clone();
        foreach (var (name, propertyValue) in additions)
            properties[name] = propertyValue;
        return JsonSerializer.SerializeToElement(properties);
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
            "LEANING_BOOK_PRESENT" or "TILTED_CARDBOARD_BOX" => "LEANING_BOOK_PRESENT",
            "OBSTACLE" or "UNKNOWN_OBSTACLE" => "OBSTACLE",
            "WARNING" => "WARNING",
            _ => "OTHER_WARNING"
        };
    }

    private static JsonElement RemoveImagePayload(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (string.Equals(property.Name, "image_base64", StringComparison.OrdinalIgnoreCase)) continue;
                properties[property.Name] = RemoveImagePayload(property.Value);
            }
            return JsonSerializer.SerializeToElement(properties);
        }

        if (value.ValueKind == JsonValueKind.Array)
            return JsonSerializer.SerializeToElement(value.EnumerateArray().Select(RemoveImagePayload).ToArray());

        return value.Clone();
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
    private sealed record PatrolPathEndpoints(
        Guid? FromEndpointId,
        string? FromEndpointName,
        Guid? ToEndpointId,
        string? ToEndpointName);
    private sealed class PatrolShelfSummaryBuilder(string shelfName, int visitOrder)
    {
        public string ShelfName { get; set; } = shelfName;
        public int VisitOrder { get; } = visitOrder;
        public int VisitCount { get; set; }
        public int LeaningBookCount { get; set; }
        public int FallenBookCount { get; set; }
    }
    private sealed class PatrolActionException(int statusCode, string message) : Exception(message)
    {
        public int StatusCode { get; } = statusCode;
    }
}
