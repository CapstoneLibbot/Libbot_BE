using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using LiBot.Api.Authentication;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Models.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace LiBot.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthenticationController(
    IAuthenticationService authentication,
    IOptions<JwtOptions> options) : ControllerBase
{
    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<IActionResult> Login(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.EmailOrUsername) || string.IsNullOrWhiteSpace(request.Password))
            return BadRequest(BaseResponse<object>.Failure("Email/username and password are required."));

        var user = await authentication.AuthenticateAsync(
            request.EmailOrUsername, request.Password, cancellationToken);
        if (user is null)
            return Unauthorized(BaseResponse<object>.Failure(
                "The email/username or password is invalid, or the account is inactive."));

        var jwt = options.Value;
        var now = DateTime.UtcNow;
        var expires = now.AddMinutes(jwt.ExpirationMinutes);
        var sessionId = Guid.NewGuid();
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Jti, sessionId.ToString()),
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username ?? user.Email),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim("full_name", user.FullName),
            new Claim(ClaimTypes.Role, user.Role)
        };
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: jwt.Issuer,
            audience: jwt.Audience,
            claims: claims,
            notBefore: now,
            expires: expires,
            signingCredentials: credentials);

        await authentication.CreateSessionAsync(sessionId, user.Id, expires, cancellationToken);

        return Ok(new BaseResponse<object>(new
        {
            accessToken = new JwtSecurityTokenHandler().WriteToken(token),
            tokenType = "Bearer",
            expiresAtUtc = expires,
            user = new
            {
                id = user.Id,
                user.Email,
                user.Username,
                user.FullName,
                role = user.Role
            }
        }));
    }

    [Authorize]
    [HttpGet("me")]
    public IActionResult Me() => Ok(new BaseResponse<object>(new
    {
        id = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub),
        username = User.Identity?.Name,
        email = User.FindFirstValue(ClaimTypes.Email),
        role = User.FindFirstValue(ClaimTypes.Role),
        fullName = User.FindFirstValue("full_name")
    }));

    [Authorize]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Jti), out var sessionId)
            || !Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId))
            return Unauthorized(BaseResponse<object>.Failure("Token session is invalid."));

        await authentication.RevokeSessionAsync(sessionId, accountId, cancellationToken);
        return Ok(BaseResponse<object>.SuccessMessage(
            "Logged out. The token session was revoked."));
    }
}
