using LiBot.Application.Models;
using System.Text.Json;

namespace LiBot.Application.Interfaces;

public interface IInventoryWorkflowRepository
{
    Task InitializeReportAsync(Guid jobId, JsonElement shelves, CancellationToken cancellationToken) => Task.CompletedTask;
    Task FinalizeDetailStatusesAsync(Guid jobId, bool succeeded, CancellationToken cancellationToken) => Task.CompletedTask;
    Task<IReadOnlyList<InventoryShelfScopeRecord>> ResolveScopeAsync(
        Guid floorId,
        Guid? mapId,
        IReadOnlyCollection<Guid> targetShelfIds,
        CancellationToken cancellationToken);

    Task<InventoryShelfScopeRecord?> GetShelfScopeAsync(Guid shelfId, CancellationToken cancellationToken);

    Task<bool> IsShelfInJobScopeAsync(Guid jobId, Guid shelfId, CancellationToken cancellationToken) => Task.FromResult(true);

    Task<IReadOnlyList<InventoryShelfScopeRecord>?> GetJobShelfSnapshotAsync(Guid jobId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<InventoryShelfScopeRecord>?>(null);

    Task<IReadOnlyList<InventoryBookItemRecord>> GetBookItemsAsync(
        IReadOnlyCollection<Guid> shelfLevelIds,
        IReadOnlyCollection<string> qrCodes,
        CancellationToken cancellationToken);

    Task<int> UpdateBookItemsAsync(
        IReadOnlyCollection<InventoryBookItemUpdate> updates,
        CancellationToken cancellationToken);

    Task<Guid> AppendJobStepDataAsync(Guid jobId, string eventType, string? data, CancellationToken cancellationToken);

    Task<Guid> SaveShelfScanAsync(Guid jobId, string data, IReadOnlyList<VerifiedInventoryBookItem> verified,
        IReadOnlyList<InventoryQrScanItem> scans, CancellationToken cancellationToken) =>
        AppendJobStepDataAsync(jobId, "INVENTORY_SCAN", data, cancellationToken);

    async Task<int> SaveShelfScanAndUpdateAsync(Guid jobId, string data, IReadOnlyList<VerifiedInventoryBookItem> verified,
        IReadOnlyList<InventoryQrScanItem> scans, IReadOnlyCollection<InventoryBookItemUpdate> updates,
        CancellationToken cancellationToken)
    {
        var affected = await UpdateBookItemsAsync(updates, cancellationToken);
        await SaveShelfScanAsync(jobId, data, verified, scans, cancellationToken);
        return affected;
    }

    Task<int> ReviewReportItemsAsync(
        Guid jobId,
        InventoryReportReviewItemsRequest request,
        CancellationToken cancellationToken) => Task.FromResult(0);

    Task<IReadOnlyList<string?>> GetJobEventDataAsync(
        Guid jobId,
        string eventType,
        CancellationToken cancellationToken);

    Task<Guid> SaveInventoryReportAsync(
        Guid jobId,
        string scopeType,
        int totalShelves,
        int totalBooksScanned,
        int totalAvailable,
        int totalMisplaced,
        int totalMissing,
        string data,
        CancellationToken cancellationToken);

    Task<InventoryReportRecord?> GetInventoryReportAsync(Guid jobId, CancellationToken cancellationToken);
}
