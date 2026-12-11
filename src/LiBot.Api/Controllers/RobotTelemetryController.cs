using Microsoft.AspNetCore.Mvc;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Api.Services;
using LiBot.Api.Authentication;
using Microsoft.AspNetCore.Authorization;
using System.Text.Json;

namespace LiBot.Api.Controllers;

/// <summary>Telemetry và lệnh điều khiển cho runtime robot thật hoặc Gazebo.</summary>
/// <remarks>Bao gồm tốc độ mô phỏng, khóa điều khiển, map trực tiếp, manual drive, mapping và navigation.</remarks>
[ApiController]
[Authorize(Policy = AuthPolicies.Robot)]
[Route("api/robot-runtimes")]
public sealed class RobotTelemetryController(
    IRobotRuntimeService runtimes,
    LowBatteryChargingCoordinator chargingCoordinator,
    IRobotCommandClient robotCommands,
    IRobotCameraStreamService cameraStream,
    ILogger<RobotTelemetryController> logger) : ControllerBase
{
    /// <summary>Lấy danh sách runtime robot đã cấu hình cùng trạng thái kết nối.</summary>
    [HttpGet]
    [AllowAnonymous]
    public ActionResult<IReadOnlyList<RobotRuntimeResponse>> GetAll() => Ok(runtimes.GetAll());

    /// <summary>Lấy trạng thái và telemetry mới nhất của một runtime.</summary>
    [HttpGet("{execution_mode}")]
    [AllowAnonymous]
    public ActionResult<RobotRuntimeResponse> Get(string execution_mode)
    {
        var runtime = runtimes.Get(execution_mode);
        return runtime is null ? NotFound() : Ok(runtime);
    }

    /// <summary>Lấy tốc độ hiện tại của Gazebo SIM.</summary>
    [HttpGet("{execution_mode}/simulation-speed")]
    public async Task<IActionResult> GetSimulationSpeed(string execution_mode, CancellationToken cancellationToken)
    {
        if (!string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Simulation speed controls are available only for the SIM runtime." });
        try
        {
            using var response = await robotCommands.SendAsync(execution_mode, new { command = "get_simulation_speed" }, cancellationToken);
            var payload = response.RootElement.Clone();
            return HasStatus(payload, "ok") ? Ok(payload) : Conflict(new { message = ReadMessage(payload) ?? "Unable to read Gazebo speed." });
        }
        catch (RobotCommandException exception)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = exception.Message });
        }
    }

    /// <summary>Đặt tốc độ Gazebo SIM từ 1x đến 4x.</summary>
    [HttpPost("{execution_mode}/simulation-speed")]
    public async Task<IActionResult> SetSimulationSpeed(
        string execution_mode,
        SimulationSpeedRequest request,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Simulation speed controls are available only for the SIM runtime." });
        if (request.Multiplier is < 1 or > 4)
            return BadRequest(new { message = "Simulation speed must be 1x, 2x, 3x, or 4x." });
        try
        {
            using var response = await robotCommands.SendAsync(execution_mode, new
            {
                command = "set_simulation_speed",
                multiplier = request.Multiplier
            }, cancellationToken);
            var payload = response.RootElement.Clone();
            return HasStatus(payload, "accepted") ? Accepted(payload) : Conflict(new { message = ReadMessage(payload) ?? "Gazebo rejected the speed request." });
        }
        catch (RobotCommandException exception)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = exception.Message });
        }
    }

    /// <summary>Xin lease điều khiển runtime khi robot đang kết nối và telemetry còn mới.</summary>
    [HttpPost("{execution_mode}/arm")]
    [AllowAnonymous]
    public ActionResult<ArmRuntimeResponse> Arm(string execution_mode)
    {
        var lease = runtimes.Arm(execution_mode);
        return lease is null
            ? Conflict(new { message = "Runtime is unavailable or its telemetry is stale." })
            : Ok(lease);
    }

    /// <summary>Nhả lease điều khiển runtime.</summary>
    [HttpDelete("{execution_mode}/arm")]
    [AllowAnonymous]
    public IActionResult Disarm(string execution_mode) => runtimes.Disarm(execution_mode) ? NoContent() : NotFound();

    /// <summary>Nhận telemetry định kỳ do Pi hoặc runtime gửi lên.</summary>
    [HttpPost("{execution_mode}/telemetry")]
    public async Task<IActionResult> Telemetry(
        string execution_mode,
        RobotTelemetryRequest request,
        CancellationToken cancellationToken)
    {
        if (!await runtimes.UpdateTelemetryAsync(execution_mode, request, cancellationToken))
            return NotFound();
        await chargingCoordinator.OnTelemetryUpdatedAsync(execution_mode, request);
        return Accepted();
    }

    /// <summary>Lấy occupancy grid mới nhất của runtime.</summary>
    [HttpGet("{execution_mode}/map")]
    public IActionResult GetMap(string execution_mode)
    {
        var map = runtimes.GetLatestMap(execution_mode);
        return map is null ? NoContent() : Ok(map);
    }

    /// <summary>Cập nhật occupancy grid trực tiếp do runtime gửi.</summary>
    [HttpPost("{execution_mode}/map")]
    public async Task<IActionResult> Map(string execution_mode, OccupancyGridDto request, CancellationToken cancellationToken)
    {
        if (await runtimes.UpdateMapAsync(execution_mode, request, cancellationToken)) return Accepted();
        logger.LogWarning(
            "Rejected occupancy grid from runtime {ExecutionMode}: {Width}x{Height}, {CellCount} cells, resolution {Resolution}.",
            execution_mode, request.Width, request.Height, request.Data?.Length ?? 0, request.Resolution);
        return BadRequest(new { message = "Invalid occupancy grid." });
    }

    [HttpGet("{execution_mode}/camera/stream")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task CameraStream(string execution_mode, CancellationToken cancellationToken)
    {
        if (runtimes.Get(execution_mode) is null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            await Response.WriteAsJsonAsync(new { message = "Robot runtime was not found." }, cancellationToken);
            return;
        }

        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "multipart/x-mixed-replace; boundary=frame";
        Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        Response.Headers.Pragma = "no-cache";

        try
        {
            await foreach (var jpeg in cameraStream.SubscribeAsync(execution_mode, cancellationToken))
            {
                var header = System.Text.Encoding.ASCII.GetBytes(
                    $"--frame\r\nContent-Type: image/jpeg\r\nContent-Length: {jpeg.Length}\r\n\r\n");
                await Response.Body.WriteAsync(header, cancellationToken);
                await Response.Body.WriteAsync(jpeg, cancellationToken);
                await Response.Body.WriteAsync("\r\n"u8.ToArray(), cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The browser closed the live feed; there is no response left to write.
        }
        catch (Exception exception)
        {
            logger.LogDebug(exception, "Camera stream for runtime {ExecutionMode} ended.", execution_mode);
        }
    }

    /// <summary>Chụp và phân tích kệ sách (tầng 1/2, sách, độ nghiêng, QR) trực tiếp từ camera robot.</summary>
    [HttpPost("{execution_mode}/camera/inspect-shelf")]
    public async Task<IActionResult> InspectShelf(
        string execution_mode,
        CancellationToken cancellationToken,
        [FromQuery] bool withOverlay = true)
    {
        if (runtimes.Get(execution_mode) is null)
            return NotFound(new { message = "Robot runtime was not found." });

        try
        {
            using var response = await robotCommands.SendAsync(execution_mode, new
            {
                command = "inspect_shelf",
                with_overlay = withOverlay
            }, cancellationToken);
            return Content(response.RootElement.GetRawText(), "application/json");
        }
        catch (RobotCommandException exception)
        {
            return StatusCode(502, new { message = exception.Message });
        }
    }

    /// <summary>Send linear/angular velocity to a robot in manual control mode.</summary>
    [HttpPost("{execution_mode}/manual-velocity")]
    public async Task<IActionResult> ManualVelocity(string execution_mode, ManualVelocityRequest request, CancellationToken cancellationToken)
    {
        var result = await runtimes.SendManualVelocityAsync(execution_mode, request, cancellationToken);
        if (result.Success) return Accepted(result.Payload);
        if (result.Error?.Contains("did not acknowledge", StringComparison.OrdinalIgnoreCase) == true)
            return StatusCode(502, new { message = result.Error });
        return Conflict(new { message = result.Error });
    }

    /// <summary>Dừng lệnh manual hiện tại; có thể yêu cầu tiếp tục navigation.</summary>
    [HttpPost("{execution_mode}/manual-stop")]
    public async Task<IActionResult> ManualStop(
        string execution_mode,
        CancellationToken cancellationToken,
        [FromQuery] bool resumeNavigation = false)
    {
        var result = await runtimes.StopManualAsync(execution_mode, resumeNavigation, cancellationToken);
        if (result.Success) return Accepted(result.Payload);
        if (result.Error?.Contains("did not acknowledge", StringComparison.OrdinalIgnoreCase) == true)
            return StatusCode(502, new { message = result.Error });
        return Conflict(new { message = result.Error });
    }

    /// <summary>Bật hoặc tắt chế độ mapping của robot.</summary>
    [HttpPost("{execution_mode}/mapping")]
    public async Task<IActionResult> Mapping(string execution_mode, [FromQuery] bool enabled, [FromQuery] string? armLeaseId, CancellationToken cancellationToken)
    {
        var result = await runtimes.SetMappingAsync(execution_mode, enabled, armLeaseId, cancellationToken);
        return result.Success ? Accepted(result.Payload) : Conflict(new { message = result.Error });
    }

    [HttpPost("{execution_mode}/autonomous-mapping")]
    public async Task<IActionResult> AutonomousMapping(
        string execution_mode,
        [FromQuery] bool enabled,
        [FromQuery] string? armLeaseId,
        CancellationToken cancellationToken)
    {
        var result = await runtimes.SetAutonomousMappingAsync(execution_mode, enabled, armLeaseId, cancellationToken);
        return result.Success ? Accepted(result.Payload) : Conflict(new { message = result.Error });
    }

    /// <summary>Dừng chế độ navigation trên robot.</summary>
    [HttpDelete("{execution_mode}/navigation-mode")]
    public async Task<IActionResult> StopNavigationMode(string execution_mode, [FromQuery] string? armLeaseId, CancellationToken cancellationToken)
    {
        var result = await runtimes.StopNavigationModeAsync(execution_mode, cancellationToken);
        return result.Success ? Accepted(result.Payload) : Conflict(new { message = result.Error });
    }

    /// <summary>Đặt pose ban đầu của robot trên map hiện tại.</summary>
    [HttpPost("{execution_mode}/initial-pose")]
    public async Task<IActionResult> SetInitialPose(
        string execution_mode,
        InitialPoseRequest request,
        CancellationToken cancellationToken)
    {
        var result = await runtimes.SetInitialPoseAsync(execution_mode, request, cancellationToken);
        return result.Success ? Accepted(result.Payload) : Conflict(new { message = result.Error });
    }

    /// <summary>Gửi goal điều hướng cho robot và trả command ID khi được nhận.</summary>
    [HttpPost("{execution_mode}/navigation-goals")]
    public async Task<IActionResult> Navigate(
        string execution_mode,
        NavigationGoalRequest request,
        CancellationToken cancellationToken)
    {
        var result = await runtimes.StartNavigationAsync(execution_mode, request, cancellationToken);
        return result.Success
            ? Accepted(new NavigationGoalResponse(execution_mode, result.CommandId!, "ACCEPTED"))
            : Conflict(new { message = result.Error });
    }

    /// <summary>Hủy goal điều hướng đã gửi trước đó.</summary>
    [HttpDelete("{execution_mode}/navigation-goals/{commandId}")]
    public async Task<IActionResult> Cancel(
        string execution_mode,
        string commandId,
        [FromQuery] string? armLeaseId,
        CancellationToken cancellationToken)
    {
        var result = await runtimes.CancelNavigationAsync(execution_mode, commandId, armLeaseId, cancellationToken);
        return result.Success ? Accepted(result.Payload) : Conflict(new { message = result.Error });
    }

    private static bool HasStatus(JsonElement payload, string expected) =>
        payload.ValueKind == JsonValueKind.Object
        && payload.TryGetProperty("status", out var status)
        && status.ValueKind == JsonValueKind.String
        && string.Equals(status.GetString(), expected, StringComparison.OrdinalIgnoreCase);

    private static string? ReadMessage(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object
        && payload.TryGetProperty("message", out var message)
        && message.ValueKind == JsonValueKind.String
            ? message.GetString()
            : null;
}

public sealed record SimulationSpeedRequest(int Multiplier);

