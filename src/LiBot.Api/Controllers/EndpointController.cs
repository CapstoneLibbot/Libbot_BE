using LiBot.Api.Authentication;
using LiBot.Api.Filters;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using LibraryEndpoint = LiBot.Domain.Library.Endpoint;

namespace LiBot.Api.Controllers;

/// <summary>CRUD endpoint trong thư viện với kiểm tra ràng buộc SHELF_ANCHOR và CHARGER/PARK.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.LibraryManagement)]
[Route("api/endpoints")]
[WrapBaseResponse]
public sealed class EndpointController(
    ILibraryResourceService<LibraryEndpoint, EndpointDto> service,
    ILibraryMapService maps,
    IEndpointRepository endpointRepository) : LibraryResourceController<LibraryEndpoint, EndpointDto>(service)
{
    [HttpGet]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public override Task<IActionResult> GetAll(CancellationToken cancellationToken) =>
        base.GetAll(cancellationToken);

    [HttpGet("{id:guid}")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public override Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken) =>
        base.GetById(id, cancellationToken);

    [HttpPost]
    public override async Task<IActionResult> Create([FromBody] EndpointDto dto, CancellationToken cancellationToken)
    {
        try { _ = dto.ToEntity(); }
        catch (ArgumentException exception) { return BadRequest(new { message = exception.Message }); }
        var map = await maps.GetByIdAsync(dto.MapId, cancellationToken);
        if (map is null)
            return NotFound(new { message = "Map was not found." });
        if (!MapBoundsValidator.Contains(map, dto.PositionX, dto.PositionY))
            return BadRequest(new { message = "Endpoint coordinates must be inside the selected map bounds." });
        return await base.Create(dto, cancellationToken);
    }

    [HttpPut("{id:guid}")]
    public override async Task<IActionResult> Update(Guid id, EndpointDto dto, CancellationToken cancellationToken)
    {
        try { _ = dto.ToEntity(); }
        catch (ArgumentException exception) { return BadRequest(new { message = exception.Message }); }
        var map = await maps.GetByIdAsync(dto.MapId, cancellationToken);
        if (map is null)
            return NotFound(new { message = "Map was not found." });
        if (!MapBoundsValidator.Contains(map, dto.PositionX, dto.PositionY))
            return BadRequest(new { message = "Endpoint coordinates must be inside the selected map bounds." });

        if (!dto.IsActive)
        {
            var conflict = await endpointRepository.CheckEndpointInUseAsync(id, cancellationToken);
            if (conflict is not null)
                return Conflict(new { message = conflict });
        }

        return await base.Update(id, dto, cancellationToken);
    }

    [HttpDelete("{id:guid}")]
    public override async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var conflict = await endpointRepository.CheckEndpointInUseAsync(id, cancellationToken);
        if (conflict is not null)
            return Conflict(new { message = conflict });

        return await base.Delete(id, cancellationToken);
    }
}
