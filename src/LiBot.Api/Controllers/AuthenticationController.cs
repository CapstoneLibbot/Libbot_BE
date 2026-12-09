using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using LiBot.Api.Authentication;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Models.Authentication;
using LiBot.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace LiBot.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthenticationController(
    IAuthenticationService authentication,
    IAuthSessionService authSessions,
    IAccountService accounts,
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
                AuthenticationFailureReason.AccountNotFound => "Tên đăng nhập hoặc email không tồn tại.",
                AuthenticationFailureReason.IncorrectPassword => "Mật khẩu không đúng.",
                AuthenticationFailureReason.InactiveAccount => "Tài khoản đã bị vô hiệu hóa hoặc khóa.",
                AuthenticationFailureReason.PasswordNotConfigured => "Tài khoản chưa được cấu hình mật khẩu.",
                AuthenticationFailureReason.UnsupportedRole => "Tài khoản chưa được cấu hình role hợp lệ.",
                _ => "Thông tin đăng nhập không hợp lệ."
            };
            return Unauthorized(BaseResponse<object>.Failure(message));
        }

        var user = result.User!;
        var now = DateTime.UtcNow;
        RefreshTokenIssue refreshToken;
        try
        {
            refreshToken = await authSessions.IssueAsync(
                user.Id,
                now,
                now.AddDays(options.Value.RefreshTokenExpirationDays),
                cancellationToken);
        }
        catch (DbException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                BaseResponse<object>.Failure("Could not save the login session."));
        }
        catch (DbUpdateException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                BaseResponse<object>.Failure("Could not save the login session."));
        }
        catch (TimeoutException)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout,
                BaseResponse<object>.Failure("Saving the login session timed out."));
        }

        return Ok(new BaseResponse<object>(CreateTokenResponse(
            user, refreshToken.SessionId, refreshToken.Token, refreshToken.ExpiresAtUtc, now)));
    }

    [AllowAnonymous]
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh(
        [FromBody] RefreshTokenRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
            return Unauthorized(BaseResponse<object>.Failure("Refresh token is invalid or expired."));

        var now = DateTime.UtcNow;
        RefreshTokenRotation? rotation;
        try
        {
            rotation = await authSessions.RotateAsync(
                request.RefreshToken,
                now,
                now.AddDays(options.Value.RefreshTokenExpirationDays),
                cancellationToken);
        }
        catch (DbException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                BaseResponse<object>.Failure("Could not refresh the login session."));
        }
        catch (DbUpdateException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                BaseResponse<object>.Failure("Could not refresh the login session."));
        }
        catch (TimeoutException)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout,
                BaseResponse<object>.Failure("Refreshing the login session timed out."));
        }

        if (rotation is null)
            return Unauthorized(BaseResponse<object>.Failure("Refresh token is invalid or expired."));

        return Ok(new BaseResponse<object>(CreateTokenResponse(
            rotation.User,
            rotation.SessionId,
            rotation.RefreshToken,
            rotation.RefreshTokenExpiresAtUtc,
            now)));
    }

    private object CreateTokenResponse(
        AuthenticatedUser user,
        Guid sessionId,
        string refreshToken,
        DateTime refreshTokenExpiresAtUtc,
        DateTime now)
    {
        var jwt = options.Value;
        var expires = now.AddMinutes(jwt.ExpirationMinutes);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim("sid", sessionId.ToString("D")),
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

        return new
        {
            accessToken = new JwtSecurityTokenHandler().WriteToken(token),
            refreshToken,
            tokenType = "Bearer",
            expiresAtUtc = expires,
            refreshTokenExpiresAtUtc,
            user = new
            {
                id = user.Id,
                user.Email,
                user.Username,
                user.FullName,
                role = user.Role
            }
        };
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId is null)
            return Unauthorized(BaseResponse<object>.Failure("Không xác định được tài khoản hiện tại."));

        var account = await accounts.GetByIdAsync(userId.Value, cancellationToken);
        return account is null
            ? NotFound(BaseResponse<object>.Failure("Không tìm thấy tài khoản hiện tại."))
            : Ok(new BaseResponse<AccountResponse>(account));
    }

    [Authorize]
    [HttpPut("me")]
    public async Task<IActionResult> UpdateMe(
        [FromBody] AccountProfileUpdateRequest request,
        CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId is null)
            return Unauthorized(BaseResponse<object>.Failure("Không xác định được tài khoản hiện tại."));

        try
        {
            var currentAccount = await accounts.GetByIdAsync(userId.Value, cancellationToken);
            if (currentAccount is null)
                return NotFound(BaseResponse<object>.Failure("Không tìm thấy tài khoản hiện tại."));

            if (!Enum.TryParse<Role>(currentAccount.Role, true, out var role)
                || !Enum.TryParse<AccountStatus>(currentAccount.Status, true, out var status))
                return Conflict(BaseResponse<object>.Failure("Vai trò hoặc trạng thái tài khoản không hợp lệ."));

            var updatedAccount = await accounts.UpdateAsync(
                userId.Value,
                new AccountUpdateRequest(
                    request.Email,
                    request.FullName,
                    role,
                    request.Username,
                    request.Phone,
                    Status: status),
                cancellationToken);

            return updatedAccount is null
                ? NotFound(BaseResponse<object>.Failure("Không tìm thấy tài khoản hiện tại."))
                : Ok(new BaseResponse<AccountResponse>(updatedAccount));
        }
        catch (ArgumentException exception)
        {
            return BadRequest(BaseResponse<object>.Failure(exception.Message));
        }
        catch (InvalidOperationException exception)
        {
            return Conflict(BaseResponse<object>.Failure(exception.Message));
        }
        catch (DbException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                BaseResponse<object>.Failure("Không thể truy cập cơ sở dữ liệu tài khoản."));
        }
        catch (DbUpdateException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                BaseResponse<object>.Failure("Không thể cập nhật tài khoản trong cơ sở dữ liệu."));
        }
    }

    [Authorize]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        if (Guid.TryParse(User.FindFirstValue("sid"), out var sessionId))
            await authSessions.RevokeSessionAsync(sessionId, DateTime.UtcNow, cancellationToken);

        return Ok(BaseResponse<object>.SuccessMessage(
            "Logged out. Remove the access and refresh tokens from the client."));
    }

    private Guid? GetCurrentUserId()
    {
        var idClaim = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        return Guid.TryParse(idClaim, out var userId) ? userId : null;
    }
}
