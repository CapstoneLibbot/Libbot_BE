using LiBot.Api.Authentication;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Models.Authentication;
using LiBot.Domain.Enums;
using LiBot.Domain.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Api.Controllers;

[ApiController]
[Route("api/accounts")]
[Authorize]
public sealed class AccountController(IAccountService accounts) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<BaseResponse<AccountListResponse>>> GetAll(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery] Role? role = null,
        [FromQuery] AccountStatus? status = null,
        [FromQuery] string sortBy = "email",
        [FromQuery] string sortOrder = "asc",
        CancellationToken cancellationToken = default)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue)
            return BadRequest(BaseResponse<object>.Failure(
                "page phải lớn hơn hoặc bằng 1 và pageSize phải từ 1 đến 100."));
        if (!new[] { "email", "fullname", "username", "role", "status", "created", "createdatutc" }
                .Contains(sortBy.ToLowerInvariant()))
            return BadRequest(BaseResponse<object>.Failure(
                "sortBy phải là email, fullName, username, role, status hoặc created."));
        if (!new[] { "asc", "desc" }.Contains(sortOrder.ToLowerInvariant()))
            return BadRequest(BaseResponse<object>.Failure("sortOrder phải là asc hoặc desc."));
        if (role.HasValue && !Enum.IsDefined(typeof(Role), role.Value))
            return BadRequest(BaseResponse<object>.Failure(
                "role phải là Admin (1) hoặc Librarian (2)."));
        if (status.HasValue && !Enum.IsDefined(typeof(AccountStatus), status.Value))
            return BadRequest(BaseResponse<object>.Failure(
                "status phải là Active (1) hoặc Inactive (2)."));

        var response = await accounts.GetAllAsync(
            new AccountQuery(page, pageSize, search, role, status, sortBy, sortOrder),
            cancellationToken);
        return Ok(new BaseResponse<AccountListResponse>(response));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (!User.IsInRole(AuthRoles.Admin) && !IsCurrentUser(id))
            return StatusCode(StatusCodes.Status403Forbidden,
                BaseResponse<object>.Failure("Chỉ được xem thông tin tài khoản của chính mình."));

        var account = await accounts.GetByIdAsync(id, cancellationToken);
        return account is null
            ? NotFound(BaseResponse<object>.Failure("Không tìm thấy tài khoản."))
            : Ok(new BaseResponse<AccountResponse>(account));
    }

    [HttpPost]
    [AllowAnonymous]
    public async Task<IActionResult> Create(
        [FromBody] AccountCreateRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var account = await accounts.CreateAsync(request, cancellationToken);
            return CreatedAtAction(nameof(GetById), new { id = account.Id },
                new BaseResponse<AccountResponse>(account));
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
                BaseResponse<object>.Failure("Không thể lưu tài khoản vào cơ sở dữ liệu."));
        }
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] AccountUpdateRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var account = await accounts.UpdateAsync(id, request, cancellationToken);
            return account is null
                ? NotFound(BaseResponse<object>.Failure("Không tìm thấy tài khoản."))
                : Ok(new BaseResponse<AccountResponse>(account));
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

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (IsCurrentUser(id))
            return Conflict(BaseResponse<object>.Failure("Không thể xóa tài khoản Admin đang đăng nhập."));

        return await accounts.DeleteAsync(id, cancellationToken)
            ? Ok(BaseResponse<object>.SuccessMessage("Account deleted successfully."))
            : NotFound(BaseResponse<object>.Failure("Không tìm thấy tài khoản."));
    }

    private bool IsCurrentUser(Guid id)
    {
        var currentUserIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        return Guid.TryParse(currentUserIdClaim, out var currentUserId)
            && currentUserId == id;
    }
}
