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
using LiBot.Application.Models.Authentication;
using LiBot.Api.Filters;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

/// <summary>Tạo và quản lý job; khởi chạy workflow robot và cung cấp trạng thái thực thi.</summary>
/// <remarks>Job trên runtime SIM giữ trạng thái thực thi tạm thời; job trên runtime REAL được lưu bền vững.</remarks>
[ApiController]
[Authorize]
[Route("api/jobs")]
[WrapBaseResponse]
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
    IPendingJobDispatcher? pendingJobs = null,
    IdleReturnCoordinator? idleReturn = null,
    IRobotSessionRegistry? sessions = null) : ControllerBase
{
    internal static readonly SemaphoreSlim StartGate = new(1, 1);

    // TODO (Phase 2): replace hardcoded default robot/map with dynamic selection per robot.
    private static readonly Guid DefaultRobotId = Guid.Parse("8D3CE411-B0C6-474C-ABE4-8E312E008F07");
    private static readonly Guid DefaultMapId = Guid.Parse("520FF4F7-A297-475A-86AD-06D2FA57B711");

    /// <summary>Lấy một trang job với thông tin tóm tắt.</summary>
    [HttpGet]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<ActionResult<JobListResponse>> GetAll(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? status = null,
        [FromQuery] Guid? robotId = null,
        [FromQuery] Guid? mapId = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue)
            return BadRequest(new { message = "page must be at least 1 and pageSize must be between 1 and 100." });

        var (jobs, totalCount) = await jobData.GetJobsPageAsync(
            page, pageSize, cancellationToken, status, robotId, mapId, search, fromUtc, toUtc);
        var items = new List<JobListItemResponse>(jobs.Count);
        foreach (var job in jobs)
        {
            var task = await jobData.GetTaskAsync(job.Id, tracking: false, cancellationToken);
            items.Add(new JobListItemResponse(job.Id, job.Name, job.Name,
                GetReportedJobStatus(job, task), FormatPriority(job.Priority), job.RobotId, job.MapId, job.CreatedAtUtc));
        }
        return Ok(new JobListResponse(items, page, pageSize, totalCount,
            (int)Math.Ceiling(totalCount / (double)pageSize)));
    }

    /// <summary>Lấy thông tin một job theo ID.</summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<ActionResult<JobResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(id, tracking: false, cancellationToken);
        if (job is null) return NotFound();
        var task = await jobData.GetTaskAsync(id, tracking: false, cancellationToken);
        var robot = await jobData.GetRobotNameAsync(job.RobotId, cancellationToken);
        return Ok(ToResponse(job, robot, job.RobotId,
            GetReportedJobStatus(job, task)));
    }

    /// <summary>Lấy các step của job cùng những event gắn với từng step.</summary>
    [HttpGet("{id:guid}/steps")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<ActionResult<JobStepsResponse>> GetJobSteps(Guid id, CancellationToken cancellationToken)
    {
        if (!await jobData.JobExistsAsync(id, cancellationToken)) return NotFound();
        var steps = await jobData.GetJobStepsWithEventsAsync(id, cancellationToken);
        return Ok(new JobStepsResponse(id, steps));
    }

    /// <summary>API hợp nhất lấy toàn bộ tiến độ Job + Steps + Input/Output/Events từ DB.</summary>
    [HttpGet("{id:guid}/progress")]
    [Authorize(Policy = AuthPolicies.MobileOrRobotOrLibrarian)]
    public async Task<IActionResult> GetProgress(Guid id, CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(id, tracking: false, cancellationToken);
        if (job is null) return NotFound();
        if (!IsMobileReaderAuthorizedForRobot(job.RobotId)) return Forbid();

        var task = await jobData.GetTaskAsync(id, tracking: false, cancellationToken);
        var workflow = await jobData.GetWorkflowAsync(job.WorkflowId, tracking: false, cancellationToken);
        var robotName = await jobData.GetRobotNameAsync(job.RobotId, cancellationToken);
        var steps = await jobData.GetJobStepsWithEventsAsync(id, cancellationToken);
        var execState = ParseExecutionState(task?.ExecutionState);

        var runningStep = steps.FirstOrDefault(s => string.Equals(s.Status, "Running", StringComparison.OrdinalIgnoreCase));
        int? currentStepSequence = runningStep?.Sequence;
        if (!currentStepSequence.HasValue
            && int.TryParse(ReadStateString(execState, "currentStep"), out var parsedSeq))
        {
            currentStepSequence = parsedSeq;
        }

        var stepDtos = steps.Select(s =>
        {
            JsonElement? inputParams = null;
            string? stepName = null;
            if (s.Configuration is { ValueKind: JsonValueKind.Object } cfg)
            {
                if (cfg.TryGetProperty("params", out var p)) inputParams = p.Clone();
                if (cfg.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) stepName = n.GetString();
            }
            var latestEvent = s.Events.LastOrDefault();
            JsonElement? latestOutput = null;
            string? stepError = null;
            if (latestEvent?.Data is { ValueKind: JsonValueKind.Object } evData)
            {
                if (evData.TryGetProperty("result", out var res) && res.ValueKind != JsonValueKind.Null)
                    latestOutput = res.Clone();
                else
                    latestOutput = evData.Clone();

                if (evData.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                    stepError = err.GetString();
            }

            return new
            {
                id = s.Id,
                sequence = s.Sequence,
                name = stepName ?? s.StepType,
                stepType = s.StepType,
                status = s.Status.ToUpperInvariant(),
                input = inputParams,
                latestOutput,
                error = stepError,
                events = s.Events
            };
        }).ToList();

        return Ok(new
        {
            id = job.Id,
            name = job.Name,
            workflowCode = workflow?.Code ?? workflow?.Type,
            status = GetReportedJobStatus(job, task),
            robotId = job.RobotId,
            robotName = robotName ?? "Robot",
            mapId = job.MapId,
            currentStepSequence,
            error = ReadStateString(execState, "error"),
            createdAtUtc = job.CreatedAtUtc,
            startedAtUtc = job.StartedAtUtc,
            completedAtUtc = job.CompletedAtUtc,
            steps = stepDtos
        });
    }

    /// <summary>Tạo job gắn với workflow được chọn.</summary>
    [HttpPost]
    [Authorize(Policy = AuthPolicies.MobileOrRobotOrLibrarian)]
    public async Task<ActionResult<JobResponse>> Create(JobRequest request, CancellationToken cancellationToken)
    {
        var robotId = request.RobotId is { } rid && rid != Guid.Empty ? rid : DefaultRobotId;
        var mapId = request.MapId is { } mid && mid != Guid.Empty ? mid : DefaultMapId;
        if (!IsMobileReaderAuthorizedForRobot(robotId)) return Forbid();
        if (request.ScopeContext is { } context && context.ValueKind != JsonValueKind.Object)
            return BadRequest(new { message = "scopeContext must be a JSON object." });
        if (!Guid.TryParse(request.WorkflowId, out var workflowId) || workflowId == Guid.Empty)
            return BadRequest("A valid workflowId is required.");
        var workflow = await jobData.GetWorkflowAsync(workflowId, tracking: false, cancellationToken);
        if (workflow is null) return NotFound("Workflow not found.");
        if (User.IsInRole(AuthRoles.Mobile)
            && !User.IsInRole(AuthRoles.Admin)
            && !User.IsInRole(AuthRoles.Librarian)
            && (workflow.Code ?? workflow.Type) is not ("SEARCH_AND_GUIDE_TO_BOOK" or "SEARCH_AND_GUIDE_TO_FACILITY"))
            return Forbid();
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
            BookTargetResolution? bookResolution = null;
            if (code == "SEARCH_AND_GUIDE_TO_BOOK")
            {
                var bookIdNode = contextNode["book_id"] ?? contextNode["bookId"];
                if (bookIdNode is JsonValue bv && Guid.TryParse(bv.ToString(), out var parsedBookId) && parsedBookId != Guid.Empty)
                {
                    bookResolution = await books.GetBookTargetResolutionAsync(parsedBookId, mapId, cancellationToken);
                    if (bookResolution is not null)
                    {
                        contextNode["book_title"] = bookResolution.BookTitle;
                        contextNode["shelf_name"] = bookResolution.ShelfName;
                        contextNode["level_number"] = bookResolution.LevelNumber;
                        if (contextNode["target"] is null)
                        {
                            contextNode["target"] = new JsonObject
                            {
                                ["x"] = bookResolution.Endpoint.X,
                                ["y"] = bookResolution.Endpoint.Y,
                                ["theta"] = bookResolution.Endpoint.Theta
                            };
                        }
                    }
                }
            }

            var documents = new List<RobotWorkflowTaskDocument>();
            foreach (var step in steps.OrderBy(item => item.Sequence))
            {
                if (step.Configuration is not { ValueKind: JsonValueKind.Object } config)
                    throw new InvalidOperationException($"Workflow step {step.Sequence} configuration must be a JSON object.");
                var updated = config;
                if (step.Sequence == 1 && code is "SEARCH_AND_GUIDE_TO_BOOK" or "SEARCH_AND_GUIDE_TO_FACILITY")
                {
                    var node = JsonNode.Parse(config.GetRawText())!.AsObject();
                    if (contextNode["target"] is null)
                    {
                        var resolved = await ResolveGuidanceEndpointAsync(
                            code,
                            JsonSerializer.SerializeToElement(contextNode),
                            cancellationToken);
                        if (resolved is null)
                            throw new InvalidOperationException("Sách hoặc điểm đến đã chọn chưa có vị trí hợp lệ trên bản đồ.");

                        contextNode["target"] = new JsonObject
                        {
                            ["x"] = resolved.Value.X,
                            ["y"] = resolved.Value.Y,
                            ["theta"] = resolved.Value.Theta
                        };
                    }
                    Parameters(node)["target"] = ReadTarget(contextNode["target"], "scopeContext.target");
                    updated = JsonSerializer.SerializeToElement(node);
                }
                else if (step.Sequence == 2 && code == "SEARCH_AND_GUIDE_TO_BOOK"
                    && step.Type.Equals("NOTIFY", StringComparison.OrdinalIgnoreCase)
                    && bookResolution is not null)
                {
                    var node = JsonNode.Parse(config.GetRawText())!.AsObject();
                    Parameters(node)["content"] = $"Đã đến {bookResolution.ShelfName}, ngăn {bookResolution.LevelNumber}, vị trí sách {bookResolution.BookTitle}.";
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
                    var targetMode = parameters["target_mode"]?.ToString()?.Trim().ToUpperInvariant();
                    var targetNode = parameters["target"];
                    var isRuntime = targetMode == "RUNTIME" ||
                        (string.IsNullOrEmpty(targetMode) && (
                            targetNode is null ||
                            targetNode is JsonValue val && string.Equals(val.ToString(), "${target}", StringComparison.OrdinalIgnoreCase) ||
                            IsZeroTarget(targetNode)));

                    if (isRuntime)
                    {
                        var suppliedTarget = (contextNode["targets"] as JsonObject)?[step.Sequence.ToString()];
                        if (suppliedTarget is JsonValue epVal && Guid.TryParse(epVal.ToString(), out var epId) && epId != Guid.Empty)
                        {
                            if (workflowData is null) throw new InvalidOperationException("Workflow data service is unavailable.");
                            var endpoints = await workflowData.GetPatrolEndpointsAsync([epId], cancellationToken);
                            var ep = endpoints.FirstOrDefault();
                            if (ep is null || !ep.IsActive || ep.MapId != mapId)
                                throw new InvalidOperationException($"Selected endpoint for step {step.Sequence} is invalid or does not belong to the selected map.");
                            parameters["endpoint_id"] = ep.Id.ToString("D");
                            parameters["target"] = new JsonObject { ["x"] = ep.X, ["y"] = ep.Y, ["theta"] = ep.Theta };
                        }
                        else
                        {
                            parameters["target"] = ReadTarget(suppliedTarget, $"scopeContext.targets.{step.Sequence}");
                        }
                        updated = JsonSerializer.SerializeToElement(node);
                    }
                    else
                    {
                        var fixedMapIdStr = parameters["map_id"]?.ToString();
                        if (!string.IsNullOrWhiteSpace(fixedMapIdStr) &&
                            (!Guid.TryParse(fixedMapIdStr, out var fixedMapId) || fixedMapId != mapId))
                        {
                            throw new InvalidOperationException($"Step {step.Sequence} ({step.Name}) is fixed to a different map and cannot run on the selected map.");
                        }
                        parameters["target"] = ReadTarget(targetNode, $"Step {step.Sequence} target");
                        updated = JsonSerializer.SerializeToElement(node);
                    }
                }
                var stepDocument = new RobotWorkflowStepDocument(step.Id, step.Sequence, step.Type, updated);
                documents.Add(new RobotWorkflowTaskDocument(step.Id, step.Sequence, step.Name, step.Description, [stepDocument]));
            }
            var document = new RobotWorkflowDocument(1, workflow.Id, workflow.Name, code, documents);
            var job = new Job(request.Name ?? workflow.Name, request.Description ?? workflow.Description,
                robotId, workflowId, priority: ParsePriority(request.Priority),
                mapId: request.MapId is { } explicitMapId && explicitMapId != Guid.Empty
                    ? explicitMapId
                    : sessions?.Get(robotId)?.ReportedActiveMapId);
            idleReturn?.CancelIdleReturn(robotId);
            await jobData.CreateJobAsync(job, document, contextNode.ToJsonString(), cancellationToken);
            var robotName = await jobData.GetRobotNameAsync(robotId, cancellationToken);
            return CreatedAtAction(nameof(GetById), new { id = job.Id }, ToResponse(job, robotName, robotId));
        }
        catch (Exception exception) when (exception is InvalidWorkflowDefinitionException or InvalidOperationException or ArgumentException or JsonException)
        {
            logger.LogWarning(exception, "Job creation failed for workflow {WorkflowId}.", workflowId);
            return BadRequest(new { message = exception.Message });
        }
    }

    private bool IsMobileReaderAuthorizedForRobot(Guid robotId)
    {
        if (!User.IsInRole(AuthRoles.Mobile)
            || User.IsInRole(AuthRoles.Admin)
            || User.IsInRole(AuthRoles.Librarian)
            || User.IsInRole(AuthRoles.Robot))
            return true;

        var claim = User.FindFirst("robot_id")?.Value;
        return Guid.TryParse(claim, out var mobileRobotId) && mobileRobotId == robotId;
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
        var endpointId = ReadId(context, "endpoint_id", "endpointId");
        var mapId = ReadMapId(context);
        if (endpointId.HasValue)
        {
            var book = await books.GetBookAsync(bookId.Value, cancellationToken);
            var selected = book?.BookItems.FirstOrDefault(item => item.Location?.Endpoint?.EndpointId == endpointId.Value);
            var selectedEndpoint = selected?.Location?.Endpoint;
            return selectedEndpoint is null ? null : (selectedEndpoint.X, selectedEndpoint.Y, selectedEndpoint.Theta);
        }

        var targetResolution = await books.GetBookTargetResolutionAsync(bookId.Value, mapId, cancellationToken);
        return targetResolution is null ? null : (targetResolution.Endpoint.X, targetResolution.Endpoint.Y, targetResolution.Endpoint.Theta);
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
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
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
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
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
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
        if (job is null) return NotFound();
        await jobData.DeleteJobAsync(job, cancellationToken);
        return NoContent();
    }

    /// <summary>Hủy job đang chạy và gửi lệnh hủy đến runtime robot.</summary>
    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = AuthPolicies.MobileOrRobotOrLibrarian)]
    public async Task<IActionResult> Cancel(Guid id, [FromQuery] bool force = false, CancellationToken cancellationToken = default)
    {
        var job = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
        if (job is null) return NotFound();
        if (!IsMobileReaderAuthorizedForRobot(job.RobotId)) return Forbid();
        var task = await jobData.GetTaskAsync(id, tracking: true, cancellationToken);

        if (job.Status == "Cancelled") return NoContent();
        if (job.Status is "Completed" or "Failed")
            return Conflict(new { message = "A completed or failed job cannot be cancelled." });

        if (job.Status == "Running" && task is not null && !force)
        {
            var state = ParseExecutionState(task.ExecutionState) ?? new JsonObject();
            if (!string.Equals(ReadStateString(state, "status"), "CANCEL_REQUESTED", StringComparison.OrdinalIgnoreCase))
            {
                var now = DateTimeOffset.UtcNow;
                state["jobId"] = id.ToString();
                state["status"] = "CANCEL_REQUESTED";
                state["cancelReason"] = "user";
                state["cancelMessage"] = null;
                state["cancelRequestedAt"] = now;
                state["updatedAt"] = now;
                task.UpdateExecutionState(state.ToJsonString());
                await jobData.SaveChangesAsync(cancellationToken);

                try
                {
                    using var _ = await robotCommands.SendAsync(
                        ResolveExecutionRuntimeId(job),
                        new { command = "cancel_workflow", job_id = id.ToString("D") },
                        cancellationToken,
                        TimeSpan.FromSeconds(3));
                }
                catch (Exception)
                {
                    // Robot may be offline or busy; JobTimeoutMonitor / force=true handles cleanup.
                }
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
            var failure = await FinalizeInventoryAsync(job, false, cancellationToken);
            if (failure is not null) return failure;
        }
        try { if (job.Status != "Cancelled") job.Cancel(); }
        catch (InvalidOperationException exception) { return Conflict(exception.Message); }
        if (task is not null)
            task.UpdateExecutionState(JsonSerializer.Serialize(new
            {
                jobId = id,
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
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> ResetStuckJobs(CancellationToken cancellationToken = default)
    {
        var stuckJobs = await jobData.GetNonTerminalJobsAsync(cancellationToken);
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
                    status = "CANCELLED",
                    updatedAt = now
                }));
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
                status = "CANCELLED",
                updatedAt = now
            }, cancellationToken);
        }

        var runtimeId = RobotRuntimeIds.Default;
        var robotReset = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        runtimes.Disarm(runtimeId);
        try
        {
            using var wfResp = await robotCommands.SendAsync(runtimeId, new { command = "cancel_all_workflows" }, cancellationToken);
            using var navResp = await robotCommands.SendAsync(runtimeId, new { command = "cancel_navigation" }, cancellationToken);
            robotReset[runtimeId] = HasStatus(wfResp.RootElement, "accepted") ? "reset" : "acknowledged";
        }
        catch (RobotCommandException ex)
        {
            logger.LogInformation(ex, "Robot '{RuntimeId}' did not respond during reset; DB and runtime locks were cleared.", runtimeId);
            robotReset[runtimeId] = "offline_or_skipped";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            robotReset[runtimeId] = "timeout_skipped";
        }

        return Ok(new
        {
            cancelledCount = cancelledJobIds.Count,
            cancelledJobIds,
            robotReset
        });
    }

    /// <summary>Chạy workflow của job trên robot.</summary>
    [HttpPost("{id:guid}/start")]
    [Authorize(Policy = AuthPolicies.MobileOrRobotOrLibrarian)]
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
        if (!IsMobileReaderAuthorizedForRobot(job.RobotId)) return Forbid();
        if (job.WorkflowId == Guid.Empty) return Conflict("Job has no workflow.");
        if (job.Status is "Failed" or "Cancelled")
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
        var runtimeId = ResolveExecutionRuntimeId(job);
        var isDynamicSessionRobot = job.RobotId != Guid.Empty && job.RobotId != DefaultRobotId && sessions is not null;
        var dynamicSession = isDynamicSessionRobot ? sessions!.Get(job.RobotId) : null;

        if (job.Status == "Running" || job.Status == "Completed")
            return Conflict("Only queued, failed, or cancelled jobs can start.");
        if (jobTask?.IsDispatched == true && !isRetry)
            return Conflict("Job has already been dispatched.");

        if (job.RobotId != Guid.Empty)
        {
            var busyJob = await jobData.GetActiveJobForRobotAsync(job.RobotId, id, cancellationToken);
            if (busyJob is not null)
                return Conflict(new { message = $"Robot đang bận thực hiện nhiệm vụ '{busyJob.Name}'." });
        }

        if (isDynamicSessionRobot)
        {
            if (dynamicSession is null || !string.Equals(dynamicSession.ConnectionState, "ONLINE", StringComparison.OrdinalIgnoreCase))
                return Conflict(new { message = "Robot is offline or has not sent live telemetry yet." });
            if (!string.Equals(dynamicSession.LocalizationState, "LOCALIZED", StringComparison.OrdinalIgnoreCase))
                return Conflict(new { message = "Robot must be LOCALIZED on the active map before starting a job." });
        }
        else
        {
            if (runtimes.Get(runtimeId) is null)
                return BadRequest(new { message = $"Robot runtime '{runtimeId}' is not configured." });

            var preflightError = runtimes.ValidateGuidanceStart(runtimeId, request?.ArmLeaseId);
            if (preflightError is not null) return Conflict(new { message = preflightError });
        }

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
                var activeMap = isDynamicSessionRobot
                    ? dynamicSession?.ReportedActiveMapId?.ToString("D")
                    : runtimes.Get(runtimeId)?.Telemetry?.ActiveMapId;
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

        JsonElement preflightResponse;
        try
        {
            using var response = await robotCommands.SendAsync(runtimeId, new
            {
                command = "preflight_workflow",
                require_hardware = true,
                require_robot_ui = RequiresRobotUi(document.Steps)
            }, cancellationToken);
            preflightResponse = response.RootElement.Clone();
        }
        catch (RobotCommandException exception)
        {
            logger.LogWarning(exception, "Workflow preflight failed for job {JobId}.", id);
            return Conflict(new { message = exception.Message });
        }
        if (!HasStatus(preflightResponse, "ok"))
        {
            if (string.Equals(document.Type, SystemWorkflowCodes.LibraryPatrol, StringComparison.OrdinalIgnoreCase)
                && workflowData is not null)
                await workflowData.SavePatrolReportAsync(id, new PatrolReportWriteData(PatrolReportStatus.Fail,
                    JsonSerializer.Serialize(new { status = "FAILED", job_id = id, images = Array.Empty<object>() })), cancellationToken);
            return Conflict(new { message = ReadMessage(preflightResponse) ?? "Robot preflight failed." });
        }

        if (string.Equals(document.Type, "BOOKSHELF_INVENTORY", StringComparison.OrdinalIgnoreCase))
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
            status = "ACCEPTED",
            currentStep = (string?)null,
            currentStepType = (string?)null,
            expectedEventType = (string?)null,
            allowedValues = Array.Empty<string>(),
            updatedAt = DateTime.UtcNow
        };

        var isPatrol = string.Equals(document.Type, SystemWorkflowCodes.LibraryPatrol,
            StringComparison.OrdinalIgnoreCase);
        if (isPatrol)
        {
            if (workflowData is null)
                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    new { message = "Patrol report service is unavailable." });

            // Open the report before the workflow reaches the robot, so every endpoint
            // capture can be appended to this one report while the patrol is running.
            await workflowData.SavePatrolReportAsync(id, new PatrolReportWriteData(
                PatrolReportStatus.Process,
                JsonSerializer.Serialize(new
                {
                    status = "IN_PROGRESS",
                    job_id = id,
                    images = Array.Empty<object>()
                })), cancellationToken);
        }

        try
        {
            if (isRetry)
            {
                job.Retry();
                await jobData.PrepareJobForRetryAsync(id, cancellationToken);
            }
            job.Start();
            jobTask.Start();
            jobTask.MarkDispatched();
            jobTask.UpdateExecutionState(JsonSerializer.Serialize(acceptedState));
            await jobData.SaveChangesAsync(cancellationToken);
        }
        catch (InvalidOperationException exception)
        {
            return Conflict(exception.Message);
        }

        try
        {
            var robotRequest = new {
                command = "start_workflow",
                job_id = id.ToString(),
                backend_base_url = backendBaseUrl,
                steps = document.Steps
            };
            using var response = await robotCommands.SendAsync(runtimeId, robotRequest, cancellationToken);
            var payload = response.RootElement.Clone();
            if (!HasStatus(payload, "accepted"))
            {
                var failedState = new
                {
                    jobId = id, status = "FAILED",
                    error = ReadMessage(payload), updatedAt = DateTime.UtcNow
                };
                if (UsesLocalInventoryScope(document))
                {
                    var failure = await FinalizeInventoryAsync(job, false, cancellationToken);
                    if (failure is not null) return failure;
                }
                job.Fail();
                jobTask.UpdateExecutionState(JsonSerializer.Serialize(failedState));
                await jobData.SetJobTaskStatusesAsync(id, "Failed", cancellationToken);
                await jobData.SaveChangesAsync(cancellationToken);
                return Conflict(new { message = ReadMessage(payload) ?? "Robot rejected the workflow." });
            }
            return Accepted(new { jobId = id, status = "ACCEPTED" });
        }
        catch (RobotCommandException exception)
        {
            var failedState = new
            {
                jobId = id, status = "FAILED",
                error = exception.Message, updatedAt = DateTime.UtcNow
            };
            if (UsesLocalInventoryScope(document))
            {
                var failure = await FinalizeInventoryAsync(job, false, cancellationToken);
                if (failure is not null) return failure;
            }
            job.Fail();
            jobTask.UpdateExecutionState(JsonSerializer.Serialize(failedState));
            await jobData.SetJobTaskStatusesAsync(id, "Failed", cancellationToken);
            await jobData.SaveChangesAsync(cancellationToken);
            return Conflict(new { message = exception.Message });
        }
    }

    /// <summary>Lấy trạng thái lần chạy hiện tại, ví dụ QUEUED, RUNNING, WAITING hoặc SUCCEEDED.</summary>
    [HttpGet("{id:guid}/execution")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<IActionResult> GetExecution(Guid id, CancellationToken cancellationToken)
    {
        var task = await jobData.GetTaskAsync(id, tracking: false, cancellationToken);
        if (task is null)
        {
            var exists = await jobData.JobExistsAsync(id, cancellationToken);
            return exists
                ? Ok(new { jobId = id, status = "QUEUED" })
                : NotFound();
        }
        if (string.IsNullOrWhiteSpace(task.ExecutionState))
            return Ok(new { jobId = id, status = "QUEUED" });
        try
        {
            using var document = JsonDocument.Parse(task.ExecutionState);
            return Ok(document.RootElement.Clone());
        }
        catch (JsonException)
        {
            return Ok(new { jobId = id, status = "UNKNOWN" });
        }
    }

    /// <summary>Lấy lịch sử cập nhật step của lần chạy job.</summary>
    [HttpGet("{id:guid}/execution/events")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<IActionResult> GetExecutionEvents(Guid id, CancellationToken cancellationToken)
    {
        var task = await jobData.GetTaskAsync(id, tracking: false, cancellationToken);
        if (task is null)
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
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    [SkipBaseResponse]
    public async Task<IActionResult> SubmitExecutionEvent(
        Guid id,
        JobExecutionEventRequest request,
        CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(id, tracking: false, cancellationToken);
        var task = await jobData.GetTaskAsync(id, tracking: true, cancellationToken);
        if (string.IsNullOrWhiteSpace(request.EventType)) return BadRequest(new { message = "eventType is required." });
        if (task is null || job is null) return NotFound();
        if (!task.IsDispatched) return Conflict("Job has not started.");
        try
        {
            using var response = await robotCommands.SendAsync(ResolveExecutionRuntimeId(job), new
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
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    [SkipBaseResponse]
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

        var task = await jobData.GetTaskAsync(id, tracking: true, cancellationToken);
        if (task is null)
        {
            var legacyJob = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
            if (legacyJob is null) return NotFound();
            if (legacyJob.Status == "Pending") legacyJob.Start();
            task = await jobData.CreateMissingJobTaskAsync(
                id, legacyJob.WorkflowId, cancellationToken);
            task.Start();
            task.MarkDispatched();
            await jobData.SaveChangesAsync(cancellationToken);
        }
        var job = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
        if (job is null) return NotFound();
        if (job.Status is "Completed" or "Failed" or "Cancelled")
            return Accepted(new { jobId = id, status = job.Status.ToUpperInvariant() });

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

            if (job.Status is not ("Completed" or "Failed" or "Cancelled"))
            {
                if (terminalStatus == "CANCELLED") job.Cancel();
                else if (terminalStatus == "COMPLETED") job.Complete();
                else job.Fail();
            }
            try { task.Complete(); } catch (InvalidOperationException) { }
            if (!charging && terminalStatus == "COMPLETED")
            {
                var session = sessions?.Get(job.RobotId);
                var mapIdForReturn = job.MapId ?? session?.ReportedActiveMapId;
                if (mapIdForReturn is Guid returnMapId && returnMapId != Guid.Empty)
                {
                    var idleSec = session?.EffectiveParams?.IdleReturnParkSec ?? 20;
                    idleReturn?.ScheduleIdleReturn(job.RobotId, returnMapId, idleSec);
                }
            }

            var terminalState = new
            {
                jobId = id,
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
            if (terminalStatus == "COMPLETED") QueueNextJob(job, ResolveExecutionRuntimeId(job));
            await hub.Clients.All.SendAsync("JobStatusChanged", new { jobId = id, status = terminalStatus }, cancellationToken);
            await hub.Clients.All.SendAsync("JobStepChanged", terminalState, cancellationToken);
            return Accepted(terminalState);
        }

        var state = new
        {
            jobId = id,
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
            if (request.Status.Equals("RUNNING", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(request.StepId))
            {
                await jobData.MarkWorkflowStepRunningAsync(id, request.StepId, JsonSerializer.Serialize(state), cancellationToken);
            }
            await jobData.SaveChangesAsync(cancellationToken);
        }
        await PublishLibrarianWorkflowNotificationAsync(id, request, stepResult, cancellationToken);
        await hub.Clients.All.SendAsync("JobStepChanged", state, cancellationToken);
        return Accepted(state);
    }

    /// <summary>Nhận callback kết thúc workflow và cập nhật trạng thái job.</summary>
    [HttpPost("{id:guid}/execution/completed")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    [SkipBaseResponse]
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

        var job = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
        if (job is null) return NotFound();
        var task = await jobData.GetTaskAsync(id, tracking: true, cancellationToken);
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
                ["status"] = job.Status.ToUpperInvariant()
            });
        }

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
            var failure = await FinalizeInventoryAsync(job, terminalStatus is "SUCCEEDED" or "COMPLETED", cancellationToken);
            if (failure is not null)
            {
                if (terminalStatus is "SUCCEEDED" or "COMPLETED")
                {
                    await FinalizeInventoryAsync(job, false, cancellationToken);
                    terminalStatus = "FAILED";
                    terminalError = "Chưa có đầy đủ kết quả kiểm kê sách cho các kệ đã chọn.";
                    var verifyStep = workflowDocument.Tasks
                        .SelectMany(t => t.Steps)
                        .LastOrDefault(s => !string.Equals(s.Type, "END", StringComparison.OrdinalIgnoreCase));
                    if (verifyStep is not null)
                    {
                        await jobData.RecordWorkflowStepResultAsync(
                            id,
                            verifyStep.Sequence.ToString(),
                            "STEP_FAILED",
                            JsonSerializer.Serialize(new { error = terminalError }),
                            cancellationToken);
                    }
                }
                else
                {
                    return failure;
                }
            }
        }
        if (terminalStatus == "CANCELLED") job.Cancel();
        else if (terminalStatus is "SUCCEEDED" or "COMPLETED") job.Complete();
        else job.Fail();
        try { task.Complete(); } catch (InvalidOperationException) { }
        var state = existingState ?? new JsonObject();
        state["jobId"] = id.ToString();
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
        if (terminalStatus is "SUCCEEDED" or "COMPLETED")
        {
            QueueNextJob(job, ResolveExecutionRuntimeId(job));
            var charging = await IsChargingWorkflowAsync(job, cancellationToken);
            if (!charging)
            {
                var session = sessions?.Get(job.RobotId);
                var mapIdForReturn = job.MapId ?? session?.ReportedActiveMapId;
                if (mapIdForReturn is Guid returnMapId && returnMapId != Guid.Empty)
                {
                    var idleSec = session?.EffectiveParams?.IdleReturnParkSec ?? 20;
                    idleReturn?.ScheduleIdleReturn(job.RobotId, returnMapId, idleSec);
                }
            }
        }
        await hub.Clients.All.SendAsync("JobStatusChanged", new { jobId = id, status = terminalStatus }, cancellationToken);
        await hub.Clients.All.SendAsync("JobStepChanged", state, cancellationToken);
        return Accepted(state);
    }

    private async Task<IActionResult?> FinalizeInventoryAsync(Job job, bool requireComplete,
        CancellationToken cancellationToken)
    {
        try
        {
            if (inventoryWorkflow is null) throw new InvalidOperationException("Inventory service is unavailable.");
            using var scope = JsonDocument.Parse(job.ScopeContext);
            await inventoryWorkflow.FinalizeAsync(job.Id, scope.RootElement, requireComplete, cancellationToken);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Inventory report finalization failed for job {JobId}.", job.Id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Inventory report finalization failed; retry the completion callback.", detail = exception.Message });
        }
    }

    /// <summary>Đánh dấu job hoàn thành thủ công.</summary>
    [HttpPost("{id:guid}/complete")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    [SkipBaseResponse]
    public async Task<IActionResult> Complete(Guid id, CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(id, tracking: true, cancellationToken);
        if (job is null) return NotFound();
        job.Complete();
        var workflow = await jobData.GetWorkflowAsync(job.WorkflowId, tracking: false, cancellationToken);
        if (string.Equals(workflow?.Code, SystemWorkflowCodes.LibraryPatrol, StringComparison.OrdinalIgnoreCase))
            await jobData.SetJobTaskStatusesAsync(id, "Completed", cancellationToken);
        await jobData.SaveChangesAsync(cancellationToken);
        QueueNextJob(job, ResolveExecutionRuntimeId(job));
        await hub.Clients.All.SendAsync("JobStatusChanged", new { jobId = id, status = "COMPLETED" }, cancellationToken);
        return NoContent();
    }

    private string ResolveExecutionRuntimeId(Job job) =>
        job.RobotId != Guid.Empty && job.RobotId != DefaultRobotId
            ? job.RobotId.ToString("D")
            : RobotRuntimeIds.Default;

    private void QueueNextJob(Job job, string runtimeId) =>
        pendingJobs?.RequestDispatch(job.RobotId, runtimeId,
            Request?.Host.HasValue == true ? $"{Request.Scheme}://{Request.Host.Value}" : string.Empty);

    private async Task<bool> IsChargingWorkflowAsync(Job job, CancellationToken cancellationToken)
    {
        var workflow = await jobData.GetWorkflowAsync(job.WorkflowId, tracking: false, cancellationToken);
        return string.Equals(workflow?.Code, SystemWorkflowCodes.RobotReturnAndCharging, StringComparison.OrdinalIgnoreCase);
    }

    private Task<bool> HasCompletedChargingWorkflowAsync(Guid jobId, CancellationToken cancellationToken) =>
        jobData.HasCompletedChargingWorkflowAsync(jobId, cancellationToken);

    private static JobResponse ToResponse(Job job, string? robotName, Guid? robotId,
        string? statusOverride = null) =>
        new(job.Id, job.WorkflowId, job.Name, job.Description,
            statusOverride ?? FormatJobStatus(job.Status), FormatPriority(job.Priority),
            job.CreatedAtUtc, job.StartedAtUtc, job.CompletedAtUtc, robotId, robotName,
            ParseExecutionState(job.ScopeContext) is { } scope
                ? JsonSerializer.SerializeToElement(scope) : null);

    private static string FormatJobStatus(string status) =>
        status == "Pending" ? "QUEUED" : status.ToUpperInvariant();

    private async Task PublishLibrarianWorkflowNotificationAsync(
        Guid jobId,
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

    private static string GetReportedJobStatus(Job job, JobTask? task)
    {
        if (job.Status == "Running"
            && string.Equals(ReadExecutionStateString(task?.ExecutionState, "status"), "CANCEL_REQUESTED", StringComparison.OrdinalIgnoreCase))
            return "CANCELLING";

        return job.Status switch
        {
            "Pending" => "PENDING",
            "Running" => "RUNNING",
            "Completed" => "COMPLETED",
            "Failed" => "FAILED",
            "Cancelled" => "CANCELLED",
            _ => job.Status.ToUpperInvariant()
        };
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

    private async Task<Dictionary<string, object?>> ReadInitialContextAsync(Guid jobId, CancellationToken cancellationToken)
    {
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
