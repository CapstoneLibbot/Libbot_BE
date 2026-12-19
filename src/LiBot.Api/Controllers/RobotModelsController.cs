using LiBot.Api.Authentication;
using LiBot.Api.Filters;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

[ApiController]
[Route("api/robot-models")]
[Authorize(Policy = AuthPolicies.LibraryManagement)]
[WrapBaseResponse]
public sealed class RobotModelsController(IRobotModelService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<RobotModelResponse>>> GetAll(
        [FromQuery] bool includeInactive = false,
        CancellationToken cancellationToken = default) =>
        Ok(await service.GetAllAsync(includeInactive, cancellationToken));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<RobotModelResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var model = await service.GetByIdAsync(id, cancellationToken);
        return model is null ? NotFound() : Ok(model);
    }

    [HttpPost]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<RobotModelResponse>> Create(
        [FromBody] RobotModelUpsertRequest request,
        CancellationToken cancellationToken)
    {
        var result = await service.CreateAsync(request, cancellationToken);
        if (!result.IsSuccess || result.Value is null)
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });

        return CreatedAtAction(nameof(GetById), new { id = result.Value.Id }, result.Value);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<RobotModelResponse>> Update(
        Guid id,
        [FromBody] RobotModelUpsertRequest request,
        CancellationToken cancellationToken)
    {
        var result = await service.UpdateAsync(id, request, cancellationToken);
        if (!result.IsSuccess || result.Value is null)
            return result.StatusCode == 404
                ? NotFound()
                : StatusCode(result.StatusCode, new { message = result.ErrorMessage });

        return Ok(result.Value);
    }
}
