
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record PatrolFinalizeRequest(Guid JobId);
