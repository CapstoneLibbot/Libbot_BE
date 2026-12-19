using LiBot.Api.Authentication;
using LiBot.Api.Filters;
using LiBot.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
[Route("api/reports")]
[WrapBaseResponse]
public sealed class WorkflowReportsController(IWorkflowReportsRepository reports) : ControllerBase
{
    [HttpGet("inventory")]
    public async Task<IActionResult> GetInventoryReports(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] Guid? robotId = null,
        [FromQuery] Guid? mapId = null,
        [FromQuery] Guid? floorId = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        if (page < 1 || pageSize < 1)
            return BadRequest(new { message = "page and pageSize must be positive." });

        return Ok(await reports.GetInventoryReportsAsync(
            page, Math.Min(pageSize, 100), cancellationToken, robotId, mapId, floorId, fromUtc, toUtc));
    }

    [HttpGet("inventory/{reportId:guid}")]
    public async Task<IActionResult> GetInventoryReport(
        Guid reportId, CancellationToken cancellationToken)
    {
        if (reportId == Guid.Empty)
            return BadRequest(new { message = "A valid reportId is required." });
        var report = await reports.GetInventoryReportAsync(reportId, cancellationToken);
        return report is null ? NotFound(new { message = "Inventory report not found." }) : Ok(report);
    }

    [HttpGet("patrol")]
    public async Task<IActionResult> GetPatrolReports(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] Guid? robotId = null,
        [FromQuery] Guid? mapId = null,
        [FromQuery] Guid? floorId = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        if (page < 1 || pageSize < 1)
            return BadRequest(new { message = "page and pageSize must be positive." });

        return Ok(await reports.GetPatrolReportsAsync(
            page, Math.Min(pageSize, 100), cancellationToken, robotId, mapId, floorId, fromUtc, toUtc));
    }

    [HttpGet("patrol/{reportId:guid}")]
    public async Task<IActionResult> GetPatrolReport(
        Guid reportId, CancellationToken cancellationToken)
    {
        if (reportId == Guid.Empty)
            return BadRequest(new { message = "A valid reportId is required." });
        var report = await reports.GetPatrolReportAsync(reportId, cancellationToken);
        return report is null ? NotFound(new { message = "Patrol report not found." }) : Ok(report);
    }
}
