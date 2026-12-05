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
using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;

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
        if (string.IsNullOrWhiteSpace(request.EmailOrUsername))
            return BadRequest(BaseResponse<object>.Failure("Email hoặc username là bắt buộc."));
        if (string.IsNullOrWhiteSpace(request.Password))
            return BadRequest(BaseResponse<object>.Failure("Mật khẩu là bắt buộc."));
        if (request.EmailOrUsername.Contains('@')
            && !new EmailAddressAttribute().IsValid(request.EmailOrUsername))
            return BadRequest(BaseResponse<object>.Failure("Email không đúng định dạng."));

        AuthenticationResult result;
        try
        {
            result = await authentication.AuthenticateAsync(
                request.EmailOrUsername, request.Password, cancellationToken);
        }
        catch (DbException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                BaseResponse<object>.Failure("Không thể kết nối cơ sở dữ liệu để xác thực tài khoản."));
        }
        catch (DbUpdateException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                BaseResponse<object>.Failure("Không thể cập nhật trạng thái đăng nhập trong cơ sở dữ liệu."));
        }
        catch (TimeoutException)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout,
                BaseResponse<object>.Failure("Xác thực tài khoản quá thời gian chờ cơ sở dữ liệu."));
        }

        if (!result.Succeeded)
        {
            var message = result.FailureReason switch
            {
                AuthenticationFailureReason.AccountNotFound => "Email hoặc username không tồn tại.",
                AuthenticationFailureReason.IncorrectPassword => "Mật khẩu không đúng.",
                AuthenticationFailureReason.InactiveAccount => "Tài khoản đã bị vô hiệu hóa hoặc khóa.",
                AuthenticationFailureReason.PasswordNotConfigured => "Tài khoản chưa được cấu hình mật khẩu.",
                AuthenticationFailureReason.UnsupportedRole => "Tài khoản chưa được cấu hình role hợp lệ.",
                _ => "Thông tin đăng nhập không hợp lệ."
            };
            return Unauthorized(BaseResponse<object>.Failure(message));
        }

        var user = result.User!;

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

        try
        {
            await authentication.CreateSessionAsync(sessionId, user.Id, expires, cancellationToken);
        }
        catch (DbException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                BaseResponse<object>.Failure("Không thể lưu phiên đăng nhập. Kiểm tra kết nối database và migration AUTH_SESSION."));
        }
        catch (DbUpdateException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                BaseResponse<object>.Failure("Không thể lưu phiên đăng nhập. Kiểm tra kết nối database và migration AUTH_SESSION."));
        }
        catch (TimeoutException)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout,
                BaseResponse<object>.Failure("Lưu phiên đăng nhập quá thời gian chờ cơ sở dữ liệu."));
        }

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
