using System.Text.Json.Serialization;
using LiBot.Api.Services;
using LiBot.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/internal/mediamtx")]
public sealed class InternalMediaMtxController(
    IRobotManagementService robots,
    MediaMtxTokenService tokens,
    IConfiguration configuration) : ControllerBase
{
    public sealed record MediaMtxAuthRequest(
        string? User,
        string? Password,
        string? Ip,
        string? Action,
        string? Path,
        string? Protocol,
        string? Id,
        string? Query);

    [HttpPost("auth")]
    public async Task<IActionResult> Auth([FromBody] MediaMtxAuthRequest request, CancellationToken cancellationToken)
    {
        var expectedInternalToken = configuration["MediaMtx:InternalToken"];
        if (!string.IsNullOrWhiteSpace(expectedInternalToken))
        {
            var provided = Request.Headers["X-Internal-Token"].FirstOrDefault();
            if (!string.Equals(provided, expectedInternalToken, StringComparison.Ordinal))
                return Unauthorized();
        }

        if (string.IsNullOrWhiteSpace(request.Path))
            return Unauthorized();

        var path = request.Path.Trim().TrimStart('/');
        if (!path.StartsWith("robots/", StringComparison.OrdinalIgnoreCase))
            return Unauthorized();

        var robotIdPart = path["robots/".Length..].Split('/')[0];
        if (!Guid.TryParse(robotIdPart, out var robotId))
            return Unauthorized();

        var action = (request.Action ?? string.Empty).Trim().ToLowerInvariant();
        if (action == "publish")
        {
            if (string.IsNullOrWhiteSpace(request.User) || string.IsNullOrWhiteSpace(request.Password))
                return Unauthorized();
            if (!Guid.TryParse(request.User, out var userRobotId) || userRobotId != robotId)
                return Unauthorized();

            var valid = await robots.VerifyMqttCredentialsAsync(robotId, request.Password, cancellationToken);
            return valid ? Ok() : Unauthorized();
        }

        if (action == "read")
        {
            var token = ExtractQueryParam(request.Query, "token") ?? request.Password;
            return tokens.ValidateReadToken(token, robotId) ? Ok() : Unauthorized();
        }

        return Unauthorized();
    }

    private static string? ExtractQueryParam(string? query, string key)
    {
        if (string.IsNullOrWhiteSpace(query))
            return null;

        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && string.Equals(parts[0], key, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(parts[1]);
        }

        return null;
    }
}
