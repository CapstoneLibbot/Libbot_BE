using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Workflow;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

public sealed class BookGuidanceRepository(LiBotDbContext db) : IBookGuidanceRepository
{
    public async Task<BookSearchResponse> SearchTitlesAsync(
        string query,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var term = query.Trim();
        var booksQuery =
            from book in db.Books.AsNoTracking()
            join bookCategory in db.BookCategories.AsNoTracking() on book.CategoryId equals bookCategory.Id into categories
            from bookCategory in categories.DefaultIfEmpty()
            where EF.Functions.Like(book.Title, $"%{term}%")
            select new { Book = book, CategoryName = bookCategory == null ? null : bookCategory.Name };

        var totalCount = await booksQuery.CountAsync(cancellationToken);
        var books = await booksQuery
            .OrderBy(item => item.Book.Title)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(item => new BookSearchItem(
                item.Book.Id, item.Book.Isbn, item.Book.Title, item.Book.Author, item.CategoryName,
                db.BookItems.Count(bookItem => bookItem.BookId == item.Book.Id && bookItem.Status == BookItemStatus.Available),
                item.Book.Image))
            .ToListAsync(cancellationToken);

        return new BookSearchResponse(books, page, pageSize, totalCount,
            (int)Math.Ceiling(totalCount / (double)pageSize));
    }

    public async Task<DispatchBooksPageResponse> GetDispatchBooksAsync(
        Guid mapId,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var mapFloorId = await db.Maps.AsNoTracking()
            .Where(m => m.Id == mapId)
            .Select(m => (Guid?)m.FloorId)
            .FirstOrDefaultAsync(cancellationToken);

        var booksQuery = db.Books.AsNoTracking()
            .Where(book => db.BookItems.Any(bi =>
                bi.BookId == book.Id && bi.Status == BookItemStatus.Available));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            booksQuery = booksQuery.Where(book => EF.Functions.Like(book.Title, $"%{term}%"));
        }

        var totalCount = await booksQuery.CountAsync(cancellationToken);
        var pagedBooks = await booksQuery
            .OrderBy(book => book.Title)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(book => new { book.Id, book.Title })
            .ToListAsync(cancellationToken);

        var bookIds = pagedBooks.Select(b => b.Id).ToList();
        var itemLocations = bookIds.Count == 0
            ? []
            : await (
                from copy in db.BookItems.AsNoTracking()
                where bookIds.Contains(copy.BookId) && copy.Status == BookItemStatus.Available
                join level in db.ShelfLevels.AsNoTracking() on copy.CurrentShelfLevelId equals level.Id into levels
                from level in levels.DefaultIfEmpty()
                join shelf in db.Shelves.AsNoTracking() on level.ShelfId equals shelf.Id into shelves
                from shelf in shelves.DefaultIfEmpty()
                join aisle in db.Aisles.AsNoTracking() on shelf.AisleId equals aisle.Id into aisles
                from aisle in aisles.DefaultIfEmpty()
                join anchor in db.ShelfAnchors.AsNoTracking() on shelf.Id equals anchor.ShelfId into anchors
                from anchor in anchors.DefaultIfEmpty()
                join endpoint in db.Endpoints.AsNoTracking().Where(ep => ep.IsActive && ep.MapId == mapId)
                    on anchor.StartEndpointId equals endpoint.Id into endpoints
                from endpoint in endpoints.DefaultIfEmpty()
                select new
                {
                    copy.BookId,
                    FloorId = aisle != null ? (Guid?)aisle.FloorId : null,
                    ShelfName = shelf != null ? shelf.Name : null,
                    HasMappedEndpoint = endpoint != null
                })
                .ToListAsync(cancellationToken);

