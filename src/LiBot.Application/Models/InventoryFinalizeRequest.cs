
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record InventoryFinalizeRequest(Guid JobId, string? ShelfCode = null,
    string? ScopeType = null, string? ReportType = null);
