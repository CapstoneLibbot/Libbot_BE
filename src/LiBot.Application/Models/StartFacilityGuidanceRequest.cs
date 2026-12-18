using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record StartFacilityGuidanceRequest(
    string? Query = null,
    Guid RobotId = default,
    string? BackendBaseUrl = null,
    Guid? FacilityId = null,
    string? ArmLeaseId = null);