        var grouped = itemLocations.GroupBy(x => x.BookId).ToDictionary(g => g.Key, g => g.ToList());
        var items = new List<DispatchBookOption>(pagedBooks.Count);
        foreach (var b in pagedBooks)
        {
            grouped.TryGetValue(b.Id, out var locs);
            locs ??= [];
            var mapped = locs.Where(l => l.HasMappedEndpoint).ToList();
            var onSameFloor = mapFloorId.HasValue
                ? locs.Any(l => l.FloorId == mapFloorId.Value)
                : locs.Count > 0;
            var shelfName = mapped.Select(m => m.ShelfName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))
                ?? locs.Select(l => l.ShelfName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            var isReady = mapped.Count > 0;
            string? reason = isReady
                ? null
                : onSameFloor
                    ? "Kệ chưa gắn bản đồ"
                    : "Sách ở tầng khác";

            items.Add(new DispatchBookOption(
                b.Id,
                b.Title,
                locs.Count,
                mapped.Count,
                shelfName,
                isReady,
                reason));
        }

        return new DispatchBooksPageResponse(
            items,
            page,
            pageSize,
            totalCount,
            page * pageSize < totalCount);
    }

    public async Task<BookSearchResponse> SearchAsync(
        string? query,
        string? category,
        bool exact,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var booksQuery =
            from book in db.Books.AsNoTracking()
            join bookCategory in db.BookCategories.AsNoTracking() on book.CategoryId equals bookCategory.Id into categories
            from bookCategory in categories.DefaultIfEmpty()
            select new { Book = book, CategoryName = bookCategory == null ? null : bookCategory.Name };

        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            booksQuery = exact
                ? booksQuery.Where(item => item.Book.Title == term || item.Book.Isbn == term || item.Book.Author == term)
                : booksQuery.Where(item =>
                    EF.Functions.Like(item.Book.Title, $"%{term}%") ||
                    EF.Functions.Like(item.Book.Isbn, $"%{term}%") ||
                    EF.Functions.Like(item.Book.Author, $"%{term}%"));
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            var categoryTerm = category.Trim();
            booksQuery = booksQuery.Where(item =>
                item.CategoryName != null &&
                EF.Functions.Like(item.CategoryName, $"%{categoryTerm}%"));
        }

        var totalCount = await booksQuery.CountAsync(cancellationToken);
        var books = await booksQuery
            .OrderBy(item => item.Book.Title)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(item => new BookSearchItem(
                item.Book.Id,
                item.Book.Isbn,
                item.Book.Title,
                item.Book.Author,
                item.CategoryName,
                db.BookItems.Count(bookItem => bookItem.BookId == item.Book.Id && bookItem.Status == BookItemStatus.Available),
                item.Book.Image))
            .ToListAsync(cancellationToken);

        return new BookSearchResponse(books, page, pageSize, totalCount,
            (int)Math.Ceiling(totalCount / (double)pageSize));
    }

    public async Task<BookGuidanceDetail?> GetBookAsync(Guid bookId, CancellationToken cancellationToken)
    {
        var book = await (
            from item in db.Books.AsNoTracking()
            join category in db.BookCategories.AsNoTracking() on item.CategoryId equals category.Id into categories
            from category in categories.DefaultIfEmpty()
            where item.Id == bookId
            select new
            {
                item.Id,
                item.Isbn,
                item.Title,
                item.Author,
                item.Publisher,
                item.PublicationYear,
                item.Description,
                item.Image,
                Category = category == null ? null : category.Name
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (book is null) return null;

        var copies = await db.BookItems
            .AsNoTracking()
            .Where(copy => copy.BookId == bookId)
            .OrderBy(copy => copy.Barcode)
            .Select(copy => new { copy.Id, copy.Barcode, copy.Status })
            .ToListAsync(cancellationToken);

        var locationRows = await (
            from copy in db.BookItems.AsNoTracking()
            join level in db.ShelfLevels.AsNoTracking() on copy.CurrentShelfLevelId equals level.Id
            join shelf in db.Shelves.AsNoTracking() on level.ShelfId equals shelf.Id
            join aisle in db.Aisles.AsNoTracking() on shelf.AisleId equals aisle.Id
            join floor in db.Floors.AsNoTracking() on aisle.FloorId equals floor.Id
            join anchor in db.ShelfAnchors.AsNoTracking() on shelf.Id equals anchor.ShelfId into anchors
            from anchor in anchors.DefaultIfEmpty()
            join endpoint in db.Endpoints.AsNoTracking().Where(item => item.IsActive)
                on anchor.StartEndpointId equals endpoint.Id into endpoints
            from endpoint in endpoints.DefaultIfEmpty()
            where copy.BookId == bookId
            select new
            {
                copy.Id,
                Location = new BookLocation(
                    floor.Id, floor.Name, floor.FloorNumber, aisle.Id, aisle.Name, aisle.Name,
                    shelf.Id, shelf.Name, shelf.Name, level.Id, level.LevelNumber,
                    endpoint == null ? null : new NavigationEndpoint(
                        endpoint.Id, endpoint.MapId, endpoint.Name, endpoint.PositionX, endpoint.PositionY, endpoint.Theta))
            })
            .ToListAsync(cancellationToken);

        var locationsByCopyId = locationRows
            .GroupBy(item => item.Id)
            .ToDictionary(
                group => group.Key,
                group => group.Select(item => item.Location)
                    .OrderByDescending(loc => loc.Endpoint != null)
                    .First());

        var bookItems = copies
            .Select(copy => new BookGuidanceBookItem(
                copy.Id, copy.Barcode, copy.Status.ToString(), locationsByCopyId.GetValueOrDefault(copy.Id)))
            .ToList();

        return new BookGuidanceDetail(
            book.Id, book.Isbn, book.Title, book.Author, book.Publisher, book.PublicationYear,
            book.Category, book.Description, ["VIEW_LOCATION", "START_GUIDANCE", "RATE"], book.Image)
        {
            BookItems = bookItems
        };
    }

    public async Task<BookTargetResolution?> GetBookTargetResolutionAsync(
        Guid bookId,
        Guid? mapId,
        CancellationToken cancellationToken,
        double? robotX = null,
        double? robotY = null)
    {
        var query =
            from copy in db.BookItems.AsNoTracking()
            where copy.BookId == bookId && copy.Status == BookItemStatus.Available
            join book in db.Books.AsNoTracking() on copy.BookId equals book.Id
            join level in db.ShelfLevels.AsNoTracking() on copy.CurrentShelfLevelId equals level.Id
            join shelf in db.Shelves.AsNoTracking() on level.ShelfId equals shelf.Id
            join anchor in db.ShelfAnchors.AsNoTracking() on shelf.Id equals anchor.ShelfId
            join startEp in db.Endpoints.AsNoTracking() on anchor.StartEndpointId equals startEp.Id
            join endEp in db.Endpoints.AsNoTracking() on anchor.EndEndpointId equals endEp.Id into endEps
            from endEp in endEps.DefaultIfEmpty()
            where startEp.IsActive && (!mapId.HasValue || startEp.MapId == mapId.Value)
            orderby copy.Barcode
            select new
            {
                book.Title,
                ShelfName = shelf.Name,
                level.LevelNumber,
                Start = new GuidanceTargetEndpoint(
                    startEp.Id, startEp.Name, startEp.PositionX, startEp.PositionY, startEp.Theta),
                StartMapId = startEp.MapId,
                End = endEp != null && endEp.IsActive && (!mapId.HasValue || endEp.MapId == mapId.Value)
                    ? new GuidanceTargetEndpoint(
                        endEp.Id, endEp.Name, endEp.PositionX, endEp.PositionY, endEp.Theta)
                    : null,
                EndMapId = endEp != null ? endEp.MapId : startEp.MapId,
            };

        var match = await query.FirstOrDefaultAsync(cancellationToken);
        if (match is null) return null;

        var chosen = WorkflowPlanBuilder.SelectNearestEndpoint(match.Start, match.End, robotX, robotY);
        var chosenMapId = match.End is not null && chosen.EndpointId == match.End.EndpointId
            ? match.EndMapId
            : match.StartMapId;

        return new BookTargetResolution(
            match.Title,
            match.ShelfName,
            match.LevelNumber,
            new NavigationEndpoint(
                chosen.EndpointId,
                chosenMapId,
                chosen.Name,
                chosen.X,
                chosen.Y,
                chosen.Theta));
    }

    public async Task<BookCopyStartTarget?> GetCopyStartTargetAsync(
        Guid bookId,
        Guid bookItemId,
        CancellationToken cancellationToken,
        Guid? preferredMapId = null,
        Guid? preferredEndpointId = null)
    {
        var bookInfo = await db.Books
            .AsNoTracking()
            .Where(book => book.Id == bookId)
            .Select(book => new { book.Title })
            .FirstOrDefaultAsync(cancellationToken);
        if (bookInfo is null) return null;

        var copy = await (
            from item in db.BookItems.AsNoTracking()
            join level in db.ShelfLevels.AsNoTracking() on item.CurrentShelfLevelId equals level.Id into levels
            from level in levels.DefaultIfEmpty()
            join shelf in db.Shelves.AsNoTracking() on level.ShelfId equals shelf.Id into shelves
            from shelf in shelves.DefaultIfEmpty()
            join anchor in db.ShelfAnchors.AsNoTracking() on shelf.Id equals anchor.ShelfId into anchors
            from anchor in anchors.DefaultIfEmpty()
            join endpoint in db.Endpoints.AsNoTracking().Where(e => e.IsActive)
                on anchor.StartEndpointId equals endpoint.Id into endpoints
            from endpoint in endpoints.DefaultIfEmpty()
            where item.Id == bookItemId && item.BookId == bookId
            orderby (preferredEndpointId.HasValue && endpoint != null && endpoint.Id == preferredEndpointId.Value ? 0 : 1),
                    (preferredMapId.HasValue && endpoint != null && endpoint.MapId == preferredMapId.Value ? 0 : 1)
            select new
            {
                Status = item.Status.ToString(),
                Endpoint = endpoint == null
                    ? null
                    : new NavigationEndpoint(
                        endpoint.Id,
                        endpoint.MapId,
                        endpoint.Name,
                        endpoint.PositionX,
                        endpoint.PositionY,
                        endpoint.Theta)
            })
            .FirstOrDefaultAsync(cancellationToken);

        return copy is null
            ? new BookCopyStartTarget(bookInfo.Title, null, null)
            : new BookCopyStartTarget(bookInfo.Title, copy.Status, copy.Endpoint);
    }

    public async Task<FeedbackResponse?> SaveFeedbackAsync(
        FeedbackRequest request,
        CancellationToken cancellationToken)
    {
        if (!await db.Jobs.AnyAsync(job => job.Id == request.JobId, cancellationToken)) return null;

        var feedback = new Feedback(request.JobId, request.Rating, request.Comment);
        db.Feedback.Add(feedback);
        await db.SaveChangesAsync(cancellationToken);
        return ToFeedbackResponse(feedback);
    }

    public async Task<IReadOnlyList<FeedbackResponse>> GetFeedbackAsync(Guid? jobId, CancellationToken cancellationToken)
    {
        var query = db.Feedback.AsNoTracking();
        if (jobId.HasValue) query = query.Where(item => item.JobId == jobId.Value);
        return await query.OrderByDescending(item => item.Id)
            .Select(item => new FeedbackResponse(item.Id, item.JobId, item.Rating, item.Comment))
            .ToListAsync(cancellationToken);
    }

    public async Task<FeedbackResponse?> GetFeedbackByIdAsync(Guid feedbackId, CancellationToken cancellationToken)
    {
        var feedback = await db.Feedback.AsNoTracking().FirstOrDefaultAsync(item => item.Id == feedbackId, cancellationToken);
        return feedback is null ? null : ToFeedbackResponse(feedback);
    }

    public async Task<FeedbackResponse?> UpdateFeedbackAsync(Guid feedbackId, FeedbackUpdateRequest request, CancellationToken cancellationToken)
    {
        var feedback = await db.Feedback.FirstOrDefaultAsync(item => item.Id == feedbackId, cancellationToken);
        if (feedback is null) return null;
        feedback.Update(request.Rating, request.Comment);
        await db.SaveChangesAsync(cancellationToken);
        return ToFeedbackResponse(feedback);
    }

    public async Task<bool> DeleteFeedbackAsync(Guid feedbackId, CancellationToken cancellationToken)
    {
        var feedback = await db.Feedback.FirstOrDefaultAsync(item => item.Id == feedbackId, cancellationToken);
        if (feedback is null) return false;
        db.Feedback.Remove(feedback);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static FeedbackResponse ToFeedbackResponse(Feedback feedback) =>
        new(feedback.Id, feedback.JobId, feedback.Rating, feedback.Comment);
}
