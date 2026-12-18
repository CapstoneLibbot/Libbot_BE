
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public record JobStartRequest(string? ArmLeaseId = null);
