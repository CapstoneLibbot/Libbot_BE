using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record BookSearchItem(
    Guid BookId,
    string Isbn,
    string Title,
    string Author,
    string? Category,
    int AvailableCopies,
    string? Image);

public sealed record DispatchBookOption(
    Guid Id,
    string Title,
    int AvailableCount,
    int MappedAvailableCount,
    string? ShelfName,
    bool IsReadyOnMap,
    string? UnavailableReason);

public sealed record DispatchBooksPageResponse(
    IReadOnlyList<DispatchBookOption> Items,
    int Page,
    int PageSize,
    int TotalCount,
    bool HasMore);

public sealed record BookTargetResolution(
    string BookTitle,
    string ShelfName,
    int LevelNumber,
    NavigationEndpoint Endpoint);
