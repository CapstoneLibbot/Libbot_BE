using LiBot.Api.Authentication;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

[ApiController]
[Route("api/robots")]
[Authorize(Policy = AuthPolicies.LibraryManagement)]
public sealed class RobotsController(
    IRobotManagementService service,
    IConfiguration configuration) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<RobotSummaryResponse>>> GetAll(
        [FromQuery] string? provisioningState = null,
        [FromQuery] string? connectionState = null,
        CancellationToken cancellationToken = default) =>
        Ok(await service.GetAllAsync(provisioningState, connectionState, cancellationToken));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<RobotSummaryResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var robot = await service.GetByIdAsync(id, cancellationToken);
        return robot is null ? NotFound() : Ok(robot);
    }

    [HttpPost]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<RobotProvisioningResponse>> Create(
        [FromBody] CreateRobotRequest request,
        CancellationToken cancellationToken)
    {
        var result = await service.CreateAsync(request, BuildEndpointOptions(), cancellationToken);
        if (!result.IsSuccess || result.Value is null)
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });

        return CreatedAtAction(nameof(GetById), new { id = result.Value.Robot.Id }, result.Value);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<RobotSummaryResponse>> Update(
        Guid id,
        [FromBody] UpdateRobotRequest request,
        CancellationToken cancellationToken) =>
        ToActionResult(await service.UpdateAsync(id, request, cancellationToken));

    [HttpPost("{id:guid}/reissue-credentials")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<RobotProvisioningResponse>> ReissueCredentials(
        Guid id,
        CancellationToken cancellationToken) =>
        ToActionResult(await service.ReissueCredentialsAsync(id, BuildEndpointOptions(), cancellationToken));

    [HttpPost("{id:guid}/factory-reset")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<RobotProvisioningResponse>> FactoryReset(
        Guid id,
        CancellationToken cancellationToken) =>
        ToActionResult(await service.FactoryResetAsync(id, BuildEndpointOptions(), cancellationToken));

    [HttpPost("{id:guid}/decommission")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<RobotSummaryResponse>> Decommission(
        Guid id,
        CancellationToken cancellationToken) =>
        ToActionResult(await service.DecommissionAsync(id, cancellationToken));

    private DeviceJsonEndpointOptions BuildEndpointOptions()
    {
        var brokerHost = configuration["RobotMqtt:PublicHost"]
            ?? configuration["RobotMqtt:Host"]
            ?? "localhost";
        var brokerPort = configuration.GetValue<int?>("RobotMqtt:PublicPort")
            ?? configuration.GetValue<int?>("RobotMqtt:Port")
            ?? 1883;
        var brokerUseTls = configuration.GetValue<bool?>("RobotMqtt:PublicUseTls")
            ?? configuration.GetValue<bool?>("RobotMqtt:UseTls")
            ?? false;
        var apiBaseUrl = configuration["LiBot:BackendBaseUrl"];
        if (string.IsNullOrWhiteSpace(apiBaseUrl))
            apiBaseUrl = Request?.Host.HasValue == true
                ? $"{Request.Scheme}://{Request.Host.Value}"
                : "http://localhost:5205";

        return new DeviceJsonEndpointOptions(brokerHost, brokerPort, brokerUseTls, apiBaseUrl);
    }

    private ActionResult<T> ToActionResult<T>(RobotOperationResult<T> result)
    {
        if (result.IsSuccess && result.Value is not null)
            return Ok(result.Value);
        if (result.StatusCode == 404)
            return NotFound();
        return StatusCode(result.StatusCode, new { message = result.ErrorMessage });
    }
}
