
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record ArmRuntimeResponse(string LeaseId, DateTimeOffset ExpiresAt);
