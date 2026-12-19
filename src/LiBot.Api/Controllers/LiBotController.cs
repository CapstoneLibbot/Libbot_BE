using System.Security.Claims;
using System.Text.Json;
using LiBot.Application.Models;
using LiBot.Application.Interfaces;
using LiBot.Contracts.Robot;
using LiBot.Api.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

/// <summary>Endpoint tương thích để gửi một lệnh di chuyển trực tiếp đến robot LiBot.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Robot)]
[Route("api/robots/libot")]
public sealed class LiBotController(IRobotCommandClient robotCommands) : ControllerBase
{
    /// <summary>Gửi lệnh di chuyển tới robot, chuyển tiếp request tới Pi và trả kết quả.</summary>
    /// <param name="request">Điểm đến, chính sách di chuyển và thời gian chờ.</param>
    /// <param name="cancellationToken">Token hủy request HTTP.</param>
    /// <returns>Kết quả thực thi được Pi trả về.</returns>
    /// <remarks>Trả 200 khi robot hoàn thành, 422 nếu robot từ chối/không hoàn tất và các lỗi gateway khi Pi không kết nối được.</remarks>
    [HttpPost("move")]
    [ProducesResponseType(typeof(JsonElement), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(JsonElement), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status504GatewayTimeout)]
    public async Task<IActionResult> Move(
        [FromBody] MoveLiBotRequest request,
        CancellationToken cancellationToken)
    {
        var workflowRequest = new LiBotRunStepRequest(
            "run_step",
            new LiBotMoveStep(
                "MOVE",
                request.Name,
                new LiBotMoveTarget(request.EndpointId, request.X, request.Y, request.Theta),
                request.SpeedMode,
                request.ObstaclePolicy,
                request.TimeoutSec));

        var robotId = ResolveRobotId();
        if (robotId is null)
            return BadRequest(new { message = "Robot identity claim (sub=robot:{id}) is required." });

        try
        {
            using var response = await robotCommands.SendAsync(robotId.Value.ToString("D"), workflowRequest, cancellationToken);
            var responseBody = response.RootElement.Clone();

            if (IsMoveCompleted(responseBody))
            {
                return Ok(responseBody);
            }

            return UnprocessableEntity(responseBody);
        }
        catch (RobotCommandException exception)
        {
            var (statusCode, title) = exception.Failure switch
            {
                RobotCommandFailure.NetworkError =>
                    (StatusCodes.Status503ServiceUnavailable, "LiBot is unavailable"),
                RobotCommandFailure.ResponseTimeout =>
                    (StatusCodes.Status504GatewayTimeout, "LiBot request timed out"),
                _ => (StatusCodes.Status502BadGateway, "Invalid response from LiBot")
            };

            return Problem(
                statusCode: statusCode,
                title: title,
                detail: exception.Message);
        }
    }

    private Guid? ResolveRobotId()
    {
        var sub = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (sub is not null && sub.StartsWith("robot:", StringComparison.OrdinalIgnoreCase)
            && Guid.TryParse(sub["robot:".Length..], out var robotId))
        {
            return robotId;
        }
        return null;
    }

    private static bool IsMoveCompleted(JsonElement response) =>
        response.ValueKind == JsonValueKind.Object
        && response.TryGetProperty("result", out var result)
        && result.ValueKind == JsonValueKind.Object
        && result.TryGetProperty("move_status", out var moveStatus)
        && moveStatus.ValueKind == JsonValueKind.String
        && string.Equals(moveStatus.GetString(), "COMPLETED", StringComparison.OrdinalIgnoreCase);

}
