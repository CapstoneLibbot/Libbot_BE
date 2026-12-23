using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LiBot.Api.Services;
using LiBot.Application.Common;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Workflow;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace LiBot.Api.VoiceTools;

/// <summary>Allow-listed MCP voice tools available to the LiBot Voice Agent.</summary>
[McpServerToolType]
public sealed class LiBotVoiceTools(
    LiBotDbContext db,
    IRobotSessionRegistry sessions,
    IBookGuidanceRepository books,
    IJobDataRepository jobData,
    RobotWorkflowDispatcher workflowDispatcher,
    IOptions<VoiceToolsOptions> options)
{
    private const int ResultLimit = 3;
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(5);

    [McpServerTool(Name = "search_books", UseStructuredContent = true)]
    [Description("Tìm đầu sách theo tên sách trong toàn thư viện (trả về 1 kết quả phù hợp nhất), trả kèm tác giả, vị trí tầng/kệ/ngăn, tọa độ bản đồ và trạng thái dẫn đường.")]
    public async Task<VoiceBookSearchResult> SearchBooksAsync(
        [Description("Tên sách cần tìm.")] string? query = null,
        [Description("ID của robot đang gắn màn hình Mobile.")] Guid? robotId = null)
    {
        if (!TryNormalizeQuery(query, out var normalizedQuery))
            return VoiceBookSearchResult.InvalidInput();

        try
        {
            using var timeout = new CancellationTokenSource(ToolTimeout);
            var ct = timeout.Token;
            var robotState = await ResolveRobotStateAsync(robotId, ct);

            var normalizedSearch = SearchTextNormalizer.Normalize(normalizedQuery);
            var allBooks = await db.Books.AsNoTracking()
                .OrderBy(b => b.Title)
                .Select(b => new { b.Id, b.Title, b.Author })
                .ToListAsync(ct);

            var filteredBooks = allBooks
                .Where(b =>
                    SearchTextNormalizer.Normalize(b.Title).Contains(normalizedSearch, StringComparison.Ordinal) ||
                    SearchTextNormalizer.Normalize(b.Author).Contains(normalizedSearch, StringComparison.Ordinal))
                .ToList();
            var totalMatches = filteredBooks.Count;
            var matchedBookIds = filteredBooks.Select(b => b.Id).ToList();
            var locations = matchedBookIds.Count == 0
                ? []
                : await (
                    from copy in db.BookItems.AsNoTracking()
                    where matchedBookIds.Contains(copy.BookId) && copy.Status == BookItemStatus.Available
                    join level in db.ShelfLevels.AsNoTracking() on copy.CurrentShelfLevelId equals level.Id into levels
                    from level in levels.DefaultIfEmpty()
                    join shelf in db.Shelves.AsNoTracking() on level.ShelfId equals shelf.Id into shelves
                    from shelf in shelves.DefaultIfEmpty()
                    join aisle in db.Aisles.AsNoTracking() on shelf.AisleId equals aisle.Id into aisles
                    from aisle in aisles.DefaultIfEmpty()
                    join floor in db.Floors.AsNoTracking() on aisle.FloorId equals floor.Id into floors
                    from floor in floors.DefaultIfEmpty()
                    join anchor in db.ShelfAnchors.AsNoTracking() on shelf.Id equals anchor.ShelfId into anchors
                    from anchor in anchors.DefaultIfEmpty()
                    join ep in db.Endpoints.AsNoTracking().Where(e => e.IsActive)
                        on anchor.StartEndpointId equals ep.Id into endpoints
                    from ep in endpoints.DefaultIfEmpty()
                    select new
                    {
                        copy.BookId,
                        FloorId = floor != null ? (Guid?)floor.Id : null,
                        FloorName = floor != null ? floor.Name : null,
                        ShelfName = shelf != null ? shelf.Name : null,
                        LevelNumber = level != null ? (int?)level.LevelNumber : null,
                        EndpointId = ep != null ? (Guid?)ep.Id : null,
                        EndpointMapId = ep != null ? (Guid?)ep.MapId : null,
                        TargetX = ep != null ? (double?)ep.PositionX : null,
                        TargetY = ep != null ? (double?)ep.PositionY : null,
                        TargetTheta = ep != null ? (double?)ep.Theta : null,
                    })
                    .ToListAsync(ct);

            var byBook = locations.GroupBy(l => l.BookId).ToDictionary(g => g.Key, g => g.ToList());
            var items = filteredBooks.Select(b =>
            {
                byBook.TryGetValue(b.Id, out var locs);
                locs ??= [];
                var onActiveMap = robotState.ActiveMapId.HasValue
                    ? locs.FirstOrDefault(l => l.EndpointMapId == robotState.ActiveMapId.Value)
                    : null;
                var onCurrentFloor = robotState.ActiveFloorId.HasValue
                    ? locs.FirstOrDefault(l => l.FloorId == robotState.ActiveFloorId.Value)
                    : null;
                var chosen = onActiveMap ?? onCurrentFloor ?? locs.FirstOrDefault();

                string guidanceStatus;
                int priority;
                if (locs.Count == 0)
                {
                    guidanceStatus = "OUT_OF_STOCK";
                    priority = 4;
                }
                else if (onActiveMap is not null)
                {
                    guidanceStatus = robotState.ReadyForNavigation ? "CAN_GUIDE" : "ROBOT_UNAVAILABLE";
                    priority = robotState.ReadyForNavigation ? 0 : 1;
                }
                else if (onCurrentFloor is not null)
                {
                    guidanceStatus = onCurrentFloor.EndpointMapId.HasValue ? "DIFFERENT_MAP" : "SHELF_NOT_MAPPED";
                    priority = 2;
                }
                else
                {
                    guidanceStatus = "DIFFERENT_FLOOR";
                    priority = 3;
                }

                return new
                {
                    Priority = priority,
                    ExactMatch = string.Equals(SearchTextNormalizer.Normalize(b.Title), normalizedSearch, StringComparison.Ordinal) ? 0 : 1,
                    Item = new VoiceBookSearchItem(
                        b.Id,
                        b.Title,
                        b.Author,
                        chosen?.FloorName,
                        chosen?.ShelfName,
                        chosen?.LevelNumber,
                        guidanceStatus,
                        guidanceStatus == "CAN_GUIDE",
                        chosen?.EndpointMapId,
                        chosen?.EndpointId,
                        chosen?.TargetX,
                        chosen?.TargetY,
                        chosen?.TargetTheta),
                };
            })
            .OrderBy(x => x.Priority)
            .ThenBy(x => x.ExactMatch)
            .ThenBy(x => x.Item.Title)
            .Take(1)
            .Select(x => x.Item)
            .ToList();

            return new VoiceBookSearchResult(string.Empty, totalMatches, items);
        }
        catch (OperationCanceledException)
        {
            return VoiceBookSearchResult.Timeout();
        }
    }

    [McpServerTool(Name = "search_locations", UseStructuredContent = true)]
    [Description("Tìm địa điểm/khu vực trong thư viện theo tên Endpoint (tối đa 3 kết quả), trả kèm tầng và trạng thái dẫn đường.")]
    public async Task<VoiceLocationSearchResult> SearchLocationsAsync(
        [Description("Tên địa điểm cần tìm.")] string? query = null,
        [Description("ID của robot đang gắn màn hình Mobile.")] Guid? robotId = null)
    {
        if (!TryNormalizeQuery(query, out var normalizedQuery))
            return VoiceLocationSearchResult.InvalidInput();

        try
        {
            using var timeout = new CancellationTokenSource(ToolTimeout);
            var ct = timeout.Token;
            var robotState = await ResolveRobotStateAsync(robotId, ct);

            var normalizedSearch = SearchTextNormalizer.Normalize(normalizedQuery);
            var allLocations = await (
                from ep in db.Endpoints.AsNoTracking()
                join map in db.Maps.AsNoTracking() on ep.MapId equals map.Id
                join floor in db.Floors.AsNoTracking() on map.FloorId equals floor.Id
                where ep.IsActive
                    && ep.EndpointType == "WAYPOINT"
                    && map.Status == MapStatus.READY
                select new
                {
                    ep.Id,
                    ep.Name,
                    ep.PositionX,
                    ep.PositionY,
                    ep.Theta,
                    MapId = map.Id,
                    FloorId = floor.Id,
                    FloorName = floor.Name
                })
                .ToListAsync(ct);

            var matchedLocations = allLocations
                .Where(x => SearchTextNormalizer.Normalize(x.Name).Contains(normalizedSearch, StringComparison.Ordinal))
                .ToList();
            var totalMatches = matchedLocations.Count;
            var rows = matchedLocations
                .OrderByDescending(x => robotState.ActiveMapId.HasValue && x.MapId == robotState.ActiveMapId.Value)
                .ThenByDescending(x => robotState.ActiveFloorId.HasValue && x.FloorId == robotState.ActiveFloorId.Value)
                .ThenBy(x => x.Name)
                .Take(ResultLimit)
                .ToList();

            var items = rows.Select(r =>
            {
                var sameMap = robotState.ActiveMapId.HasValue && r.MapId == robotState.ActiveMapId.Value;
                var sameFloor = robotState.ActiveFloorId.HasValue && r.FloorId == robotState.ActiveFloorId.Value;
                var guidanceStatus = sameMap
                    ? (robotState.ReadyForNavigation ? "CAN_GUIDE" : "ROBOT_UNAVAILABLE")
                    : sameFloor
                        ? "DIFFERENT_MAP"
                        : "DIFFERENT_FLOOR";
                return new VoiceLocationSearchItem(
                    r.Id,
                    r.Name,
                    r.FloorName,
                    guidanceStatus,
                    guidanceStatus == "CAN_GUIDE",
                    r.MapId,
                    r.PositionX,
                    r.PositionY,
                    r.Theta);
            }).ToList();

            return new VoiceLocationSearchResult(string.Empty, totalMatches, items);
        }
        catch (OperationCanceledException)
        {
            return VoiceLocationSearchResult.Timeout();
        }
    }

    [McpServerTool(Name = "start_book_guidance", UseStructuredContent = true)]
    [Description("Tạo và chạy Job dẫn đường tới đầu sách đã chọn. Chỉ gọi khi độc giả đã xác nhận muốn dẫn đường.")]
    public async Task<VoiceBookGuidanceResult> StartBookGuidanceAsync(
        [Description("ID của đầu sách từ search_books.")] Guid bookId,
        [Description("ID của robot đang gắn màn hình Mobile.")] Guid? robotId = null,
        [Description("Câu tìm kiếm ban đầu.")] string? query = null)
    {
        try
        {
            using var timeout = new CancellationTokenSource(ToolTimeout);
            var ct = timeout.Token;
            var robotState = await ResolveRobotStateAsync(robotId, ct);
            if (!robotState.ReadyForNavigation || robotState.RobotId == Guid.Empty || robotState.ActiveMapId is not Guid mapId)
                return VoiceBookGuidanceResult.Unavailable();

            var robotPose = sessions.Get(robotState.RobotId)?.LatestTelemetry?.Pose;
            var resolution = await books.GetBookTargetResolutionAsync(
                bookId, mapId, ct, robotPose?.X, robotPose?.Y);
            if (resolution is null)
                return VoiceBookGuidanceResult.NotAvailable();

            var workflow = await db.Workflows.AsNoTracking()
                .FirstOrDefaultAsync(w => w.Status == WorkflowStatus.Active && w.Code == "SEARCH_AND_GUIDE_TO_BOOK", ct);
            if (workflow is null)
                return VoiceBookGuidanceResult.Unavailable();

            var busyJob = await jobData.GetActiveJobForRobotAsync(robotState.RobotId, Guid.Empty, ct);
            if (busyJob is not null)
                return VoiceBookGuidanceResult.Unavailable();

            var locationDetail = string.Join(", ", new[]
            {
                resolution.ShelfName,
                resolution.LevelNumber is int lvl ? $"ngăn {lvl}" : null
            }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var notifyText = string.IsNullOrEmpty(locationDetail)
                ? $"Đã đến vị trí sách {resolution.BookTitle}."
                : $"Đã đến vị trí sách {resolution.BookTitle}, sách nằm ở {locationDetail}.";
            var scopeContext = new JsonObject
            {
                ["map_id"] = mapId.ToString("D"),
                ["book_id"] = bookId.ToString("D"),
                ["book_title"] = resolution.BookTitle,
                ["shelf_name"] = resolution.ShelfName,
                ["level_number"] = resolution.LevelNumber,
                ["target"] = new JsonObject
                {
                    ["x"] = resolution.Endpoint.X,
                    ["y"] = resolution.Endpoint.Y,
                    ["theta"] = resolution.Endpoint.Theta,
                },
            };

            var dispatched = await CreateAndDispatchGuidanceJobAsync(
                robotState.RobotId,
                mapId,
                workflow,
                $"Hướng dẫn tới sách: {resolution.BookTitle}",
                query,
                scopeContext,
                new GuidanceTargetEndpoint(
                    resolution.Endpoint.EndpointId,
                    resolution.Endpoint.Name,
                    resolution.Endpoint.X,
                    resolution.Endpoint.Y,
                    resolution.Endpoint.Theta),
                notifyText,
                ct);

            return dispatched.Accepted
                ? VoiceBookGuidanceResult.Started(resolution.BookTitle, dispatched.JobId, robotState.RobotId, resolution.Endpoint.EndpointId)
                : VoiceBookGuidanceResult.Failed(resolution.BookTitle, dispatched.JobId, robotState.RobotId, resolution.Endpoint.EndpointId);
        }
        catch (OperationCanceledException)
        {
            return VoiceBookGuidanceResult.Unavailable();
        }
    }

    [McpServerTool(Name = "start_location_guidance", UseStructuredContent = true)]
    [Description("Tạo và chạy Job dẫn đường tới địa điểm đã chọn. Chỉ gọi khi độc giả đã xác nhận muốn dẫn đường.")]
    public async Task<VoiceLocationGuidanceResult> StartLocationGuidanceAsync(
        [Description("ID Endpoint từ search_locations.")] Guid endpointId,
        [Description("ID của robot đang gắn màn hình Mobile.")] Guid? robotId = null,
        [Description("Câu tìm kiếm ban đầu.")] string? query = null)
    {
        try
        {
            using var timeout = new CancellationTokenSource(ToolTimeout);
            var ct = timeout.Token;
            var robotState = await ResolveRobotStateAsync(robotId, ct);
            if (!robotState.ReadyForNavigation || robotState.RobotId == Guid.Empty || robotState.ActiveMapId is not Guid mapId)
                return VoiceLocationGuidanceResult.Unavailable();

            var endpoint = await db.Endpoints.AsNoTracking()
                .FirstOrDefaultAsync(ep => ep.Id == endpointId && ep.IsActive && ep.MapId == mapId, ct);
            if (endpoint is null)
                return VoiceLocationGuidanceResult.NotFound();

            var workflow = await db.Workflows.AsNoTracking()
                .FirstOrDefaultAsync(w => w.Status == WorkflowStatus.Active && w.Code == "SEARCH_AND_GUIDE_TO_FACILITY", ct);
            if (workflow is null)
                return VoiceLocationGuidanceResult.Unavailable();

            var busyJob = await jobData.GetActiveJobForRobotAsync(robotState.RobotId, Guid.Empty, ct);
            if (busyJob is not null)
                return VoiceLocationGuidanceResult.Unavailable();

            var notifyText = $"Đã đến {endpoint.Name}.";
            var scopeContext = new JsonObject
            {
                ["map_id"] = mapId.ToString("D"),
                ["facility_id"] = endpoint.Id.ToString("D"),
                ["endpoint_id"] = endpoint.Id.ToString("D"),
                ["target"] = new JsonObject
                {
                    ["x"] = endpoint.PositionX,
                    ["y"] = endpoint.PositionY,
                    ["theta"] = endpoint.Theta,
                },
            };

            var dispatched = await CreateAndDispatchGuidanceJobAsync(
                robotState.RobotId,
                mapId,
                workflow,
                $"Hướng dẫn tới: {endpoint.Name}",
                query,
                scopeContext,
                new GuidanceTargetEndpoint(
                    endpoint.Id,
                    endpoint.Name,
                    endpoint.PositionX,
                    endpoint.PositionY,
                    endpoint.Theta),
                notifyText,
                ct);

            return dispatched.Accepted
                ? VoiceLocationGuidanceResult.Started(endpoint.Name, dispatched.JobId, robotState.RobotId, endpoint.Id)
                : VoiceLocationGuidanceResult.Failed(endpoint.Name, dispatched.JobId, robotState.RobotId, endpoint.Id);
        }
        catch (OperationCanceledException)
        {
            return VoiceLocationGuidanceResult.Unavailable();
        }
    }

    private async Task<(Guid JobId, bool Accepted)> CreateAndDispatchGuidanceJobAsync(
        Guid robotId,
        Guid mapId,
        LiBot.Domain.Workflow.WorkflowDefinition workflow,
        string jobName,
        string? description,
        JsonObject scopeContext,
        GuidanceTargetEndpoint target,
        string notifyContent,
        CancellationToken ct)
    {
        var templateSteps = await jobData.GetWorkflowStepsAsync(workflow.Id, ct);
        var startNotifyText = ReadGuidanceNotify(templateSteps, 1) ?? "Mời bạn đi theo tôi.";
        var startWaitSec = ReadGuidanceWaitSec(templateSteps, 2) ?? 2.0;
        var maxSpeed = ReadGuidanceMaxSpeed(templateSteps, 3);
        var templateArrivalNotify = ReadGuidanceNotify(templateSteps, 4);
        var arrivalWaitSec = ReadGuidanceWaitSec(templateSteps, 5) ?? 4.0;

        var resolvedArrivalNotify = !string.IsNullOrWhiteSpace(templateArrivalNotify)
            && !GuidanceWireDocument.IsStaticDefaultArrivalMessage(templateArrivalNotify)
            ? GuidanceWireDocument.FormatArrivalTemplate(
                templateArrivalNotify,
                bookTitle: scopeContext["book_title"]?.ToString(),
                shelfName: scopeContext["shelf_name"]?.ToString(),
                levelNumber: int.TryParse(scopeContext["level_number"]?.ToString(), out var lvl) ? lvl : null,
                facilityName: target.Name)
            : notifyContent;

        var builtSteps = WorkflowPlanBuilder.BuildGuidancePlan(
            target,
            resolvedArrivalNotify,
            startNotifyText: startNotifyText,
            startWaitSec: startWaitSec,
            arrivalWaitSec: arrivalWaitSec,
            maxSpeed: maxSpeed,
            successMessage: "Đã hoàn thành dẫn đường.");

        var tasks = builtSteps.Select(step => new RobotWorkflowTaskDocument(
            Guid.NewGuid(),
            step.Sequence,
            step.Name,
            null,
            [new RobotWorkflowStepDocument(
                Guid.NewGuid(),
                step.Sequence,
                step.Type,
                JsonSerializer.SerializeToElement(step.ToRobotEnvelope()))])).ToList();

        var code = workflow.Code ?? workflow.Type;
        var document = new RobotWorkflowDocument(1, workflow.Id, workflow.Name, code, tasks);
        var job = new Job(jobName, string.IsNullOrWhiteSpace(description) ? workflow.Description : description.Trim(),
            robotId, workflow.Id, priority: (int)JobPriority.High, mapId: mapId);

        await jobData.CreateJobAsync(job, document, scopeContext.ToJsonString(), ct);
        var robotIdStr = robotId.ToString("D");

        var preflight = await workflowDispatcher.PreflightAsync(robotIdStr, document, ct);
        if (!preflight.Ok)
        {
            job.Fail();
            await jobData.SetJobTaskStatusesAsync(job.Id, "Failed", ct);
            await jobData.SaveChangesAsync(ct);
            return (job.Id, false);
        }

        var task = await jobData.GetTaskAsync(job.Id, tracking: true, ct);
        job.Start();
        task?.Start();
        task?.MarkDispatched();
        await jobData.SaveChangesAsync(ct);

        var dispatch = await workflowDispatcher.StartWorkflowAsync(robotIdStr, job.Id, document, null, ct);
        if (!dispatch.Ok)
        {
            job.Fail();
            await jobData.SetJobTaskStatusesAsync(job.Id, "Failed", ct);
            await jobData.SaveChangesAsync(ct);
            return (job.Id, false);
        }

        return (job.Id, true);
    }

    private static string? ReadGuidanceNotify(IReadOnlyList<WorkflowStepResponse> steps, int sequence)
    {
        var step = steps.FirstOrDefault(s => s.Sequence == sequence && s.Type.Equals("NOTIFY", StringComparison.OrdinalIgnoreCase));
        if (step?.Configuration is not { ValueKind: JsonValueKind.Object } cfg) return null;
        if (cfg.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object) cfg = p;
        return cfg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
    }

    private static double? ReadGuidanceWaitSec(IReadOnlyList<WorkflowStepResponse> steps, int sequence)
    {
        var step = steps.FirstOrDefault(s => s.Sequence == sequence && s.Type.Equals("WAIT", StringComparison.OrdinalIgnoreCase));
        if (step?.Configuration is not { ValueKind: JsonValueKind.Object } cfg) return null;
        if (cfg.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object) cfg = p;
        return cfg.TryGetProperty("duration_sec", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetDouble(out var sec) ? sec : null;
    }

    private static double? ReadGuidanceMaxSpeed(IReadOnlyList<WorkflowStepResponse> steps, int sequence)
    {
        var step = steps.FirstOrDefault(s => s.Sequence == sequence && s.Type.Equals("MOVE", StringComparison.OrdinalIgnoreCase));
        if (step?.Configuration is not { ValueKind: JsonValueKind.Object } cfg) return null;
        if (cfg.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object) cfg = p;
        return cfg.TryGetProperty("max_speed", out var m) && m.ValueKind == JsonValueKind.Number && m.TryGetDouble(out var spd) ? spd : null;
    }

    private async Task<(Guid RobotId, Guid? ActiveMapId, Guid? ActiveFloorId, bool ReadyForNavigation)> ResolveRobotStateAsync(
        Guid? requestedRobotId,
        CancellationToken ct)
    {
        var robotId = requestedRobotId is { } rid && rid != Guid.Empty
            ? rid
            : Guid.TryParse(options.Value.GuidanceRobotId, out var fallbackId) ? fallbackId : Guid.Empty;

        if (robotId == Guid.Empty)
            return (Guid.Empty, null, null, false);

        var robot = await db.Robots.AsNoTracking()
            .Where(r => r.Id == robotId)
            .Select(r => new { r.ConnectionState, r.LocalizationState, r.ReportedActiveMapId, r.DesiredActiveMapId })
            .FirstOrDefaultAsync(ct);
        if (robot is null)
            return (Guid.Empty, null, null, false);

        var session = sessions.Get(robotId);
        var activeMapId = session?.ReportedActiveMapId ?? robot.ReportedActiveMapId ?? robot.DesiredActiveMapId;
        var connectionState = session?.ConnectionState ?? robot.ConnectionState;
        var localizationState = session?.LocalizationState ?? robot.LocalizationState;
        var ready = string.Equals(connectionState, "ONLINE", StringComparison.OrdinalIgnoreCase)
            && string.Equals(localizationState, "LOCALIZED", StringComparison.OrdinalIgnoreCase);

        Guid? floorId = null;
        if (activeMapId is Guid mapId && mapId != Guid.Empty)
        {
            floorId = await db.Maps.AsNoTracking()
                .Where(m => m.Id == mapId)
                .Select(m => (Guid?)m.FloorId)
                .FirstOrDefaultAsync(ct);
        }

        return (robotId, activeMapId, floorId, ready);
    }

    private static bool TryNormalizeQuery(string? query, out string normalizedQuery)
    {
        normalizedQuery = string.IsNullOrWhiteSpace(query) ? string.Empty : query.Trim();
        return normalizedQuery.Length is > 0 and <= 100;
    }
}

public sealed record VoiceBookSearchResult(
    [property: JsonPropertyName("errorCode")] string ErrorCode,
    [property: JsonPropertyName("totalMatches")] int TotalMatches,
    [property: JsonPropertyName("books")] IReadOnlyList<VoiceBookSearchItem> Books)
{
    public static VoiceBookSearchResult InvalidInput() => new("INVALID_INPUT", 0, []);
    public static VoiceBookSearchResult Timeout() => new("TOOL_TIMEOUT", 0, []);
}

public sealed record VoiceBookSearchItem(
    [property: JsonPropertyName("bookId")] Guid BookId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("author")] string Author,
    [property: JsonPropertyName("floorName")] string? FloorName,
    [property: JsonPropertyName("shelfName")] string? ShelfName,
    [property: JsonPropertyName("levelNumber")] int? LevelNumber,
    [property: JsonPropertyName("guidanceStatus")] string GuidanceStatus,
    [property: JsonPropertyName("canGuide")] bool CanGuide,
    [property: JsonPropertyName("mapId")] Guid? MapId = null,
    [property: JsonPropertyName("endpointId")] Guid? EndpointId = null,
    [property: JsonPropertyName("targetX")] double? TargetX = null,
    [property: JsonPropertyName("targetY")] double? TargetY = null,
    [property: JsonPropertyName("targetTheta")] double? TargetTheta = null);

public sealed record VoiceLocationSearchResult(
    [property: JsonPropertyName("errorCode")] string ErrorCode,
    [property: JsonPropertyName("totalMatches")] int TotalMatches,
    [property: JsonPropertyName("locations")] IReadOnlyList<VoiceLocationSearchItem> Locations)
{
    public static VoiceLocationSearchResult InvalidInput() => new("INVALID_INPUT", 0, []);
    public static VoiceLocationSearchResult Timeout() => new("TOOL_TIMEOUT", 0, []);
}

public sealed record VoiceLocationSearchItem(
    [property: JsonPropertyName("endpointId")] Guid EndpointId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("floorName")] string? FloorName,
    [property: JsonPropertyName("guidanceStatus")] string GuidanceStatus,
    [property: JsonPropertyName("canGuide")] bool CanGuide,
    [property: JsonPropertyName("mapId")] Guid? MapId = null,
    [property: JsonPropertyName("targetX")] double? TargetX = null,
    [property: JsonPropertyName("targetY")] double? TargetY = null,
    [property: JsonPropertyName("targetTheta")] double? TargetTheta = null);

