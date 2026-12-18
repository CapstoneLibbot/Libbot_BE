using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record PatrolActionRequest(
    Guid JobId,
    string Action,
    JsonElement Payload,
    string IdempotencyKey);
