
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record InventoryFinalizeRequest(Guid JobId, [property: JsonPropertyName("execution_mode")] string ExecutionMode, string? ShelfCode = null,
    string? ScopeType = null, string? ReportType = null);
