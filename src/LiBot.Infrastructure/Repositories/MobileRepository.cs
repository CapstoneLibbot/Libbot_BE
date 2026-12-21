using LiBot.Application.Common;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Library;
using LiBot.Domain.Robot;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

public sealed class MobileRepository(LiBotDbContext db) : IMobileRepository
{
    public Task<bool> RobotExistsAsync(Guid robotId, CancellationToken cancellationToken) =>
        db.Robots.AsNoTracking().AnyAsync(r => r.Id == robotId, cancellationToken);

    public Task<MobileRobotBrief?> GetRobotBriefAsync(Guid robotId, CancellationToken cancellationToken) =>
        db.Robots.AsNoTracking()
            .Where(r => r.Id == robotId)
            .Select(r => new MobileRobotBrief(
                r.Id,
                r.Name,
                r.ProvisioningState,
                r.ConnectionState,
                r.LocalizationState,
                r.ReportedActiveMapId,
                r.DesiredActiveMapId))
            .FirstOrDefaultAsync(cancellationToken);

    public Task<string?> GetRobotNameAsync(Guid robotId, CancellationToken cancellationToken) =>
        db.Robots.AsNoTracking()
            .Where(r => r.Id == robotId)
            .Select(r => (string?)r.Name)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<MobilePairedDeviceInfo?> GetLatestPairedDeviceAsync(Guid robotId, CancellationToken cancellationToken) =>
        db.MobileDevices.AsNoTracking()
            .Where(d => d.RobotId == robotId && d.RevokedAtUtc == null && d.PairedAtUtc != null && d.SecretHash != null)
            .OrderByDescending(d => d.PairedAtUtc)
            .Select(d => new MobilePairedDeviceInfo(d.Id, d.DeviceName, d.PairedAtUtc))
            .FirstOrDefaultAsync(cancellationToken);

