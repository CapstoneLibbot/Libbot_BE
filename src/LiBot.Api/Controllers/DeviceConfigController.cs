using System.Security.Claims;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

[ApiController]
[Route("api/device")]
public sealed class DeviceConfigController(IRobotManagementService service) : ControllerBase
{
    [HttpGet("config")]
    [AllowAnonymous]
    public async Task<ActionResult<DeviceConfigResponse>> GetConfig(CancellationToken cancellationToken)
    {
        if (!TryExtractRobotIdentity(out var robotId, out var headerSecret, out var authenticatedByRobotJwt))
            return Unauthorized(new { message = "Invalid or revoked robot credentials." });

        var result = await service.GetDeviceConfigAsync(robotId, headerSecret, authenticatedByRobotJwt, cancellationToken);
        if (!result.IsSuccess || result.Value is null)
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });

        return Ok(result.Value);
    }

    private bool TryExtractRobotIdentity(out Guid robotId, out string? headerSecret, out bool authenticatedByRobotJwt)
    {
        robotId = Guid.Empty;
        headerSecret = null;
        authenticatedByRobotJwt = false;

        if (Request.Headers.TryGetValue("X-Robot-Id", out var idHeader)
            && Request.Headers.TryGetValue("X-Robot-Secret", out var secretHeader)
            && Guid.TryParse(idHeader.ToString(), out var headerRobotId))
        {
            robotId = headerRobotId;
            headerSecret = secretHeader.ToString();
            return true;
        }

        if (User?.Identity?.IsAuthenticated == true && User.IsInRole("Robot"))
        {
            var sub = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            if (sub is not null && sub.StartsWith("robot:", StringComparison.OrdinalIgnoreCase)
                && Guid.TryParse(sub["robot:".Length..], out var jwtRobotId))
            {
                robotId = jwtRobotId;
                authenticatedByRobotJwt = true;
                return true;
            }
        }

        return false;
    }
}
