using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record InventoryIssueRequest(
    Guid JobId,
    string IssueType,
    string Barcode,
    DateTimeOffset ScannedAt);
