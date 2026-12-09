using System.Text.Json;
using LiBot.Domain.Inventory;
using LiBot.Domain.Job;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Persistence;

internal static class InventoryReportDetailMaterializer
{
    public static async Task EnsureAsync(
        LiBotDbContext db,
        InventoryReport report,
        CancellationToken cancellationToken)
    {
        if (await db.InventoryReportDetails.AnyAsync(item => item.ReportId == report.Id, cancellationToken))
            return;

        var candidatesById = new Dictionary<Guid, Candidate>();
        var candidatesByCode = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<Candidate>();

        void Add(Candidate candidate)
        {
            if (candidate.BookItemId == Guid.Empty) candidate.BookItemId = null;
            if (candidate.ExpectedShelfLevelId == Guid.Empty) candidate.ExpectedShelfLevelId = null;
            if (candidate.DetectedShelfLevelId == Guid.Empty) candidate.DetectedShelfLevelId = null;
            candidate.QrCode = string.IsNullOrWhiteSpace(candidate.QrCode) ? null : candidate.QrCode.Trim();
            if (candidate.BookItemId is null && candidate.QrCode is null) return;

            Candidate? existing = null;
            if (candidate.BookItemId.HasValue)
                candidatesById.TryGetValue(candidate.BookItemId.Value, out existing);
            if (existing is null && candidate.QrCode is not null)
                candidatesByCode.TryGetValue(candidate.QrCode, out existing);

            if (existing is not null)
            {
                existing.BookItemId ??= candidate.BookItemId;
                existing.QrCode ??= candidate.QrCode;
                existing.ExpectedShelfLevelId ??= candidate.ExpectedShelfLevelId;
                existing.DetectedShelfLevelId ??= candidate.DetectedShelfLevelId;
                if (!string.IsNullOrWhiteSpace(candidate.Status)
                    && (existing.Status is null || existing.Status == "SCANNED" || candidate.Status != "SCANNED"))
                    existing.Status = candidate.Status;
                existing.Result ??= candidate.Result;
                if (existing.BookItemId.HasValue) candidatesById[existing.BookItemId.Value] = existing;
                if (existing.QrCode is not null) candidatesByCode[existing.QrCode] = existing;
                return;
            }

            candidates.Add(candidate);
            if (candidate.BookItemId.HasValue) candidatesById[candidate.BookItemId.Value] = candidate;
            if (candidate.QrCode is not null) candidatesByCode[candidate.QrCode] = candidate;
        }

        var scanEvents = await JobEventPersistence.GetEventDataAsync(
            db, report.JobId, "INVENTORY_SCAN", cancellationToken);
        foreach (var eventData in scanEvents)
        {
            if (!TryParse(eventData, out var root)) continue;
            if (TryGet(root, out var verified, "verified_book_items", "verifiedBookItems")
                && verified.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in verified.EnumerateArray())
                    Add(ReadCandidate(item));
            }

            var code = ReadString(root, "qr_code", "qrCode", "barcode");
            if (code is not null)
            {
                var misplaced = ReadBoolean(root, "misplaced");
                var known = ReadBoolean(root, "known");
                Add(new Candidate
                {
                    QrCode = code,
                    ExpectedShelfLevelId = ReadGuid(root, "expected_shelf_level_id", "expectedShelfLevelId"),
                    DetectedShelfLevelId = ReadGuid(root, "actual_shelf_level_id", "actualShelfLevelId", "shelfLevelId"),
                    Status = ReadString(root, "status") ?? (misplaced ? "MISPLACED" : known ? "AVAILABLE" : "UNKNOWN"),
                    Result = root.GetRawText()
                });
            }
        }

        if (TryParse(report.Data, out var reportRoot))
        {
            var details = TryGet(reportRoot, out var detailsElement, "details")
                && detailsElement.ValueKind == JsonValueKind.Object
                    ? detailsElement
                    : reportRoot;

            if (TryGet(reportRoot, out var pendingUpdates, "pendingBookUpdates", "pending_book_updates")
                && pendingUpdates.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in pendingUpdates.EnumerateArray())
                    Add(new Candidate
                    {
                        BookItemId = ReadGuid(item, "bookItemId", "book_item_id"),
                        ExpectedShelfLevelId = ReadGuid(item, "expectedShelfLevelId", "expected_shelf_level_id"),
                        DetectedShelfLevelId = ReadGuid(item, "shelfLevelId", "actualShelfLevelId", "actual_shelf_level_id"),
                        Status = ReadString(item, "status") ?? "SCANNED",
                        Result = item.GetRawText()
                    });
            }

