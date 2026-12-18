using System.Text.Json;
using System.Text.Json.Nodes;
using LiBot.Api.Hubs;
using LiBot.Api.Services;
using LiBot.Application.Models;
using LiBot.Application.Interfaces;
using LiBot.Domain.Job;
using LiBot.Domain.Workflow;
using LiBot.Application.Workflow;
using LiBot.Domain.Enums;
using LiBot.Api.Authentication;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

/// <summary>Tạo và quản lý job; khởi chạy workflow robot và cung cấp trạng thái thực thi.</summary>
/// <remarks>Job trên runtime SIM giữ trạng thái thực thi tạm thời; job trên runtime REAL được lưu bền vững.</remarks>
[ApiController]
[Authorize(Policy = AuthPolicies.LibraryManagement)]
[Route("api/jobs")]
public class JobController(
    IJobDataService jobData,
    IWorkflowDocumentService workflowDocuments,
    IRobotCommandClient robotCommands,
    IRobotRuntimeService runtimes,
    IBookGuidanceRepository books,
    IFacilityGuidanceRepository facilities,
    IHubContext<RobotHub> hub,
    ILogger<JobController> logger,
    IInventoryWorkflowRepository? inventoryRepository = null,
    IInventoryWorkflowService? inventoryWorkflow = null,
    IWorkflowDataService? workflowData = null,
    IPendingJobDispatcher? pendingJobs = null) : ControllerBase
{
    internal static readonly SemaphoreSlim StartGate = new(1, 1);
    /// <summary>Lấy một trang job với thông tin tóm tắt.</summary>
    [HttpGet]
    public async Task<ActionResult<JobListResponse>> GetAll(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue)
            return BadRequest(new { message = "page must be at least 1 and pageSize must be between 1 and 100." });

        var (jobs, totalCount) = await jobData.GetJobsPageAsync(page, pageSize, cancellationToken);
        var items = new List<JobListItemResponse>(jobs.Count);
        foreach (var job in jobs)
        {
            var task = await jobData.GetTaskAsync(job.Id, tracking: false, cancellationToken);
            items.Add(new JobListItemResponse(job.Id, job.Name,
                GetReportedJobStatus(job, task), FormatPriority(job.Priority), task?.ExecutionMode, job.CreatedAtUtc));
        }
        return Ok(new JobListResponse(items, page, pageSize, totalCount,
            (int)Math.Ceiling(totalCount / (double)pageSize)));
    }

    /// <summary>Lấy thông tin một job theo ID.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<JobResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(id, tracking: false, cancellationToken);
        if (job is null) return NotFound();
        var task = await jobData.GetTaskAsync(id, tracking: false, cancellationToken);
        var robot = await jobData.GetRobotNameAsync(job.RobotId, cancellationToken);
        return Ok(ToResponse(job, robot, job.RobotId, task?.ExecutionMode,
            GetReportedJobStatus(job, task)));
    }

    /// <summary>Lấy các step của job cùng những event gắn với từng step.</summary>
    [HttpGet("{id:guid}/steps")]
    public async Task<ActionResult<JobStepsResponse>> GetJobSteps(Guid id, CancellationToken cancellationToken)
    {
        if (!await jobData.JobExistsAsync(id, cancellationToken)) return NotFound();
        var steps = await jobData.GetJobStepsWithEventsAsync(id, cancellationToken);
        return Ok(new JobStepsResponse(id, steps));
    }

    /// <summary>Tạo job gắn với workflow và runtime được chọn.</summary>
    [HttpPost]
    public async Task<ActionResult<JobResponse>> Create(JobRequest request, CancellationToken cancellationToken)
    {
        var robotId = Guid.Parse("8D3CE411-B0C6-474C-ABE4-8E312E008F07");
        var mapId = Guid.Parse("520FF4F7-A297-475A-86AD-06D2FA57B711");
        const string executionMode = "real";
        if (request.ScopeContext is { } context && context.ValueKind != JsonValueKind.Object)
            return BadRequest(new { message = "scopeContext must be a JSON object." });
        if (!Guid.TryParse(request.WorkflowId, out var workflowId) || workflowId == Guid.Empty)
            return BadRequest("A valid workflowId is required.");
        var workflow = await jobData.GetWorkflowAsync(workflowId, tracking: false, cancellationToken);
        if (workflow is null) return NotFound("Workflow not found.");
        if (!workflow.IsActive) return Conflict("The workflow is inactive.");
        if (!await jobData.RobotExistsAsync(robotId, cancellationToken)) return NotFound("Default robot not found.");
        if (!await jobData.MapExistsAsync(mapId, cancellationToken)) return NotFound("Default map not found.");
        try
        {
            var contextNode = request.ScopeContext is { } supplied
                ? JsonNode.Parse(supplied.GetRawText())!.AsObject() : new JsonObject();
            contextNode.Remove("mapId");
            contextNode["map_id"] = mapId.ToString("D");
            var steps = await jobData.GetWorkflowStepsAsync(workflowId, cancellationToken);
            if (steps.Count == 0) throw new InvalidOperationException("Workflow must contain at least one step.");
            if (steps.GroupBy(step => step.Sequence).Any(group => group.Count() > 1))
                throw new InvalidOperationException("Workflow step sequences must be unique.");
            var code = workflow.Code ?? workflow.Type;
            if (code is "SEARCH_AND_GUIDE_TO_BOOK" or "SEARCH_AND_GUIDE_TO_FACILITY" or "BOOKSHELF_INVENTORY" or "LIBRARY_PATROL"
                && !steps.Any(step => step.Sequence == 1))
                throw new InvalidOperationException("Workflow must contain step sequence 1.");
            var documents = new List<RobotWorkflowTaskDocument>();
            foreach (var step in steps.OrderBy(item => item.Sequence))
            {
                if (step.Configuration is not { ValueKind: JsonValueKind.Object } config)
                    throw new InvalidOperationException($"Workflow step {step.Sequence} configuration must be a JSON object.");
                var updated = config;
                if (step.Sequence == 1 && code is "SEARCH_AND_GUIDE_TO_BOOK" or "SEARCH_AND_GUIDE_TO_FACILITY")
                {
                    var node = JsonNode.Parse(config.GetRawText())!.AsObject();
                    Parameters(node)["target"] = ReadTarget(contextNode["target"], "scopeContext.target");
                    updated = JsonSerializer.SerializeToElement(node);
                }
                else if (step.Sequence == 1 && code is "BOOKSHELF_INVENTORY" or "LIBRARY_PATROL")
                {
                    var node = JsonNode.Parse(config.GetRawText())!.AsObject();
                    if (Parameters(node)["payload"] is not JsonObject payload)
                        throw new InvalidOperationException("First step params.payload must be an object.");
                    if (code == "BOOKSHELF_INVENTORY")
                        payload["shelves"] = await ResolveShelvesAsync(contextNode, mapId, cancellationToken);
                    else
                        payload["target_endpoints"] = await ResolvePatrolEndpointsAsync(contextNode, mapId, cancellationToken);
                    updated = JsonSerializer.SerializeToElement(node);
                }
                else if (code == "GENERAL" && step.Type.Equals("MOVE", StringComparison.OrdinalIgnoreCase))
                {
                    var node = JsonNode.Parse(config.GetRawText())!.AsObject();
                    var parameters = node["params"] as JsonObject ?? node;
                    if (IsZeroTarget(parameters["target"]))
                    {
                        var target = (contextNode["targets"] as JsonObject)?[step.Sequence.ToString()];
                        parameters["target"] = ReadTarget(target, $"scopeContext.targets.{step.Sequence}");
                        updated = JsonSerializer.SerializeToElement(node);
                    }
                }
                var stepDocument = new RobotWorkflowStepDocument(step.Id, step.Sequence, step.Type, updated);
                documents.Add(new RobotWorkflowTaskDocument(step.Id, step.Sequence, step.Name, step.Description, [stepDocument]));
            }
            var document = new RobotWorkflowDocument(1, workflow.Id, workflow.Name, code, executionMode, documents);
            var job = new Job(request.Name ?? workflow.Name, request.Description ?? workflow.Description,
                robotId, workflowId, priority: ParsePriority(request.Priority));
            await jobData.CreateJobAsync(job, document, executionMode, contextNode.ToJsonString(), cancellationToken);
            var robotName = await jobData.GetRobotNameAsync(robotId, cancellationToken);
            return CreatedAtAction(nameof(GetById), new { id = job.Id }, ToResponse(job, robotName, robotId, executionMode));
        }
        catch (Exception exception) when (exception is InvalidWorkflowDefinitionException or InvalidOperationException or ArgumentException or JsonException)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    private static JsonObject Parameters(JsonObject configuration) =>
        configuration["params"] as JsonObject ?? throw new InvalidOperationException("Step params must be an object.");

    private static JsonObject ReadTarget(JsonNode? value, string field)
    {
        if (value is not JsonObject target || !new[] { "x", "y", "theta" }.All(key =>
                target[key] is JsonValue number && number.TryGetValue<double>(out var coordinate) && double.IsFinite(coordinate)))
            throw new InvalidOperationException($"{field} must contain finite numeric x, y and theta.");
        return new JsonObject { ["x"] = target["x"]!.DeepClone(), ["y"] = target["y"]!.DeepClone(), ["theta"] = target["theta"]!.DeepClone() };
    }

    private static bool IsZeroTarget(JsonNode? value) => value is JsonObject target
        && new[] { "x", "y", "theta" }.All(key => target[key] is JsonValue number
            && number.TryGetValue<double>(out var coordinate) && coordinate == 0);

    private async Task<JsonArray> ResolveShelvesAsync(JsonObject context, Guid mapId, CancellationToken ct)
    {
        var values = context["shelves"] as JsonArray ?? context["target_shelves"] as JsonArray;
        if (values is null || values.Count == 0) throw new InvalidOperationException("scopeContext must contain selected shelves.");
        if (values.All(value => value is JsonObject))
        {
            var shelfIds = values.Select(value => Guid.TryParse(value?["shelf_id"]?.ToString(), out var id) ? id : Guid.Empty).ToArray();
            if (shelfIds.Any(id => id == Guid.Empty) || shelfIds.Distinct().Count() != shelfIds.Length)
                throw new InvalidOperationException("Each shelf must have a distinct valid shelf_id.");
            if (!Guid.TryParse(context["floor_id"]?.ToString(), out _))
            {
                var map = workflowData is null ? null : await workflowData.GetPatrolMapAsync(mapId, ct);
                if (map is null) throw new InvalidOperationException("scopeContext.floor_id is required.");
                context["floor_id"] = map.FloorId.ToString();
            }
            var snapshot = (JsonArray)values.DeepClone();
            context["shelves"] = snapshot.DeepClone();
            context["target_shelves"] = JsonSerializer.SerializeToNode(shelfIds);
            return snapshot;
        }
        if (inventoryRepository is null) throw new InvalidOperationException("Inventory service is unavailable.");
        if (!Guid.TryParse(context["floor_id"]?.ToString(), out var floorId))
            throw new InvalidOperationException("scopeContext.floor_id is required for shelf IDs.");
        var ids = values.Select(value => Guid.TryParse(value?.ToString(), out var id) ? id : Guid.Empty).ToArray();
        var shelves = await inventoryRepository.ResolveScopeAsync(floorId, mapId, ids, ct);
        return JsonSerializer.SerializeToNode(shelves)!.AsArray();
    }

    private async Task<JsonArray> ResolvePatrolEndpointsAsync(JsonObject context, Guid mapId, CancellationToken ct)
    {
        var values = context["target_endpoints"] as JsonArray;
        if (values is null || values.Count == 0) throw new InvalidOperationException("scopeContext.target_endpoints must not be empty.");
        if (values.All(value => value is JsonObject)) return (JsonArray)values.DeepClone();
        if (workflowData is null) throw new InvalidOperationException("Workflow data service is unavailable.");
        var ids = values.Select(value => Guid.TryParse(value?.ToString(), out var id) ? id : Guid.Empty).ToArray();
        if (ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length)
            throw new InvalidOperationException("target_endpoints must contain distinct valid endpoint IDs.");
        var endpoints = await workflowData.GetPatrolEndpointsAsync(ids, ct);
        if (endpoints.Count != ids.Length || endpoints.Any(item => !item.IsActive || item.MapId != mapId))
            throw new InvalidOperationException("Each endpoint must be active and belong to the default map.");
        var byId = endpoints.ToDictionary(item => item.Id);
        return JsonSerializer.SerializeToNode(ids.Select(id => new { endpoint_id = id, name = byId[id].Name,
            map_id = byId[id].MapId, x = byId[id].X, y = byId[id].Y, theta = byId[id].Theta }).ToArray())!.AsArray();
    }

    private static bool UsesLocalInventoryScope(RobotWorkflowDocument document) => document.Steps.Any(step =>
        step.TryGetProperty("output_mapping", out var mapping) && mapping.ValueKind == JsonValueKind.Object
        && mapping.TryGetProperty("data.selected_shelf", out _));

    private static RobotWorkflowDocument PrepareInventoryDocument(RobotWorkflowDocument document,
        IReadOnlyList<InventoryShelfScopeRecord> shelves) => document with
    {
        Tasks = document.Tasks.Select(task => task with
        {
            Steps = task.Steps.Select(step =>
            {
                var configuration = JsonNode.Parse(step.Configuration.GetRawText())!.AsObject();
                if (configuration["output_mapping"] is JsonObject mapping && mapping.ContainsKey("data.selected_shelf"))
                {
                    var parameters = configuration["params"]!.AsObject();
                    var payload = parameters["payload"] as JsonObject ?? new JsonObject();
                    payload["shelves"] = JsonSerializer.SerializeToNode(shelves);
                    payload.Remove("current_shelf_index");
                    parameters["payload"] = payload;
                }
                return step with { Configuration = JsonSerializer.SerializeToElement(configuration) };
            }).ToArray()
        }).ToArray()
    };

    private async Task<(double X, double Y, double Theta)?> ResolveGuidanceEndpointAsync(string type, JsonElement? context,
        CancellationToken cancellationToken)
    {
        static Guid? ReadId(JsonElement? value, params string[] names)
        {
            if (value is not { ValueKind: JsonValueKind.Object } root) return null;
            foreach (var name in names)
                if (root.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String
                    && Guid.TryParse(item.GetString(), out var id)) return id;
            return null;
        }
        if (type == "SEARCH_AND_GUIDE_TO_FACILITY")
        {
            var facilityId = ReadId(context, "facility_id", "facilityId");
            var endpoint = facilityId.HasValue ? (await facilities.GetFacilityAsync(facilityId.Value, cancellationToken))?.Location.Endpoint : null;
            return endpoint is null ? null : (endpoint.X, endpoint.Y, endpoint.Theta);
        }
        var bookId = ReadId(context, "book_id", "bookId");
        if (!bookId.HasValue) return null;
        var copyId = ReadId(context, "book_item_id", "bookItemId");
        if (copyId.HasValue)
        {
            var copyEndpoint = (await books.GetCopyStartTargetAsync(bookId.Value, copyId.Value, cancellationToken))?.Endpoint;
            return copyEndpoint is null ? null : (copyEndpoint.X, copyEndpoint.Y, copyEndpoint.Theta);
        }
        var book = await books.GetBookAsync(bookId.Value, cancellationToken);
        var endpointId = ReadId(context, "endpoint_id", "endpointId");
        var selected = endpointId.HasValue
            ? book?.BookItems.FirstOrDefault(item => item.Location?.Endpoint?.EndpointId == endpointId.Value)
            : book?.BookItems.FirstOrDefault(item => string.Equals(item.Status, nameof(BookItemStatus.Available), StringComparison.OrdinalIgnoreCase) && item.Location?.Endpoint is not null);
        var selectedEndpoint = selected?.Location?.Endpoint;
        return selectedEndpoint is null ? null : (selectedEndpoint.X, selectedEndpoint.Y, selectedEndpoint.Theta);
    }

    private static Guid? ReadMapId(JsonElement? initialContext)
    {
        if (!initialContext.HasValue || initialContext.Value.ValueKind != JsonValueKind.Object)
            return null;
        var context = initialContext.Value;

        if (!context.TryGetProperty("map_id", out var mapIdElement)
            && !context.TryGetProperty("mapId", out mapIdElement))
            return null;

        return mapIdElement.ValueKind == JsonValueKind.String
               && Guid.TryParse(mapIdElement.GetString(), out var mapId)
            ? mapId
            : null;
    }

    private static bool HasMapId(JsonElement? initialContext)
    {
        if (!initialContext.HasValue || initialContext.Value.ValueKind != JsonValueKind.Object)
            return false;
        return initialContext.Value.TryGetProperty("map_id", out _)
               || initialContext.Value.TryGetProperty("mapId", out _);
    }

    /// <summary>Xem trước task/step của workflow trước khi tạo hoặc chạy job.</summary>
    [HttpPost("preview")]
    public async Task<ActionResult<JobPreviewResponse>> Preview(JobPreviewRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(request.WorkflowId, out var workflowId)) return BadRequest("A valid workflowId is required.");
        var workflow = await jobData.GetWorkflowAsync(workflowId, tracking: false, cancellationToken);
        if (workflow is null) return NotFound("Workflow not found.");
        var steps = await jobData.GetWorkflowStepsAsync(workflowId, cancellationToken);
        Guid? robotId = Guid.TryParse(request.RobotId, out var parsedRobotId) ? parsedRobotId : null;
        Guid? mapId = Guid.TryParse(request.MapId, out var parsedMapId) ? parsedMapId : null;
        if (mapId.HasValue && !await jobData.MapExistsAsync(mapId.Value, cancellationToken))
            return NotFound("Map not found.");
        return Ok(new JobPreviewResponse(workflowId, robotId, mapId,
            new[] { new Point(0, 0), new Point(1, 1) }, steps, 1, 30));
    }

    /// <summary>Cập nhật mô tả, ưu tiên, điểm bắt đầu hoặc điểm đến của job.</summary>
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<JobResponse>> Update(Guid id, JobUpdateRequest request, CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
        if (job is null) return NotFound();
        Guid? workflowId = null;
        if (!string.IsNullOrWhiteSpace(request.WorkflowId))
        {
            if (!Guid.TryParse(request.WorkflowId, out var parsedWorkflowId)) return BadRequest("Invalid workflowId.");
            if (!await jobData.WorkflowExistsAsync(parsedWorkflowId, cancellationToken)) return NotFound("Workflow not found.");
            workflowId = parsedWorkflowId;
        }
        if (workflowId.HasValue && workflowId != job.WorkflowId)
            return Conflict("A job's workflow cannot be changed after creation.");
        job.Update(request.Name ?? job.Name, request.Description ?? job.Description,
            ParsePriority(request.Priority), job.WorkflowId);
        await jobData.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(job, null, null));
    }

    /// <summary>Xóa job theo ID.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
        if (job is null) return NotFound();
        await jobData.DeleteJobAsync(job, cancellationToken);
        return NoContent();
    }

    /// <summary>Hủy job đang chạy và gửi lệnh hủy đến runtime robot.</summary>
    [HttpPost("{id:guid}/cancel")]
    [AllowAnonymous]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
        if (job is null) return NotFound();
        var task = await jobData.GetTaskAsync(id, tracking: true, cancellationToken);
        await AdoptSimulationExecutionIfNeededAsync(id, cancellationToken);
        if ((task is not null && string.Equals(task.ExecutionMode, "sim", StringComparison.OrdinalIgnoreCase))
            || SimulationExecutionStore.TryGet(id, out _))
        {
            var simDocument = await jobData.GetRobotWorkflowDocumentAsync(id, cancellationToken);
            var inventoryCancellation = simDocument is not null && UsesLocalInventoryScope(simDocument);
            if (SimulationExecutionStore.TryGet(id, out var pendingSimulation) && pendingSimulation.Status == "REPORT_PENDING")
                return Accepted(pendingSimulation.CurrentState);
            if (!SimulationExecutionStore.TryGetRuntime(id, out var simulationExecutionMode))
            {
                if (!inventoryCancellation || job.Status != "Pending") return Conflict("Simulation job has not been started.");
                const string queuedSimulation = "sim";
                if (!SimulationExecutionStore.TryStart(id, queuedSimulation, new { status = "ACCEPTED" }))
                    return Conflict("Simulation job is already active.");
                var failure = await FinalizeInventoryAsync(job, queuedSimulation, false, cancellationToken);
                if (failure is not null)
                {
                    MarkSimulationReportPending(id, "CANCELLED", null);
                    return failure;
                }
                var cancelled = new { jobId = id, execution_mode = queuedSimulation, status = "CANCELLED", updatedAt = DateTime.UtcNow };
                SimulationExecutionStore.TryUpdate(id, cancelled);
                await hub.Clients.All.SendAsync("JobStatusChanged", cancelled, cancellationToken);
                return NoContent();
            }
            try
            {
                var cancelRequest = new { command = "cancel_workflow", job_id = id.ToString() };
                using var response = await robotCommands.SendAsync(simulationExecutionMode, cancelRequest, cancellationToken);
                if (!HasStatus(response.RootElement, "accepted"))
                    return Conflict(new { message = ReadMessage(response.RootElement) ?? "Robot did not cancel the workflow." });
            }
            catch (RobotCommandException exception)
            {
                return Conflict(new { message = exception.Message });
            }
            var cancelledState = new
            {
                jobId = id,
                execution_mode = simulationExecutionMode,
                status = inventoryCancellation ? "CANCEL_REQUESTED" : "CANCELLED",
                updatedAt = DateTime.UtcNow
            };
            if (!SimulationExecutionStore.TryUpdate(id, cancelledState))
            {
                if (SimulationExecutionStore.TryGet(id, out var completedSimulation))
                {
                    if (completedSimulation.Status == "CANCELLED") return NoContent();
                    if (completedSimulation.Status == "REPORT_PENDING") return Accepted(completedSimulation.CurrentState);
                }
                return Conflict("Simulation job has already finished.");
            }
            if (!inventoryCancellation && SimulationExecutionStore.TryGet(id, out var cancelledSimulation) && cancelledSimulation.PersistJobStatus)
                await PersistSimulationJobStatusAsync(id, "CANCELLED", cancellationToken);
            await hub.Clients.All.SendAsync("JobStatusChanged", new { jobId = id, status = inventoryCancellation ? "CANCEL_REQUESTED" : "CANCELLED" }, cancellationToken);
            await hub.Clients.All.SendAsync("JobStepChanged", cancelledState, cancellationToken);
            return NoContent();
        }

        if (job.Status == "Cancelled") return NoContent();
        if (job.Status is "Completed" or "Failed")
            return Conflict(new { message = "A completed or failed job cannot be cancelled." });

        if (job.Status == "Running" && task is not null)
        {
            var state = ParseExecutionState(task.ExecutionState) ?? new JsonObject();
            if (!string.Equals(ReadStateString(state, "status"), "CANCEL_REQUESTED", StringComparison.OrdinalIgnoreCase))
            {
                var now = DateTimeOffset.UtcNow;
                state["jobId"] = id.ToString();
                state["execution_mode"] = task.ExecutionMode;
                state["status"] = "CANCEL_REQUESTED";
                state["cancelReason"] = "user";
                state["cancelMessage"] = null;
                state["cancelRequestedAt"] = now;
                state["updatedAt"] = now;
                task.UpdateExecutionState(state.ToJsonString());
                await jobData.SaveChangesAsync(cancellationToken);
            }

            return Accepted(state);
        }

        var cancellationDocument = await jobData.GetRobotWorkflowDocumentAsync(id, cancellationToken);
        if (cancellationDocument is not null && UsesLocalInventoryScope(cancellationDocument)
            && (job.Status != "Pending" || task?.IsDispatched == true))
        {
            try { job.Cancel(); }
            catch (InvalidOperationException exception) { return Conflict(exception.Message); }
            await jobData.SaveChangesAsync(cancellationToken);
            var failure = await FinalizeInventoryAsync(job, task?.ExecutionMode ?? job.ExecutionMode, false, cancellationToken);
            if (failure is not null) return failure;
        }
        try { if (job.Status != "Cancelled") job.Cancel(); }
        catch (InvalidOperationException exception) { return Conflict(exception.Message); }
        if (task is not null)
            task.UpdateExecutionState(JsonSerializer.Serialize(new
            {
                jobId = id,
                execution_mode = task.ExecutionMode,
                status = "CANCELLED",
                updatedAt = DateTime.UtcNow
            }));
        await jobData.SetJobTaskStatusesAsync(id, "Cancelled", cancellationToken);
        await jobData.SaveChangesAsync(cancellationToken);
        await hub.Clients.All.SendAsync("JobStatusChanged", new { jobId = id, status = "CANCELLED" }, cancellationToken);
        return NoContent();
    }

    /// <summary>Làm sạch toàn bộ job đang kẹt (Running/Pending), nhả lease runtime và gửi lệnh dừng robot.</summary>
    [HttpPost("reset")]
    public async Task<IActionResult> ResetStuckJobs(
        [FromQuery] string? execution_mode = null,
        CancellationToken cancellationToken = default)
    {
        string? normalizedMode = string.IsNullOrWhiteSpace(execution_mode)
            ? null
            : execution_mode.Trim().ToLowerInvariant();
        if (normalizedMode is not null && normalizedMode is not ("real" or "sim"))
            return BadRequest(new { message = "execution_mode must be 'real' or 'sim'." });

        var stuckJobs = await jobData.GetNonTerminalJobsAsync(normalizedMode, cancellationToken);
        var cancelledJobIds = new List<Guid>(stuckJobs.Count);
        var now = DateTime.UtcNow;

        foreach (var job in stuckJobs)
        {
            var task = await jobData.GetTaskAsync(job.Id, tracking: true, cancellationToken);
            if (job.Status is "Running" or "Pending")
            {
                job.Cancel();
            }
            if (task is not null)
            {
                task.UpdateExecutionState(JsonSerializer.Serialize(new
                {
                    jobId = job.Id,
                    execution_mode = task.ExecutionMode,
                    status = "CANCELLED",
                    updatedAt = now
                }));
            }
            if (SimulationExecutionStore.TryGet(job.Id, out _))
            {
                SimulationExecutionStore.TryUpdate(job.Id, new
                {
                    jobId = job.Id,
                    execution_mode = job.ExecutionMode,
                    status = "CANCELLED",
                    updatedAt = now
                });
            }
            await jobData.SetJobTaskStatusesAsync(job.Id, "Cancelled", cancellationToken);
            cancelledJobIds.Add(job.Id);
        }

        if (cancelledJobIds.Count > 0)
            await jobData.SaveChangesAsync(cancellationToken);

        foreach (var job in stuckJobs)
        {
            await hub.Clients.All.SendAsync("JobStatusChanged", new { jobId = job.Id, status = "CANCELLED" }, cancellationToken);
            await hub.Clients.All.SendAsync("JobStepChanged", new
            {
                jobId = job.Id,
                execution_mode = job.ExecutionMode,
                status = "CANCELLED",
                updatedAt = now
            }, cancellationToken);
        }

        var modesToReset = normalizedMode is not null ? new[] { normalizedMode } : new[] { "real", "sim" };
        var robotReset = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mode in modesToReset)
        {
            runtimes.Disarm(mode);
            try
            {
                using var wfResp = await robotCommands.SendAsync(mode, new { command = "cancel_all_workflows" }, cancellationToken);
                using var navResp = await robotCommands.SendAsync(mode, new { command = "cancel_navigation" }, cancellationToken);
                robotReset[mode] = HasStatus(wfResp.RootElement, "accepted") ? "reset" : "acknowledged";
            }
            catch (RobotCommandException ex)
            {
                logger.LogInformation(ex, "Robot '{Mode}' did not respond during reset; DB and runtime locks were cleared.", mode);
                robotReset[mode] = "offline_or_skipped";
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                robotReset[mode] = "timeout_skipped";
            }
        }

        return Ok(new
        {
            cancelledCount = cancelledJobIds.Count,
            cancelledJobIds,
            robotReset
        });
    }

    /// <summary>Chạy workflow của job trên runtime SIM hoặc REAL.</summary>
    /// <remarks>Với SIM, trạng thái được giữ trong bộ nhớ và không cập nhật trạng thái job trong database.</remarks>
    [HttpPost("{id:guid}/start")]
    public async Task<IActionResult> Start(Guid id, [FromBody] JobStartRequest? request, CancellationToken cancellationToken)
    {
        await StartGate.WaitAsync(cancellationToken);
        try { return await StartCore(id, request, cancellationToken); }
        finally { StartGate.Release(); }
    }

    [NonAction]
    internal async Task<IActionResult> StartCore(Guid id, JobStartRequest? request, CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
        if (job is null) return NotFound();
        if (job.WorkflowId == Guid.Empty) return Conflict("Job has no workflow.");
        var simulationFinished = SimulationExecutionStore.TryGet(id, out var priorSimulation)
            && priorSimulation.Status is "FAILED" or "CANCELLED";
        if (job.Status is "Failed" or "Cancelled" || simulationFinished)
        {
            using var scopeDocument = JsonDocument.Parse(job.ScopeContext);
            var created = await Create(new JobRequest(job.WorkflowId.ToString(), FormatPriority(job.Priority), job.Name, job.Description,
                ScopeContext: scopeDocument.RootElement.Clone()), cancellationToken);
            if (created.Result is not CreatedAtActionResult { Value: JobResponse newJob })
                return created.Result ?? BadRequest();
            return await StartCore(newJob.Id, request, cancellationToken);
        }
        var jobTask = await jobData.GetTaskAsync(id, tracking: true, cancellationToken);
        var isRetry = job.Status is "Failed" or "Cancelled";
        var requestedExecutionMode = string.IsNullOrWhiteSpace(request?.ExecutionMode)
            ? null
            : request.ExecutionMode.Trim().ToLowerInvariant();
        if (jobTask is not null && requestedExecutionMode is not null
            && !string.Equals(jobTask.ExecutionMode, requestedExecutionMode, StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message = "Runtime id does not match the job's assigned runtime." });
        var execution_mode = jobTask?.ExecutionMode ?? requestedExecutionMode ?? "sim";
        var isSimulation = string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase);

        // A simulation run is transient: the job row remains QUEUED in the database,
        // so its run eligibility is managed by the simulation state store.
        if (!isSimulation && (job.Status == "Running" || job.Status == "Completed"))
            return Conflict("Only queued, failed, or cancelled jobs can start.");
        if (!isSimulation && jobTask?.IsDispatched == true && !isRetry)
            return Conflict("Job has already been dispatched.");
        if (jobTask is null)
            return Conflict(new { message = "Job has no stored task configuration." });
        var document = await jobData.GetRobotWorkflowDocumentAsync(id, cancellationToken);
        if (document is null)
            return Conflict(new { message = "Job has missing or invalid step configuration." });
        if (UsesLocalInventoryScope(document))
        {
            try
            {
                if (inventoryRepository is null) throw new InvalidOperationException("Inventory service is unavailable.");
                using var scope = JsonDocument.Parse(job.ScopeContext);
                var root = scope.RootElement;
                if (!root.TryGetProperty("floor_id", out var floorValue) || !Guid.TryParse(floorValue.ToString(), out var floorId)
                    || !root.TryGetProperty("map_id", out var mapValue) || !Guid.TryParse(mapValue.ToString(), out var mapId)
                    || !root.TryGetProperty("target_shelves", out var shelvesValue) || shelvesValue.ValueKind != JsonValueKind.Array)
                    throw new InvalidOperationException("Stored inventory scope is invalid.");
                var activeMap = runtimes.Get(execution_mode)?.Telemetry?.ActiveMapId;
                if (!string.IsNullOrWhiteSpace(activeMap) && (!Guid.TryParse(activeMap, out var activeMapId) || activeMapId != mapId))
                    throw new InvalidOperationException("The inventory map is not the active robot map.");
                var ids = shelvesValue.EnumerateArray().Select(value => Guid.TryParse(value.ToString(), out var id) ? id : Guid.Empty).ToArray();
                var current = await inventoryRepository.ResolveScopeAsync(floorId, mapId, ids, cancellationToken);
                var selector = document.Steps.Single(step => step.TryGetProperty("output_mapping", out var mapping)
                    && mapping.ValueKind == JsonValueKind.Object && mapping.TryGetProperty("data.selected_shelf", out _));
                var stored = JsonNode.Parse(selector.GetProperty("params").GetProperty("payload").GetProperty("shelves").GetRawText());
                if (root.TryGetProperty("shelves", out var suppliedShelves) && suppliedShelves.ValueKind == JsonValueKind.Array)
                {
                    if (!current.Select(item => item.ShelfId).SequenceEqual(ids))
                        throw new InvalidOperationException("Inventory shelf configuration changed; create a new job.");
                }
                else if (!JsonNode.DeepEquals(stored, JsonSerializer.SerializeToNode(current)))
                    throw new InvalidOperationException("Inventory shelf configuration changed; create a new job.");
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or JsonException)
            {
                return Conflict(new { message = exception.Message });
            }
        }

        if (document.Steps.Any(step =>
            !step.TryGetProperty("sequence", out var sequence) || sequence.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(sequence.GetString()) || step.TryGetProperty("id", out _)
            ))
            return Conflict(new { message = "Job step configurations must use string sequence and must not contain id. Update the workflow and create a new job." });
        var backendBaseUrl = $"{Request.Scheme}://{Request.Host.Value}";

        var isPatrol = string.Equals(document.Type, SystemWorkflowCodes.LibraryPatrol,
            StringComparison.OrdinalIgnoreCase);
        if (!isSimulation && isPatrol)
        {
            if (workflowData is null)
                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    new { message = "Patrol report service is unavailable." });
            await workflowData.SavePatrolReportAsync(id, new PatrolReportWriteData(
                PatrolReportStatus.Process,
                JsonSerializer.Serialize(new { status = nameof(PatrolReportStatus.Process), job_id = id, images = Array.Empty<object>() })), cancellationToken);
        }

        if (runtimes.Get(execution_mode) is null)
        {
            if (!isSimulation && isPatrol)
                await workflowData!.SavePatrolReportAsync(id, new PatrolReportWriteData(PatrolReportStatus.Fail,
                    JsonSerializer.Serialize(new { status = nameof(PatrolReportStatus.Fail), job_id = id, images = Array.Empty<object>() })), cancellationToken);
            return BadRequest(new { message = $"Robot runtime '{execution_mode}' is not configured." });
        }

        var preflightError = runtimes.ValidateGuidanceStart(execution_mode, request?.ArmLeaseId);
        if (preflightError is not null)
        {
            if (!isSimulation && isPatrol)
                await workflowData!.SavePatrolReportAsync(id, new PatrolReportWriteData(PatrolReportStatus.Fail,
                    JsonSerializer.Serialize(new { status = nameof(PatrolReportStatus.Fail), job_id = id, images = Array.Empty<object>() })), cancellationToken);
            return Conflict(new { message = preflightError });
        }

        JsonElement preflightResponse;
        try
        {
            using var response = await robotCommands.SendAsync(execution_mode, new
            {
                command = "preflight_workflow",
                execution_mode = execution_mode,
                require_hardware = !isSimulation,
                require_robot_ui = RequiresRobotUi(document.Steps)
            }, cancellationToken);
            preflightResponse = response.RootElement.Clone();
        }
        catch (RobotCommandException exception)
        {
            logger.LogWarning(exception, "Workflow preflight failed for job {JobId} on {ExecutionMode}.", id, execution_mode);
            if (!isSimulation && isPatrol)
                await workflowData!.SavePatrolReportAsync(id, new PatrolReportWriteData(PatrolReportStatus.Fail,
                    JsonSerializer.Serialize(new { status = nameof(PatrolReportStatus.Fail), job_id = id, images = Array.Empty<object>() })), cancellationToken);
            return Conflict(new { message = exception.Message });
        }
        if (!HasStatus(preflightResponse, "ok"))
        {
            if (!isSimulation && isPatrol)
                await workflowData!.SavePatrolReportAsync(id, new PatrolReportWriteData(PatrolReportStatus.Fail,
                    JsonSerializer.Serialize(new { status = nameof(PatrolReportStatus.Fail), job_id = id, images = Array.Empty<object>() })), cancellationToken);
            return Conflict(new { message = ReadMessage(preflightResponse) ?? "Robot preflight failed." });
        }

        if (!isSimulation && string.Equals(document.Type, "BOOKSHELF_INVENTORY", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (inventoryRepository is null) throw new InvalidOperationException("Inventory service is unavailable.");
                using var scope = JsonDocument.Parse(job.ScopeContext);
                if (!scope.RootElement.TryGetProperty("target_shelves", out var shelves)
                    && !scope.RootElement.TryGetProperty("shelves", out shelves))
                    throw new InvalidOperationException("Inventory job has no selected shelves.");
                await inventoryRepository.InitializeReportAsync(id, shelves, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Could not initialize inventory report for job {JobId}.", id);
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Could not initialize the inventory report." });
            }
        }

        var acceptedState = new
        {
            jobId = id,
            execution_mode = execution_mode,
            status = "ACCEPTED",
            currentStep = (string?)null,
            currentStepType = (string?)null,
            expectedEventType = (string?)null,
            allowedValues = Array.Empty<string>(),
            updatedAt = DateTime.UtcNow
        };

        if (isSimulation)
        {
            if (!SimulationExecutionStore.TryStart(id, execution_mode, acceptedState))
                return Conflict(new { message = "This simulation job is already running." });
            if (UsesLocalInventoryScope(document))
            {
                try
                {
                    if (inventoryWorkflow is null) throw new InvalidOperationException("Inventory service is unavailable.");
                    using var scope = JsonDocument.Parse(job.ScopeContext);
                    await inventoryWorkflow.InitializeSimulationAsync(id, scope.RootElement, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "Could not initialize simulation inventory report for {JobId}.", id);
                    MarkSimulationReportPending(id, "FAILED", exception.Message);
                    return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Could not initialize the inventory report." });
                }
            }
        }
        else
        {
            try
            {
                if (isRetry)
                {
                    job.Retry();
                    await jobData.PrepareJobForRetryAsync(id, cancellationToken);
                }
                job.Start();
                jobTask!.Start();
                jobTask.MarkDispatched();
                jobTask.UpdateExecutionState(JsonSerializer.Serialize(acceptedState));
                await jobData.SaveChangesAsync(cancellationToken);
            }
            catch (InvalidOperationException exception)
            {
                return Conflict(exception.Message);
            }
        }

        try
        {
            var robotRequest = new {
                command = "start_workflow",
                job_id = id.ToString(),
                backend_base_url = backendBaseUrl,
                steps = document.Steps
            };
            using var response = await robotCommands.SendAsync(execution_mode, robotRequest, cancellationToken);
            var payload = response.RootElement.Clone();
            if (!HasStatus(payload, "accepted"))
            {
                var failedState = new
                {
                    jobId = id, execution_mode = execution_mode, status = "FAILED",
                    error = ReadMessage(payload), updatedAt = DateTime.UtcNow
                };
                if (isSimulation)
                {
                    if (UsesLocalInventoryScope(document))
                    {
                        var failure = await FinalizeInventoryAsync(job, execution_mode, false, cancellationToken);
                        if (failure is not null) { MarkSimulationReportPending(id, "FAILED", ReadMessage(payload)); return failure; }
                    }
                    SimulationExecutionStore.TryUpdate(id, failedState);
                }
                else
                {
                    if (UsesLocalInventoryScope(document))
                    {
                        var failure = await FinalizeInventoryAsync(job, execution_mode, false, cancellationToken);
                        if (failure is not null) return failure;
                    }
                    job.Fail();
                    jobTask!.UpdateExecutionState(JsonSerializer.Serialize(failedState));
                    await jobData.SetJobTaskStatusesAsync(id, "Failed", cancellationToken);
                    await jobData.SaveChangesAsync(cancellationToken);
                }
                return Conflict(new { message = ReadMessage(payload) ?? "Robot rejected the workflow." });
            }
            return Accepted(new { jobId = id, execution_mode = execution_mode, status = "ACCEPTED" });
        }
        catch (RobotCommandException exception)
        {
            var failedState = new
            {
                jobId = id, execution_mode = execution_mode, status = "FAILED",
                error = exception.Message, updatedAt = DateTime.UtcNow
            };
            if (isSimulation)
            {
                if (UsesLocalInventoryScope(document))
                {
                    var failure = await FinalizeInventoryAsync(job, execution_mode, false, cancellationToken);
                    if (failure is not null) { MarkSimulationReportPending(id, "FAILED", exception.Message); return failure; }
                }
                SimulationExecutionStore.TryUpdate(id, failedState);
            }
            else
            {
                if (UsesLocalInventoryScope(document))
                {
                    var failure = await FinalizeInventoryAsync(job, execution_mode, false, cancellationToken);
                    if (failure is not null) return failure;
                }
                job.Fail();
                jobTask!.UpdateExecutionState(JsonSerializer.Serialize(failedState));
                await jobData.SetJobTaskStatusesAsync(id, "Failed", cancellationToken);
                await jobData.SaveChangesAsync(cancellationToken);
            }
            return Conflict(new { message = exception.Message });
        }
    }

    /// <summary>Lấy trạng thái lần chạy hiện tại, ví dụ QUEUED, RUNNING, WAITING hoặc SUCCEEDED.</summary>
    [HttpGet("{id:guid}/execution")]
    public async Task<IActionResult> GetExecution(Guid id, CancellationToken cancellationToken)
    {
        var task = await jobData.GetTaskAsync(id, tracking: false, cancellationToken);
        await AdoptSimulationExecutionIfNeededAsync(id, cancellationToken);
        if (SimulationExecutionStore.TryGet(id, out var simulation)) return Ok(simulation.CurrentState);
        if (task is null)
        {
            var exists = await jobData.JobExistsAsync(id, cancellationToken);
            return exists
                ? Ok(new { jobId = id, execution_mode = "sim", status = "QUEUED" })
                : NotFound();
        }
        if (string.Equals(task.ExecutionMode, "sim", StringComparison.OrdinalIgnoreCase))
            return Ok(new { jobId = id, execution_mode = task.ExecutionMode, status = "QUEUED" });
        if (string.IsNullOrWhiteSpace(task.ExecutionState))
            return Ok(new { jobId = id, execution_mode = task.ExecutionMode, status = "QUEUED" });
        try
        {
            using var document = JsonDocument.Parse(task.ExecutionState);
            return Ok(document.RootElement.Clone());
        }
        catch (JsonException)
        {
            return Ok(new { jobId = id, execution_mode = task.ExecutionMode, status = "UNKNOWN" });
        }
    }

    /// <summary>Lấy lịch sử cập nhật step của lần chạy job.</summary>
    [HttpGet("{id:guid}/execution/events")]
    public async Task<IActionResult> GetExecutionEvents(Guid id, CancellationToken cancellationToken)
    {
        var task = await jobData.GetTaskAsync(id, tracking: false, cancellationToken);
        await AdoptSimulationExecutionIfNeededAsync(id, cancellationToken);
        if (SimulationExecutionStore.TryGet(id, out var simulation)) return Ok(simulation.Events);
        if (task is null || string.Equals(task.ExecutionMode, "sim", StringComparison.OrdinalIgnoreCase))
            return Ok(Array.Empty<JsonElement>());
        var stateDocuments = await jobData.GetWorkflowStepEventDataAsync(id, cancellationToken);
        var states = new List<JsonElement>(stateDocuments.Count);
        foreach (var data in stateDocuments)
        {
            if (string.IsNullOrWhiteSpace(data)) continue;
            try
            {
                using var document = JsonDocument.Parse(data);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                    states.Add(document.RootElement.Clone());
            }
            catch (JsonException) { }
        }

        return Ok(states);
    }

    /// <summary>Gửi sự kiện hoặc câu trả lời của người dùng đến workflow robot đang chạy.</summary>
    [HttpPost("{id:guid}/execution/events")]
    public async Task<IActionResult> SubmitExecutionEvent(
        Guid id,
        JobExecutionEventRequest request,
        CancellationToken cancellationToken)
    {
        var task = await jobData.GetTaskAsync(id, tracking: true, cancellationToken);
        await AdoptSimulationExecutionIfNeededAsync(id, cancellationToken);
        if (string.IsNullOrWhiteSpace(request.EventType)) return BadRequest(new { message = "eventType is required." });
        string execution_mode;
        if (SimulationExecutionStore.TryGetRuntime(id, out var simulationExecutionMode))
        {
            execution_mode = simulationExecutionMode;
        }
        else
        {
            if (task is null) return NotFound();
            if (string.Equals(task.ExecutionMode, "sim", StringComparison.OrdinalIgnoreCase))
                return Conflict("Simulation job has not started in this API session.");
            if (!task.IsDispatched) return Conflict("Job has not started.");
            execution_mode = task.ExecutionMode;
        }
        try
        {
            using var response = await robotCommands.SendAsync(execution_mode, new
            {
                command = "submit_event",
                job_id = id.ToString(),
                event_type = request.EventType.Trim().ToUpperInvariant(),
                data = request.Data
            }, cancellationToken);
            var payload = response.RootElement.Clone();
            return HasStatus(payload, "accepted") ? Accepted(payload) : Conflict(payload);
        }
        catch (RobotCommandException exception)
        {
            return Conflict(new { message = exception.Message });
        }
    }

    /// <summary>Nhận callback trạng thái step từ Pi và phát cập nhật realtime qua SignalR.</summary>
    [HttpPost("{id:guid}/execution/events/state")]
    [AllowAnonymous]
    public async Task<IActionResult> UpdateExecutionState(
        Guid id,
        JobExecutionStateRequest request,
        CancellationToken cancellationToken)
    {
        var supportedStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "QUEUED", "ACCEPTED", "RUNNING", "WAITING", "STEP_COMPLETED", "STEP_FAILED", "SUCCEEDED", "COMPLETED", "FAILED", "CANCELLED"
        };
        if (string.IsNullOrWhiteSpace(request.Status) || !supportedStatuses.Contains(request.Status))
            return BadRequest(new { message = "Unsupported workflow execution status." });
        var stepResult = request.Result;
        var normalizedEventStatus = request.Status.Trim().ToUpperInvariant();
        if (normalizedEventStatus is "SUCCEEDED" or "COMPLETED" or "FAILED" or "CANCELLED")
        {
            var eventDocument = await jobData.GetRobotWorkflowDocumentAsync(id, cancellationToken);
            if (eventDocument is not null && UsesLocalInventoryScope(eventDocument))
                return Accepted(new { jobId = id, status = "AWAITING_COMPLETION" });
        }

        await AdoptSimulationExecutionIfNeededAsync(id, cancellationToken);
        if (SimulationExecutionStore.TryGet(id, out var simulation))
        {
            if (simulation.Status == "REPORT_PENDING") return Accepted(simulation.CurrentState);
            if (!string.IsNullOrWhiteSpace(request.ExecutionMode)
                && !string.Equals(simulation.ExecutionMode, request.ExecutionMode, StringComparison.OrdinalIgnoreCase))
                return Conflict(new { message = "Runtime id does not match the active simulation." });
            var simulationState = new
            {
                jobId = id,
                execution_mode = simulation.ExecutionMode,
                status = request.Status.ToUpperInvariant(),
                currentStep = request.StepId,
                stepRunId = request.StepRunId,
                currentStepName = request.StepName,
                currentStepType = request.StepType,
                expectedEventType = request.ExpectedEventType,
                allowedValues = request.AllowedValues ?? [],
                expectedBookId = request.ExpectedBookId,
                result = stepResult,
                error = request.Error,
                updatedAt = DateTime.UtcNow
            };
            if (!SimulationExecutionStore.TryUpdate(id, simulationState, recordEvent: true))
                return Conflict(new { message = "The simulation has finished." });
            if (normalizedEventStatus is "SUCCEEDED" or "COMPLETED")
            {
                var finished = await jobData.GetJobAsync(id, tracking: false, cancellationToken);
                if (finished is not null && !await IsChargingWorkflowAsync(finished, cancellationToken))
                    QueueNextJob(finished, simulation.ExecutionMode);
            }
            await hub.Clients.All.SendAsync("JobStepChanged", simulationState, cancellationToken);
            return Accepted(simulationState);
        }

        var task = await jobData.GetTaskAsync(id, tracking: true, cancellationToken);
        if (task is not null && string.Equals(task.ExecutionMode, "sim", StringComparison.OrdinalIgnoreCase)
            || task is null && string.Equals(request.ExecutionMode, "sim", StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message = "No active in-memory simulation exists for this job." });
        if (task is null)
        {
            var legacyJob = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
            if (legacyJob is null) return NotFound();
            if (legacyJob.Status == "Pending") legacyJob.Start();
            task = await jobData.CreateMissingJobTaskAsync(
                id, legacyJob.WorkflowId, request.ExecutionMode ?? "real", cancellationToken);
            task.Start();
            task.MarkDispatched();
            await jobData.SaveChangesAsync(cancellationToken);
        }
        var job = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
        if (job is null) return NotFound();
        if (job.Status is "Completed" or "Failed" or "Cancelled")
            return Accepted(new { jobId = id, execution_mode = task.ExecutionMode, status = job.Status.ToUpperInvariant() });
        if (!string.IsNullOrWhiteSpace(request.ExecutionMode)
            && !string.Equals(task.ExecutionMode, request.ExecutionMode, StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message = "Runtime id does not match the assigned job runtime." });

        var existingExecutionState = ParseExecutionState(task.ExecutionState);
        var cancellationPending = string.Equals(ReadStateString(existingExecutionState, "status"),
            "CANCEL_REQUESTED", StringComparison.OrdinalIgnoreCase);
        var normalizedRequestStatus = request.Status.Trim().ToUpperInvariant();
        var terminalRequest = normalizedRequestStatus is "SUCCEEDED" or "COMPLETED" or "FAILED" or "CANCELLED";
        if (cancellationPending && !terminalRequest)
            return Accepted(existingExecutionState);

        if (string.Equals(request.Status, "ACCEPTED", StringComparison.OrdinalIgnoreCase))
        {
            if (job.Status == "Pending") job.Start();
            if (!task.StartedAtUtc.HasValue) task.Start();
        }

        if (terminalRequest)
        {
            var cancelForTimeout = cancellationPending
                && string.Equals(ReadStateString(existingExecutionState, "cancelReason"), "timeout", StringComparison.OrdinalIgnoreCase);
            var terminalStatus = normalizedRequestStatus == "CANCELLED" && cancelForTimeout
                ? "FAILED"
                : normalizedRequestStatus is "SUCCEEDED" or "COMPLETED" ? "COMPLETED" : normalizedRequestStatus;
            var terminalError = cancelForTimeout
                ? ReadStateString(existingExecutionState, "cancelMessage") ?? request.Error
                : request.Error;

            var charging = await IsChargingWorkflowAsync(job, cancellationToken);
            if (charging && await HasCompletedChargingWorkflowAsync(id, cancellationToken))
                return Accepted(existingExecutionState ?? new JsonObject { ["jobId"] = id.ToString(), ["status"] = "COMPLETED" });
            var keepRunning = charging && terminalStatus == "COMPLETED";
            if (keepRunning) await jobData.RecordChargingWorkflowCompletedAsync(id, cancellationToken);

            if (job.Status is not ("Completed" or "Failed" or "Cancelled"))
            {
                if (terminalStatus == "CANCELLED") job.Cancel();
                else if (terminalStatus == "COMPLETED") { if (!keepRunning) job.Complete(); }
                else job.Fail();
            }
            try { task.Complete(); } catch (InvalidOperationException) { }

            var terminalState = new
            {
                jobId = id,
                execution_mode = task.ExecutionMode,
                status = terminalStatus,
                currentStep = request.StepId,
                stepRunId = request.StepRunId,
                currentStepName = request.StepName,
                currentStepType = request.StepType,
                expectedEventType = request.ExpectedEventType,
                allowedValues = request.AllowedValues ?? [],
                expectedBookId = request.ExpectedBookId,
                result = stepResult,
                error = terminalError,
                updatedAt = DateTime.UtcNow
            };
            task.UpdateExecutionState(JsonSerializer.Serialize(terminalState));
            var taskStatus = terminalStatus switch
            {
                "CANCELLED" => "Cancelled",
                "COMPLETED" => "Completed",
                _ => "Failed",
            };
            await jobData.SetJobTaskStatusesAsync(id, taskStatus, cancellationToken);
            if (terminalStatus == "COMPLETED" && !keepRunning) QueueNextJob(job, task.ExecutionMode);
            await hub.Clients.All.SendAsync("JobStatusChanged", new { jobId = id, status = keepRunning ? "RUNNING" : terminalStatus }, cancellationToken);
            await hub.Clients.All.SendAsync("JobStepChanged", terminalState, cancellationToken);
            return Accepted(terminalState);
        }

        var state = new
        {
            jobId = id,
            execution_mode = task.ExecutionMode,
            status = request.Status,
            currentStep = request.StepId,
            stepRunId = request.StepRunId,
            currentStepName = request.StepName,
            currentStepType = request.StepType,
            expectedEventType = request.ExpectedEventType,
            allowedValues = request.AllowedValues ?? [],
            expectedBookId = request.ExpectedBookId,
            result = stepResult,
            error = request.Error,
            updatedAt = DateTime.UtcNow
        };
        task.UpdateExecutionState(JsonSerializer.Serialize(state));
        if (request.Status.Equals("STEP_COMPLETED", StringComparison.OrdinalIgnoreCase)
            || request.Status.Equals("STEP_FAILED", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(request.StepId))
                return BadRequest(new { message = "stepId is required for a completed or failed step." });
            try
            {
                var recorded = await jobData.RecordWorkflowStepResultAsync(id, request.StepId, request.Status,
                    JsonSerializer.Serialize(state), cancellationToken);
                if (!recorded) await jobData.SaveChangesAsync(cancellationToken);
            }
            catch (InvalidOperationException exception)
            {
                return Conflict(new { message = exception.Message });
            }
        }
        else
        {
            await jobData.SaveChangesAsync(cancellationToken);
        }
        await PublishLibrarianWorkflowNotificationAsync(id, task.ExecutionMode, request, stepResult, cancellationToken);
        await hub.Clients.All.SendAsync("JobStepChanged", state, cancellationToken);
        return Accepted(state);
    }

    /// <summary>Nhận callback kết thúc workflow và cập nhật trạng thái job.</summary>
    [HttpPost("{id:guid}/execution/completed")]
    [AllowAnonymous]
    public async Task<IActionResult> CompleteExecution(
        Guid id,
        JobExecutionCompletionRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Status))
            return BadRequest(new { message = "status must be SUCCEEDED, COMPLETED, FAILED, or CANCELLED." });
        var normalizedStatus = request.Status.Trim().ToUpperInvariant();
        if (normalizedStatus is not ("SUCCEEDED" or "COMPLETED" or "FAILED" or "CANCELLED"))
            return BadRequest(new { message = "status must be SUCCEEDED, COMPLETED, FAILED, or CANCELLED." });

        await AdoptSimulationExecutionIfNeededAsync(id, cancellationToken);
        if (SimulationExecutionStore.TryGet(id, out var simulation))
        {
            if (simulation.Status == "REPORT_PENDING"
                && simulation.CurrentState.TryGetProperty("terminalStatus", out var savedStatus)
                && savedStatus.ValueKind == JsonValueKind.String)
                normalizedStatus = savedStatus.GetString() ?? normalizedStatus;
            var simulationJob = await jobData.GetJobAsync(id, tracking: false, cancellationToken);
            var simulationDocument = await jobData.GetRobotWorkflowDocumentAsync(id, cancellationToken);
            if (simulationJob is not null && simulationDocument is not null && UsesLocalInventoryScope(simulationDocument))
            {
                var failure = await FinalizeInventoryAsync(simulationJob, simulation.ExecutionMode,
                    normalizedStatus is "SUCCEEDED" or "COMPLETED", cancellationToken);
                if (failure is not null)
                {
                    MarkSimulationReportPending(id, normalizedStatus is "SUCCEEDED" or "COMPLETED" ? "SUCCEEDED" : normalizedStatus, request.Message);
                    return failure;
                }
            }
            var simulationStatus = normalizedStatus is "SUCCEEDED" or "COMPLETED" ? "SUCCEEDED" : normalizedStatus;
            var simulationState = new
            {
                jobId = id,
                execution_mode = simulation.ExecutionMode,
                status = simulationStatus,
                currentStep = (string?)null,
                currentStepType = (string?)null,
                error = request.Message,
                updatedAt = DateTime.UtcNow
            };
            if (!SimulationExecutionStore.TryUpdate(id, simulationState))
                return Accepted(simulation.CurrentState);
            if (simulation.PersistJobStatus)
                await PersistSimulationJobStatusAsync(id, simulationStatus, cancellationToken);
            var keepSimulationRunning = simulation.PersistJobStatus && simulationJob is not null
                && simulationStatus == "SUCCEEDED" && await IsChargingWorkflowAsync(simulationJob, cancellationToken);
            if (simulationStatus == "SUCCEEDED" && simulationJob is not null
                && !await IsChargingWorkflowAsync(simulationJob, cancellationToken))
                QueueNextJob(simulationJob, simulation.ExecutionMode);
            await hub.Clients.All.SendAsync("JobStatusChanged", new { jobId = id, status = keepSimulationRunning ? "RUNNING" : simulationStatus }, cancellationToken);
            await hub.Clients.All.SendAsync("JobStepChanged", simulationState, cancellationToken);
            return Accepted(simulationState);
        }

        var job = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
        if (job is null) return NotFound();
        var task = await jobData.GetTaskAsync(id, tracking: true, cancellationToken);
        if ((task is not null && string.Equals(task.ExecutionMode, "sim", StringComparison.OrdinalIgnoreCase))
            || task is null)
            return Conflict(new { message = "No active in-memory simulation exists for this job." });
        if (task is null)
        {
            var legacySucceeded = normalizedStatus is "SUCCEEDED" or "COMPLETED";
            if (job.Status is not ("Completed" or "Failed" or "Cancelled"))
            {
                if (normalizedStatus == "CANCELLED") job.Cancel();
                else if (legacySucceeded) job.Complete();
                else job.Fail();
            }
            await jobData.SaveChangesAsync(cancellationToken);
            await hub.Clients.All.SendAsync("JobStatusChanged", new { jobId = id, status = normalizedStatus }, cancellationToken);
            return Accepted(new { jobId = id, status = normalizedStatus });
        }

        if (job.Status is "Completed" or "Failed" or "Cancelled")
        {
            var persistedState = ParseExecutionState(task.ExecutionState);
            return Accepted(persistedState ?? new JsonObject
            {
                ["jobId"] = id.ToString(),
                ["execution_mode"] = task.ExecutionMode,
                ["status"] = job.Status.ToUpperInvariant()
            });
        }

        var isCharging = await IsChargingWorkflowAsync(job, cancellationToken);
        if (isCharging && await HasCompletedChargingWorkflowAsync(id, cancellationToken))
            return Accepted(ParseExecutionState(task.ExecutionState) ?? new JsonObject { ["jobId"] = id.ToString(), ["status"] = "SUCCEEDED" });

        var existingState = ParseExecutionState(task.ExecutionState);
        var cancelForTimeout = string.Equals(ReadStateString(existingState, "status"), "CANCEL_REQUESTED", StringComparison.OrdinalIgnoreCase)
            && string.Equals(ReadStateString(existingState, "cancelReason"), "timeout", StringComparison.OrdinalIgnoreCase);
        var cancelled = normalizedStatus == "CANCELLED";
        var succeeded = normalizedStatus is "SUCCEEDED" or "COMPLETED";
        var terminalStatus = cancelled && cancelForTimeout ? "FAILED"
            : cancelled ? "CANCELLED"
            : succeeded ? "SUCCEEDED"
            : "FAILED";
        var terminalError = cancelForTimeout
            ? ReadStateString(existingState, "cancelMessage") ?? request.Message
            : request.Message;
        var workflowDocument = await jobData.GetRobotWorkflowDocumentAsync(id, cancellationToken);
        if (workflowDocument is not null && UsesLocalInventoryScope(workflowDocument))
        {
            var pendingState = existingState ?? new JsonObject();
            var pendingStatus = ReadStateString(pendingState, "reportTerminalStatus");
            if (pendingStatus is not null)
            {
                terminalStatus = pendingStatus;
                terminalError = ReadStateString(pendingState, "reportTerminalError");
            }
            pendingState["status"] = "REPORT_PENDING";
            pendingState["reportTerminalStatus"] = terminalStatus;
            pendingState["reportTerminalError"] = terminalError;
            pendingState["updatedAt"] = DateTimeOffset.UtcNow;
            task.UpdateExecutionState(pendingState.ToJsonString());
            await jobData.SaveChangesAsync(cancellationToken);
            existingState = pendingState;
            var failure = await FinalizeInventoryAsync(job, task.ExecutionMode, terminalStatus is "SUCCEEDED" or "COMPLETED", cancellationToken);
            if (failure is not null) return failure;
        }
        var keepJobRunning = isCharging && terminalStatus is "SUCCEEDED" or "COMPLETED";
        if (keepJobRunning) await jobData.RecordChargingWorkflowCompletedAsync(id, cancellationToken);
        if (terminalStatus == "CANCELLED") job.Cancel();
        else if (terminalStatus is "SUCCEEDED" or "COMPLETED") { if (!keepJobRunning) job.Complete(); }
        else job.Fail();
        try { task.Complete(); } catch (InvalidOperationException) { }
        var state = existingState ?? new JsonObject();
        state["jobId"] = id.ToString();
        state["execution_mode"] = task.ExecutionMode;
        state["status"] = terminalStatus;
        state["currentStep"] = null;
        state["currentStepType"] = null;
        state["error"] = terminalError;
        state.Remove("reportTerminalStatus");
        state.Remove("reportTerminalError");
        state["updatedAt"] = DateTimeOffset.UtcNow;
        task.UpdateExecutionState(state.ToJsonString());
        var finalTaskStatus = terminalStatus switch
        {
            "CANCELLED" => "Cancelled",
            "SUCCEEDED" or "COMPLETED" => "Completed",
            _ => "Failed"
        };
        await jobData.SetJobTaskStatusesAsync(id, finalTaskStatus, cancellationToken);
        if (terminalStatus is "SUCCEEDED" or "COMPLETED" && !keepJobRunning)
            QueueNextJob(job, task.ExecutionMode);
        await hub.Clients.All.SendAsync("JobStatusChanged", new { jobId = id, status = keepJobRunning ? "RUNNING" : terminalStatus }, cancellationToken);
        await hub.Clients.All.SendAsync("JobStepChanged", state, cancellationToken);
        return Accepted(state);
    }

    private async Task<IActionResult?> FinalizeInventoryAsync(Job job, string execution_mode, bool requireComplete,
        CancellationToken cancellationToken)
    {
        try
        {
            if (inventoryWorkflow is null) throw new InvalidOperationException("Inventory service is unavailable.");
            using var scope = JsonDocument.Parse(job.ScopeContext);
            await inventoryWorkflow.FinalizeAsync(job.Id, execution_mode, scope.RootElement, requireComplete, cancellationToken);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Inventory report finalization failed for job {JobId}.", job.Id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Inventory report finalization failed; retry the completion callback.", detail = exception.Message });
        }
    }

    private static void MarkSimulationReportPending(Guid jobId, string terminalStatus, string? error) =>
        SimulationExecutionStore.TryUpdate(jobId, new { jobId, execution_mode = "sim", status = "REPORT_PENDING", terminalStatus, error, updatedAt = DateTime.UtcNow });

    /// <summary>Đánh dấu job hoàn thành thủ công.</summary>
    [HttpPost("{id:guid}/complete")]
    public async Task<IActionResult> Complete(Guid id, CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
        if (job is null) return NotFound();
        var task = await jobData.GetTaskAsync(id, tracking: false, cancellationToken);
        var charging = await IsChargingWorkflowAsync(job, cancellationToken);
        if (job.Status == "Completed") return NoContent();
        var isSimulation = (task is not null && string.Equals(task.ExecutionMode, "sim", StringComparison.OrdinalIgnoreCase))
            || SimulationExecutionStore.TryGet(id, out _);
        if (isSimulation)
        {
            if (!charging || !SimulationExecutionStore.TryGet(id, out var run) || run.Status is not ("SUCCEEDED" or "COMPLETED"))
                return Conflict(new { message = "Simulation charging workflow must finish successfully before manual completion." });
        }
        else if (charging && (job.Status != "Running" || !await HasCompletedChargingWorkflowAsync(id, cancellationToken)))
            return Conflict(new { message = "Charging workflow must finish successfully before manual completion." });
        job.Complete();
        var workflow = await jobData.GetWorkflowAsync(job.WorkflowId, tracking: false, cancellationToken);
        if (string.Equals(workflow?.Code, SystemWorkflowCodes.LibraryPatrol, StringComparison.OrdinalIgnoreCase))
            await jobData.SetJobTaskStatusesAsync(id, "Completed", cancellationToken);
        await jobData.SaveChangesAsync(cancellationToken);
        QueueNextJob(job, task?.ExecutionMode ?? job.ExecutionMode);
        await hub.Clients.All.SendAsync("JobStatusChanged", new { jobId = id, status = "COMPLETED" }, cancellationToken);
        return NoContent();
    }

    private void QueueNextJob(Job job, string executionMode)
    {
        if (pendingJobs is null) return;
        pendingJobs.RequestDispatch(job.RobotId, executionMode, $"{Request.Scheme}://{Request.Host.Value}");
    }

    private static JobResponse ToResponse(Job job, string? robotName, Guid? robotId, string? execution_mode = null,
        string? statusOverride = null) =>
        new(job.Id, job.WorkflowId, job.Name, job.Description,
            statusOverride ?? FormatJobStatus(job.Status), FormatPriority(job.Priority),
            job.CreatedAtUtc, job.StartedAtUtc, job.CompletedAtUtc, robotId, robotName,
            job.ExecutionMode, ParseExecutionState(job.ScopeContext) is { } scope
                ? JsonSerializer.SerializeToElement(scope) : null);

    private static string FormatJobStatus(string status) =>
        status == "Pending" ? "QUEUED" : status.ToUpperInvariant();

    private async Task PublishLibrarianWorkflowNotificationAsync(
        Guid jobId,
        string execution_mode,
        JobExecutionStateRequest request,
        JsonElement? stepResult,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(request.Status, "STEP_COMPLETED", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(request.StepType, "NOTIFY", StringComparison.OrdinalIgnoreCase)
            || stepResult is not JsonElement result
            || result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("channel", out var channel)
            || channel.ValueKind != JsonValueKind.String
            || !string.Equals(channel.GetString(), "LIBRARIAN_WS", StringComparison.OrdinalIgnoreCase))
            return;

        var message = result.TryGetProperty("message", out var content) && content.ValueKind == JsonValueKind.String
            ? content.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(message)) return;
        var eventType = result.TryGetProperty("event_type", out var eventTypeValue)
            && eventTypeValue.ValueKind == JsonValueKind.String
                ? eventTypeValue.GetString()
                : null;

        var payload = result.TryGetProperty("payload", out var notificationPayload)
            && notificationPayload.ValueKind == JsonValueKind.Object
                ? notificationPayload
                : default;
        if (string.Equals(eventType, "PATROL_COMPLETED", StringComparison.OrdinalIgnoreCase))
        {
            var reportId = payload.ValueKind == JsonValueKind.Object && TryReadGuid(payload, "report_id", out var parsedReportId)
                ? parsedReportId
                : Guid.Empty;
            await hub.Clients.Group(RobotHub.LibrarianGroup).SendAsync("PATROL_COMPLETED", new
            {
                jobId,
                reportId,
                reportType = ReadString(payload, "report_type") ?? "PATROL",
                execution_mode = execution_mode,
                observationCount = ReadInt(payload, "observation_count"),
                fallenBookCount = ReadInt(payload, "fallen_book_count"),
                unknownObstacleCount = ReadInt(payload, "obstacle_count"),
                otherWarningCount = ReadInt(payload, "warning_count"),
                completedAtUtc = DateTime.UtcNow
            }, cancellationToken);
        }
        await hub.Clients.Group(RobotHub.LibrarianGroup).SendAsync("LibrarianNotification", new
        {
            type = eventType ?? "WORKFLOW_NOTIFICATION",
            execution_mode = execution_mode,
            jobId,
            message,
            createdAt = DateTime.UtcNow
        }, cancellationToken);
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(propertyName, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool RequiresRobotUi(IReadOnlyList<JsonElement> steps)
    {
        foreach (var step in steps)
        {
            var stepType = ReadString(step, "type")?.Trim().ToUpperInvariant();
            var parameters = step.ValueKind == JsonValueKind.Object
                && step.TryGetProperty("params", out var nestedParameters)
                && nestedParameters.ValueKind == JsonValueKind.Object
                    ? nestedParameters
                    : step;

            if (stepType == "DISPLAY") return true;
            if (stepType != "WAIT"
                || !string.Equals(ReadString(parameters, "wait_for"), "USER_TOUCH", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!parameters.TryGetProperty("show_ui", out var showUi)
                || showUi.ValueKind != JsonValueKind.False)
                return true;
        }

        return false;
    }

    private static int ReadInt(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(propertyName, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : 0;

    private static bool TryReadGuid(JsonElement element, string propertyName, out Guid value)
    {
        value = Guid.Empty;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(propertyName, out var item)
            && item.ValueKind == JsonValueKind.String && Guid.TryParse(item.GetString(), out value);
    }

    private static string? GetTransientSimulationStatus(Guid jobId, string? execution_mode, string jobStatus)
    {
        if (execution_mode is not null && !string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase)) return null;
        return SimulationExecutionStore.TryGet(jobId, out var snapshot)
            ? snapshot.Status
            : jobStatus == "Running" ? "RUNNING" : "QUEUED";
    }

    private static string GetReportedJobStatus(Job job, JobTask? task)
    {
        if (job.Status == "Running"
            && string.Equals(ReadExecutionStateString(task?.ExecutionState, "status"), "CANCEL_REQUESTED", StringComparison.OrdinalIgnoreCase))
            return "CANCEL_REQUESTED";

        return GetTransientSimulationStatus(job.Id, task?.ExecutionMode, job.Status)
            ?? (job.Status == "Pending" ? "QUEUED" : job.Status.ToUpperInvariant());
    }

    private static JsonObject? ParseExecutionState(string? executionState)
    {
        if (string.IsNullOrWhiteSpace(executionState)) return null;
        try { return JsonNode.Parse(executionState) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static string? ReadStateString(JsonObject? state, string propertyName) =>
        state?[propertyName] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string? ReadExecutionStateString(string? executionState, string propertyName) =>
        ReadStateString(ParseExecutionState(executionState), propertyName);

    private async Task AdoptSimulationExecutionIfNeededAsync(
        Guid jobId,
        CancellationToken cancellationToken)
    {
        if (SimulationExecutionStore.TryGet(jobId, out _)) return;
        var task = await jobData.GetTaskAsync(jobId, tracking: false, cancellationToken);
        if (task is null || !string.Equals(task.ExecutionMode, "sim", StringComparison.OrdinalIgnoreCase)
            || !task.IsDispatched)
            return;

        var job = await jobData.GetJobAsync(jobId, tracking: false, cancellationToken);
        if (job?.Status != "Running") return;
        var acceptedState = new
        {
            jobId,
            execution_mode = task.ExecutionMode,
            status = "ACCEPTED",
            currentStep = (string?)null,
            currentStepType = (string?)null,
            expectedEventType = (string?)null,
            allowedValues = Array.Empty<string>(),
            updatedAt = DateTime.UtcNow
        };
        SimulationExecutionStore.TryStart(jobId, task.ExecutionMode, acceptedState,
            persistJobStatus: true);
    }

    private async Task PersistSimulationJobStatusAsync(
        Guid jobId,
        string status,
        CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(jobId, tracking: true, cancellationToken);
        if (job is null) return;
        if (status is "SUCCEEDED" or "COMPLETED")
        {
            if (await IsChargingWorkflowAsync(job, cancellationToken))
                await jobData.RecordChargingWorkflowCompletedAsync(jobId, cancellationToken);
            else job.Complete();
        }
        else if (status == "CANCELLED") job.Cancel();
        else job.Fail();
        await jobData.SetJobTaskStatusesAsync(jobId,
            status is "SUCCEEDED" or "COMPLETED" ? "Completed" : status == "CANCELLED" ? "Cancelled" : "Failed",
            cancellationToken);
        await jobData.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> IsChargingWorkflowAsync(Job job, CancellationToken cancellationToken)
    {
        var workflow = await jobData.GetWorkflowAsync(job.WorkflowId, tracking: false, cancellationToken);
        return string.Equals(workflow?.Code, SystemWorkflowCodes.RobotReturnAndCharging, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> HasCompletedChargingWorkflowAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var steps = await jobData.GetJobStepsWithEventsAsync(jobId, cancellationToken);
        return steps.Any(step => step.Events.Any(item => item.EventType == "CHARGING_WORKFLOW_COMPLETED"));
    }

    private async Task<Dictionary<string, object?>> ReadInitialContextAsync(Guid jobId, CancellationToken cancellationToken)
    {
        if (SimulationExecutionStore.TryGetInitialContext(jobId, out var simulationContext))
            return ParseInitialContext(simulationContext);
        var raw = await jobData.GetInitialContextAsync(jobId, cancellationToken);
        return ParseInitialContext(raw);
    }

    private static Dictionary<string, object?> ParseInitialContext(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new Dictionary<string, object?>();
        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return new Dictionary<string, object?>();
            return document.RootElement.EnumerateObject().ToDictionary(item => item.Name, item => (object?)item.Value.Clone());
        }
        catch (JsonException) { return new Dictionary<string, object?>(); }
    }

    private static void RestoreLegacyGuidanceQuery(Job job, IDictionary<string, object?> initialContext)
    {
        if (initialContext.ContainsKey("query")) return;

        var prefix = job.Name switch
        {
            "Search & Guide to Book" => "Reader search: ",
            "Search & Guide to Facility" => "Reader facility search: ",
            _ => null
        };
        if (prefix is null || job.Description is not { } description
            || !description.StartsWith(prefix, StringComparison.Ordinal)) return;

        var query = description[prefix.Length..].Trim();
        if (query.Length > 0) initialContext["query"] = query;
    }

    private static bool HasStatus(JsonElement payload, string expected) =>
        payload.ValueKind == JsonValueKind.Object
        && payload.TryGetProperty("status", out var status)
        && status.ValueKind == JsonValueKind.String
        && string.Equals(status.GetString(), expected, StringComparison.OrdinalIgnoreCase);

    private static string? ReadMessage(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("message", out var message)
            && message.ValueKind == JsonValueKind.String ? message.GetString() : null;

    private static int ParsePriority(string? priority) => priority?.ToUpperInvariant() switch
    {
        "LOW" => 1,
        "MEDIUM" or "NORMAL" => 2,
        "HIGH" => 3,
        "CRITICAL" => 4,
        _ when int.TryParse(priority, out var value) => value,
        _ => 0
    };

    private static string FormatPriority(int priority) => priority switch
    {
        1 => "LOW",
        2 => "MEDIUM",
        3 => "HIGH",
        >= 4 => "CRITICAL",
        _ => "MEDIUM"
    };

    private static JsonElement? ParseConfiguration(string? configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration)) return null;
        try { return JsonDocument.Parse(configuration).RootElement.Clone(); }
        catch (JsonException) { return JsonSerializer.SerializeToElement(configuration); }
    }
}
