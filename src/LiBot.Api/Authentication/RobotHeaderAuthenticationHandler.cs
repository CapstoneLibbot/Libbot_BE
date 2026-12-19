using System.Security.Claims;
using System.Text.Encodings.Web;
using LiBot.Application.Interfaces;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace LiBot.Api.Authentication;

/// <summary>Xác thực HTTP request từ robot thông qua cặp header X-Robot-Id và X-Robot-Secret.</summary>
public sealed class RobotHeaderAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IRobotManagementService robotService) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "RobotHeader";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Robot-Id", out var idHeader)
            || !Request.Headers.TryGetValue("X-Robot-Secret", out var secretHeader))
        {
            return AuthenticateResult.NoResult();
        }

        if (!Guid.TryParse(idHeader.ToString(), out var robotId) || robotId == Guid.Empty)
            return AuthenticateResult.Fail("Invalid X-Robot-Id header.");

        var rawSecret = secretHeader.ToString();
        if (string.IsNullOrWhiteSpace(rawSecret))
            return AuthenticateResult.Fail("Missing X-Robot-Secret header.");

        var valid = await robotService.VerifyMqttCredentialsAsync(robotId, rawSecret, Context.RequestAborted);
        if (!valid)
            return AuthenticateResult.Fail("Invalid or revoked robot credentials.");

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, $"robot:{robotId:D}"),
            new Claim("sub", $"robot:{robotId:D}"),
            new Claim(ClaimTypes.Role, "Robot")
        };
        var identity = new ClaimsIdentity(claims, SchemeName);
        var principal = new ClaimsPrincipal(identity);
        return AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName));
    }
}
