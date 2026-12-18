using System.Text.Json.Serialization;
using LiBot.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

[ApiController]
[Route("api/internal/mqtt")]
[AllowAnonymous]
public sealed class InternalMqttController(
    IRobotManagementService service,
    IConfiguration configuration) : ControllerBase
{
    [HttpPost("auth")]
    public async Task<IActionResult> Auth([FromBody] EmqxAuthRequest request, CancellationToken cancellationToken)
    {
        if (!IsInternalCallerAuthorized())
            return Unauthorized(new { result = "deny" });

        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
            return Ok(new { result = "deny" });

        var backendUser = configuration["RobotMqtt:Username"];
        var backendPass = configuration["RobotMqtt:Password"];
        if (!string.IsNullOrWhiteSpace(backendUser)
            && string.Equals(request.Username, backendUser, StringComparison.Ordinal)
            && string.Equals(request.Password, backendPass, StringComparison.Ordinal))
        {
            return Ok(new { result = "allow", is_superuser = true });
        }

        if (!Guid.TryParse(request.Username, out var robotId))
            return Ok(new { result = "deny" });

        var matched = await service.VerifyMqttCredentialsAsync(robotId, request.Password, cancellationToken);
        return Ok(new { result = matched ? "allow" : "deny", is_superuser = false });
    }

    [HttpPost("acl")]
    public IActionResult Acl([FromBody] EmqxAclRequest request)
    {
        if (!IsInternalCallerAuthorized())
            return Unauthorized(new { result = "deny" });

        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Topic))
            return Ok(new { result = "deny" });

        var backendUser = configuration["RobotMqtt:Username"];
        if (!string.IsNullOrWhiteSpace(backendUser)
            && string.Equals(request.Username, backendUser, StringComparison.Ordinal))
        {
            return Ok(new { result = "allow" });
        }

        if (!Guid.TryParse(request.Username, out var robotId))
            return Ok(new { result = "deny" });

        var allowedPrefix = $"libot/v1/robots/{robotId:D}/";
        var isAllowed = request.Topic.StartsWith(allowedPrefix, StringComparison.OrdinalIgnoreCase);
        return Ok(new { result = isAllowed ? "allow" : "deny" });
    }

    private bool IsInternalCallerAuthorized()
    {
        var expectedToken = configuration["Emqx:InternalToken"];
        if (string.IsNullOrWhiteSpace(expectedToken))
            return true;

        return Request.Headers.TryGetValue("X-Internal-Token", out var actual)
            && string.Equals(actual.ToString(), expectedToken, StringComparison.Ordinal);
    }
}

public sealed record EmqxAuthRequest(
    string? Username,
    string? Password,
    [property: JsonPropertyName("clientid")] string? ClientId = null);

public sealed record EmqxAclRequest(
    string? Username,
    string? Topic,
    string? Action = null,
    [property: JsonPropertyName("clientid")] string? ClientId = null);
