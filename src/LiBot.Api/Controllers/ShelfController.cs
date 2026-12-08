using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Library;
using Microsoft.AspNetCore.Mvc;
using LiBot.Api.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using LibraryEndpoint = LiBot.Domain.Library.Endpoint;
using ShelfDeleteResult = LiBot.Application.Models.Shelf.ShelfDeleteResult;

namespace LiBot.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.LibraryManagement)]
[Route("api/shelves")]
public sealed class ShelfController(
    ILibraryResourceService<Shelf, ShelfDto> service,
    ILibraryResourceService<LibraryEndpoint, EndpointDto> endpoints,
    IShelfService shelfOperations)
    : LibraryResourceController<Shelf, ShelfDto>(service)
{
    [HttpPost]
    public override async Task<IActionResult> Create(ShelfDto dto, CancellationToken cancellationToken)
    {
        if (await endpoints.GetByIdAsync(dto.StartEndpointId, cancellationToken) is null
            || await endpoints.GetByIdAsync(dto.EndEndpointId, cancellationToken) is null)
            return BadRequest(new { message = "Endpoint was not found." });

        return await base.Create(dto, cancellationToken);
    }

    [HttpPut("{id:guid}")]
    public override async Task<IActionResult> Update(Guid id, ShelfDto dto, CancellationToken cancellationToken)
    {
        if (await endpoints.GetByIdAsync(dto.StartEndpointId, cancellationToken) is null
            || await endpoints.GetByIdAsync(dto.EndEndpointId, cancellationToken) is null)
            return BadRequest(new { message = "Endpoint was not found." });

        return await base.Update(id, dto, cancellationToken);
    }

    [HttpDelete("{id:guid}")]
    public override async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            var result = await shelfOperations.DeleteAsync(id, cancellationToken);
            return result switch
            {
                ShelfDeleteResult.Deleted => NoContent(),
                ShelfDeleteResult.NotFound => NotFound(new { message = "Kệ không tồn tại." }),
                ShelfDeleteResult.HasInventoryReferences => Conflict(new
                {
                    message = "Không thể xóa kệ vì sách hoặc báo cáo kiểm kê đang tham chiếu tới tầng của kệ. Hãy chuyển dữ liệu liên quan hoặc ngưng hoạt động kệ."
                }),
                _ => StatusCode(StatusCodes.Status500InternalServerError)
            };
        }
        catch (DbUpdateException)
        {
            return Conflict(new
            {
                message = "Không thể xóa kệ vì dữ liệu khác vẫn đang tham chiếu tới kệ hoặc tầng của kệ."
            });
        }
    }

    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(
        Guid id, StatusUpdateRequest request, CancellationToken cancellationToken)
    {
        var current = await ResourceService.GetByIdAsync(id, cancellationToken);
        if (current is null) return NotFound(new { message = "Shelf was not found." });
        current.Status = request.Status;
        try
        {
            var updated = await ResourceService.UpdateAsync(id, current, cancellationToken);
            return Ok(updated);
        }
        catch (ArgumentException exception) { return BadRequest(new { message = exception.Message }); }
    }
}
