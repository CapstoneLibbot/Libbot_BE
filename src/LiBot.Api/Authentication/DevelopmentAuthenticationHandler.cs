using System.Net;
using System.Net.NetworkInformation;
using System.Security.Claims;
using System.Text.Encodings.Web;
using LiBot.Application.Models.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace LiBot.Api.Authentication;

public sealed class DevelopmentAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "LocalDevelopment";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var remoteAddress = Context.Connection.RemoteIpAddress;
        if (!IsLocalMachineRequest(remoteAddress))
        {
            Logger.LogWarning("Local development authentication ignored request from {RemoteAddress}.",
                remoteAddress?.ToString() ?? "<unknown>");
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, Guid.Empty.ToString()),
            new(ClaimTypes.Name, "local-developer"),
            new(ClaimTypes.Email, "developer@localhost"),
            new("full_name", "Local developer")
        };
        claims.AddRange(AuthRoles.Supported.Select(role => new Claim(ClaimTypes.Role, role)));

        var identity = new ClaimsIdentity(claims, SchemeName, ClaimTypes.Name, ClaimTypes.Role);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }

    private static bool IsLocalMachineRequest(IPAddress? remoteAddress)
    {
        if (remoteAddress is null)
            return false;

        var normalizedRemoteAddress = Normalize(remoteAddress);
        if (IPAddress.IsLoopback(normalizedRemoteAddress))
            return true;

        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(networkInterface => networkInterface.GetIPProperties().UnicastAddresses)
                .Any(address => Normalize(address.Address).Equals(normalizedRemoteAddress));
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }

    private static IPAddress Normalize(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