public sealed record VoiceBookGuidanceResult(
    [property: JsonPropertyName("errorCode")] string ErrorCode,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("jobId"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] Guid? JobId = null,
    [property: JsonPropertyName("robotId"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] Guid? RobotId = null,
    [property: JsonPropertyName("destinationId"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] Guid? DestinationId = null)
{
    public static VoiceBookGuidanceResult Started(string title, Guid jobId, Guid robotId, Guid destinationId) =>
        new(string.Empty, title, jobId, robotId, destinationId);
    public static VoiceBookGuidanceResult Failed(string title, Guid jobId, Guid robotId, Guid destinationId) =>
        new("GUIDANCE_FAILED", title, jobId, robotId, destinationId);
    public static VoiceBookGuidanceResult NotFound() => new("BOOK_NOT_FOUND", string.Empty, null, null, null);
    public static VoiceBookGuidanceResult NotAvailable() => new("BOOK_NOT_AVAILABLE", string.Empty, null, null, null);
    public static VoiceBookGuidanceResult Unavailable() => new("GUIDANCE_UNAVAILABLE", string.Empty, null, null, null);
}

public sealed record VoiceLocationGuidanceResult(
    [property: JsonPropertyName("errorCode")] string ErrorCode,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("jobId"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] Guid? JobId = null,
    [property: JsonPropertyName("robotId"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] Guid? RobotId = null,
    [property: JsonPropertyName("destinationId"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] Guid? DestinationId = null)
{
    public static VoiceLocationGuidanceResult Started(string name, Guid jobId, Guid robotId, Guid destinationId) =>
        new(string.Empty, name, jobId, robotId, destinationId);
    public static VoiceLocationGuidanceResult Failed(string name, Guid jobId, Guid robotId, Guid destinationId) =>
        new("GUIDANCE_FAILED", name, jobId, robotId, destinationId);
    public static VoiceLocationGuidanceResult NotFound() => new("LOCATION_NOT_FOUND", string.Empty, null, null, null);
    public static VoiceLocationGuidanceResult Unavailable() => new("GUIDANCE_UNAVAILABLE", string.Empty, null, null, null);
}