            AddCodes(details, Add, "misplaced_qr_codes", "MISPLACED");
            AddCodes(details, Add, "missing_qr_codes", "MISSING");
            AddCodes(details, Add, "unknown_qr_codes", "UNKNOWN");
            AddCodes(details, Add, "ambiguous_qr_codes", "AMBIGUOUS");
        }

        if (candidates.Count == 0) return;

        var ids = candidates.Where(item => item.BookItemId.HasValue)
            .Select(item => item.BookItemId!.Value).Distinct().ToArray();
        var codes = candidates.Where(item => item.QrCode is not null)
            .Select(item => item.QrCode!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var books = await db.BookItems.AsNoTracking()
            .Where(item => ids.Contains(item.Id) || codes.Contains(item.Barcode))
            .Select(item => new { item.Id, item.Barcode, item.ExpectedShelfLevelId })
            .ToListAsync(cancellationToken);
        var booksById = books.ToDictionary(item => item.Id);
        var booksByCode = books.GroupBy(item => item.Barcode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            var book = candidate.BookItemId.HasValue && booksById.TryGetValue(candidate.BookItemId.Value, out var foundById)
                ? foundById
                : candidate.QrCode is not null && booksByCode.TryGetValue(candidate.QrCode, out var foundByCode)
                    ? foundByCode
                    : null;
            var bookItemId = candidate.BookItemId ?? book?.Id;
            var qrCode = candidate.QrCode ?? book?.Barcode;
            if (bookItemId is null && qrCode is null) continue;

            var status = candidate.Status;
            if (string.IsNullOrWhiteSpace(status) || status == "SCANNED")
                status = bookItemId.HasValue ? "AVAILABLE" : "UNKNOWN";
            var result = candidate.Result ?? JsonSerializer.Serialize(new
            {
                qrCode,
                status,
                expectedShelfLevelId = candidate.ExpectedShelfLevelId ?? book?.ExpectedShelfLevelId,
                detectedShelfLevelId = candidate.DetectedShelfLevelId
            });

            db.InventoryReportDetails.Add(new InventoryReportDetail(
                report.Id,
                bookItemId,
                qrCode,
                candidate.ExpectedShelfLevelId ?? book?.ExpectedShelfLevelId,
                candidate.DetectedShelfLevelId,
                status,
                result));
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static void AddCodes(JsonElement root, Action<Candidate> add, string propertyName, string status)
    {
        if (!TryGet(root, out var codes, propertyName) || codes.ValueKind != JsonValueKind.Array) return;
        foreach (var value in codes.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString())) continue;
            add(new Candidate
            {
                QrCode = value.GetString(),
                Status = status,
                Result = JsonSerializer.Serialize(new { qrCode = value.GetString(), status })
            });
        }
    }

    private static Candidate ReadCandidate(JsonElement item) => new()
    {
        BookItemId = ReadGuid(item, "book_item_id", "bookItemId"),
        QrCode = ReadString(item, "qr_code", "qrCode", "barcode"),
        ExpectedShelfLevelId = ReadGuid(item, "expected_shelf_level_id", "expectedShelfLevelId"),
        DetectedShelfLevelId = ReadGuid(item, "actual_shelf_level_id", "actualShelfLevelId", "shelf_level_id", "shelfLevelId"),
        Status = ReadString(item, "status"),
        Result = item.GetRawText()
    };

    private static bool TryParse(string? json, out JsonElement root)
    {
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                root = document.RootElement.Clone();
                return root.ValueKind == JsonValueKind.Object;
            }
            catch (JsonException) { }
        }

        root = default;
        return false;
    }

    private static bool TryGet(JsonElement element, out JsonElement value, params string[] names)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (names.Any(name => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    value = property.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static string? ReadString(JsonElement element, params string[] names) =>
        TryGet(element, out var value, names) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static Guid? ReadGuid(JsonElement element, params string[] names) =>
        Guid.TryParse(ReadString(element, names), out var value) && value != Guid.Empty ? value : null;

    private static bool ReadBoolean(JsonElement element, params string[] names) =>
        TryGet(element, out var value, names) && value.ValueKind == JsonValueKind.True;

    private sealed class Candidate
    {
        public Guid? BookItemId { get; set; }
        public string? QrCode { get; set; }
        public Guid? ExpectedShelfLevelId { get; set; }
        public Guid? DetectedShelfLevelId { get; set; }
        public string? Status { get; set; }
        public string? Result { get; set; }
    }
}
