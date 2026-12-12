using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record InventoryIssueRequest(
    Guid JobId,
    [property: JsonPropertyName("execution_mode")] string ExecutionMode,
    string IssueType,
    string Barcode,
    DateTimeOffset ScannedAt);