    public Task<MobileDevice?> GetLatestPendingPairingAsync(Guid robotId, CancellationToken cancellationToken) =>
        db.MobileDevices
            .Where(d => d.RobotId == robotId && d.RevokedAtUtc == null && d.PairedAtUtc == null)
            .OrderByDescending(d => d.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task AddMobileDeviceAsync(MobileDevice device, CancellationToken cancellationToken) =>
        await db.MobileDevices.AddAsync(device, cancellationToken);

    public async Task<IReadOnlyList<MobileDevice>> GetActiveMobileDevicesForRobotAsync(Guid robotId, CancellationToken cancellationToken) =>
        await db.MobileDevices
            .Where(d => d.RobotId == robotId && d.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<MobileDevice>> GetValidPendingPairingsAsync(DateTime nowUtc, CancellationToken cancellationToken) =>
        await db.MobileDevices
            .Where(d => d.RevokedAtUtc == null && d.PairedAtUtc == null && d.PairingCodeHash != null && d.PairingExpiresAtUtc > nowUtc)
            .OrderByDescending(d => d.CreatedAtUtc)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<MobileDevice>> GetOtherActiveDevicesAsync(
        Guid robotId,
        Guid excludeDeviceId,
        CancellationToken cancellationToken) =>
        await db.MobileDevices
            .Where(d => d.RobotId == robotId && d.Id != excludeDeviceId && d.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);

    public Task<MobileDevice?> GetMobileDeviceByIdAsync(Guid deviceId, CancellationToken cancellationToken) =>
        db.MobileDevices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken);

    public Task<bool> IsMobileDeviceActiveAsync(Guid deviceId, Guid robotId, CancellationToken cancellationToken) =>
        db.MobileDevices.AsNoTracking().AnyAsync(
            d => d.Id == deviceId && d.RobotId == robotId && d.RevokedAtUtc == null && d.PairedAtUtc != null,
            cancellationToken);

    public Task<MobileMapFloorInfo?> GetMapFloorInfoAsync(Guid mapId, CancellationToken cancellationToken) =>
        (from m in db.Maps.AsNoTracking()
         join f in db.Floors.AsNoTracking() on m.FloorId equals f.Id
         where m.Id == mapId
         select new MobileMapFloorInfo(m.Name, f.Id, f.Name))
            .FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> GetMapFloorIdAsync(Guid mapId, CancellationToken cancellationToken) =>
        db.Maps.AsNoTracking()
            .Where(m => m.Id == mapId)
            .Select(m => (Guid?)m.FloorId)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Endpoint>> GetActiveEndpointsOnMapAsync(Guid mapId, CancellationToken cancellationToken) =>
        await db.Endpoints.AsNoTracking()
            .Where(ep => ep.MapId == mapId && ep.IsActive)
            .OrderBy(ep => ep.Name)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Zone>> GetActiveZonesOnMapAsync(Guid mapId, CancellationToken cancellationToken) =>
        await db.Zones.AsNoTracking()
            .Where(z => z.MapId == mapId && z.IsActive)
            .OrderBy(z => z.Name)
            .ToListAsync(cancellationToken);

    public async Task<MobileGuidanceWorkflowIds> GetGuidanceWorkflowIdsAsync(CancellationToken cancellationToken)
    {
        var workflows = await db.Workflows.AsNoTracking()
            .Where(w => w.Status == WorkflowStatus.Active
                        && (w.Code == "SEARCH_AND_GUIDE_TO_BOOK" || w.Code == "SEARCH_AND_GUIDE_TO_FACILITY"))
            .Select(w => new { w.Id, w.Code })
            .ToListAsync(cancellationToken);

        return new MobileGuidanceWorkflowIds(
            workflows.FirstOrDefault(w => w.Code == "SEARCH_AND_GUIDE_TO_BOOK")?.Id,
            workflows.FirstOrDefault(w => w.Code == "SEARCH_AND_GUIDE_TO_FACILITY")?.Id);
    }

    public async Task<IReadOnlyList<MobileBookCandidate>> GetBookCandidatesAsync(
        Guid? categoryId,
        string? categoryName,
        Guid? readyMapId,
        CancellationToken cancellationToken)
    {
        var booksQuery =
            from book in db.Books.AsNoTracking()
            join cat in db.BookCategories.AsNoTracking() on book.CategoryId equals cat.Id into cats
            from cat in cats.DefaultIfEmpty()
            select new { Book = book, CategoryName = cat != null ? cat.Name : null };

        if (categoryId.HasValue && categoryId.Value != Guid.Empty)
            booksQuery = booksQuery.Where(x => x.Book.CategoryId == categoryId.Value);

        if (!string.IsNullOrWhiteSpace(categoryName) && !string.Equals(categoryName.Trim(), "All", StringComparison.OrdinalIgnoreCase))
        {
            var catTerm = categoryName.Trim();
            booksQuery = booksQuery.Where(x => x.CategoryName != null && x.CategoryName == catTerm);
        }

        if (readyMapId is Guid mapId)
        {
            booksQuery = booksQuery.Where(x =>
                (from copy in db.BookItems.AsNoTracking()
                 where copy.BookId == x.Book.Id && copy.Status == BookItemStatus.Available
                 join level in db.ShelfLevels.AsNoTracking() on copy.CurrentShelfLevelId equals level.Id
                 join shelf in db.Shelves.AsNoTracking() on level.ShelfId equals shelf.Id
                 join anchor in db.ShelfAnchors.AsNoTracking() on shelf.Id equals anchor.ShelfId
                 join ep in db.Endpoints.AsNoTracking() on anchor.StartEndpointId equals ep.Id
                 where ep.IsActive && ep.MapId == mapId
                 select copy.Id).Any());
        }

        return await booksQuery
            .OrderBy(x => x.Book.Title)
            .Select(x => new MobileBookCandidate(
                x.Book.Id,
                x.Book.Isbn,
                x.Book.Title,
                x.Book.Author,
                x.CategoryName,
                x.Book.Image))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<MobileBookLocation>> GetAvailableBookLocationsAsync(
        IReadOnlyList<Guid> bookIds,
        CancellationToken cancellationToken)
    {
        if (bookIds.Count == 0)
            return [];

        return await (
            from copy in db.BookItems.AsNoTracking()
            where bookIds.Contains(copy.BookId) && copy.Status == BookItemStatus.Available
            join level in db.ShelfLevels.AsNoTracking() on copy.CurrentShelfLevelId equals level.Id into levels
            from level in levels.DefaultIfEmpty()
            join shelf in db.Shelves.AsNoTracking() on level.ShelfId equals shelf.Id into shelves
            from shelf in shelves.DefaultIfEmpty()
            join aisle in db.Aisles.AsNoTracking() on shelf.AisleId equals aisle.Id into aisles
            from aisle in aisles.DefaultIfEmpty()
            join floor in db.Floors.AsNoTracking() on aisle.FloorId equals floor.Id into floors
            from floor in floors.DefaultIfEmpty()
            join anchor in db.ShelfAnchors.AsNoTracking() on shelf.Id equals anchor.ShelfId into anchors
            from anchor in anchors.DefaultIfEmpty()
            join ep in db.Endpoints.AsNoTracking().Where(e => e.IsActive)
                on anchor.StartEndpointId equals ep.Id into endpoints
            from ep in endpoints.DefaultIfEmpty()
            select new MobileBookLocation(
                copy.BookId,
                floor != null ? (Guid?)floor.Id : null,
                floor != null ? floor.Name : null,
                shelf != null ? shelf.Name : null,
                level != null ? (int?)level.LevelNumber : null,
                ep != null ? (Guid?)ep.Id : null,
                ep != null ? (Guid?)ep.MapId : null))
            .ToListAsync(cancellationToken);
    }

    public async Task<(IReadOnlyList<MobileFacilityItem> Items, int TotalCount)> SearchFacilitiesAsync(
        Guid? targetFloorId,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query =
            from ep in db.Endpoints.AsNoTracking()
            join map in db.Maps.AsNoTracking() on ep.MapId equals map.Id
            join floor in db.Floors.AsNoTracking() on map.FloorId equals floor.Id
            where ep.IsActive && ep.EndpointType == "WAYPOINT" && map.Status == MapStatus.READY
            select new { Endpoint = ep, Map = map, Floor = floor };

        if (targetFloorId.HasValue && targetFloorId.Value != Guid.Empty)
            query = query.Where(x => x.Floor.Id == targetFloorId.Value);

        var candidates = await query
            .OrderBy(x => x.Floor.FloorNumber)
            .ThenBy(x => x.Endpoint.Name)
            .Select(x => new MobileFacilityItem(
                x.Endpoint.Id,
                x.Endpoint.Name,
                x.Floor.Id,
                x.Floor.Name,
                x.Map.Id))
            .ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var normalizedSearch = SearchTextNormalizer.Normalize(search);
            candidates = candidates
                .Where(x => SearchTextNormalizer.Normalize(x.Name).Contains(normalizedSearch, StringComparison.Ordinal))
                .ToList();
        }

        var totalCount = candidates.Count;
        var items = candidates
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        return (items, totalCount);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) =>
        db.SaveChangesAsync(cancellationToken);
}
