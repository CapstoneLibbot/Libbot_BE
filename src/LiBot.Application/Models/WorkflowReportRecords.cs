using System.Text.Json;
using LiBot.Domain.Enums;

namespace LiBot.Application.Models;

public sealed record ReportPage<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

public sealed record InventoryReportListItem(
    Guid ReportId,
    Guid JobId,
    string? JobName,
    string ScopeType,
    int TotalShelves,
    int TotalBooksScanned,
    int TotalAvailable,
    int TotalMisplaced,
    int TotalMissing,
    DateTime CreatedAtUtc,
    string ScopeContext,
    int TotalTilted,
    int Status);

public sealed record InventoryReportDetailItem(
    Guid Id,
    Guid? BookItemId,
    string? QrCode,
    Guid? ExpectedShelfLevelId,
    string? ExpectedShelf,
    int? ExpectedLevelNumber,
    Guid? DetectedShelfLevelId,
    string? DetectedShelf,
    int? DetectedLevelNumber,
    string Status,
    JsonElement? Result);

public sealed record InventoryReportDetailResponse(
    Guid ReportId,
    Guid JobId,
    string? JobName,
    string ScopeType,
    int TotalShelves,
    int TotalBooksScanned,
    int TotalAvailable,
    int TotalMisplaced,
    int TotalMissing,
    DateTime CreatedAtUtc,
    JsonElement? Data,
    IReadOnlyList<InventoryReportDetailItem> Details,
    string ScopeContext,
    int TotalTilted,
    int Status);

public sealed record PatrolReportListItem(
    Guid ReportId,
    Guid JobId,
    string? JobName,
    PatrolReportStatus Status,
    DateTime CreatedAtUtc);

public sealed record PatrolReportDetailResponse(
    Guid ReportId,
    Guid JobId,
    string? JobName,
    PatrolReportStatus Status,
    DateTime CreatedAtUtc,
    JsonElement? Data);
