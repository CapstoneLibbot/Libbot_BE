using LiBot.Api.Authentication;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Models.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace LiBot.Api.Controllers;

[ApiController]
[Route("api/accounts")]
[Authorize(Policy = AuthPolicies.AdminOnly)]
public sealed class AccountController(IAccountService accounts) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken cancellationToken) =>
        Ok(new BaseResponse<IReadOnlyList<AccountResponse>>(
            await accounts.GetAllAsync(cancellationToken)));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var account = await accounts.GetByIdAsync(id, cancellationToken);
        return account is null
            ? NotFound(BaseResponse<object>.Failure("Không tìm thấy tài khoản."))
            : Ok(new BaseResponse<AccountResponse>(account));
    }

    [HttpPost]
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
    }

    [HttpPut("{id:guid}")]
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
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var currentUserId)
            && currentUserId == id)
            return Conflict(BaseResponse<object>.Failure("Không thể xóa tài khoản Admin đang đăng nhập."));

        return await accounts.DeleteAsync(id, cancellationToken)
            ? NoContent()
            : NotFound(BaseResponse<object>.Failure("Không tìm thấy tài khoản."));
    }
}
