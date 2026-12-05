using Microsoft.AspNetCore.Mvc;
using LiBot.Api.Authentication;
using Microsoft.AspNetCore.Authorization;

namespace LiBot.Api.Controllers;

/// <summary>Quản lý lịch chạy workflow.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.LibraryManagement)]
[Route("api/workflows/schedules")]
public class ScheduleController(IScheduleService schedules) : ControllerBase
{
    /// <summary>Lấy toàn bộ lịch chạy workflow.</summary>
    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] Guid? workflowId,
        CancellationToken cancellationToken) =>
        Ok(await schedules.GetAllAsync(workflowId, cancellationToken));

    /// <summary>Lấy chi tiết lịch chạy theo ID.</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var schedule = await schedules.GetByIdAsync(id, cancellationToken);
        return schedule is null ? NotFound() : Ok(schedule);
    }

    /// <summary>Tạo lịch chạy workflow.</summary>
    [HttpPost]
    public async Task<IActionResult> Create(ScheduleWriteRequest request, CancellationToken cancellationToken)
    {
        var schedule = await schedules.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = schedule.Id }, schedule);
    }

    /// <summary>Cập nhật lịch chạy theo ID.</summary>
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, ScheduleWriteRequest request, CancellationToken cancellationToken)
    {
        var schedule = await schedules.UpdateAsync(id, request, cancellationToken);
        return schedule is null ? NotFound() : Ok(schedule);
    }

    /// <summary>Xóa lịch chạy theo ID.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        return await schedules.DeleteAsync(id, cancellationToken) ? NoContent() : NotFound();
    }
}
