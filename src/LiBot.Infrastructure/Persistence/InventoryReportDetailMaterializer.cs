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
                    && (existing.Status is null || existing.Status == "SCANNED"))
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

        if (TryParse(report.Data, out var reportRoot))
        {
            var details = TryGet(reportRoot, out var detailsElement, "details")
                && detailsElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array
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

            AddItemArrays(reportRoot, Add);
            AddItemArrays(details, Add);
            AddScannedShelfCodes(details, Add);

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
        var existingDetails = await db.InventoryReportDetails.AsNoTracking()
            .Where(item => item.ReportId == report.Id)
            .Select(item => new { item.BookItemId, item.QrCode })
            .ToListAsync(cancellationToken);
        var existingIds = existingDetails.Where(item => item.BookItemId.HasValue)
            .Select(item => item.BookItemId!.Value).ToHashSet();
        var existingCodes = existingDetails.Where(item => item.QrCode is not null)
            .Select(item => item.QrCode!).ToHashSet(StringComparer.OrdinalIgnoreCase);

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
            if (bookItemId.HasValue && existingIds.Contains(bookItemId.Value)
                || qrCode is not null && existingCodes.Contains(qrCode))
                continue;

            var status = candidate.Status;
            if (string.IsNullOrWhiteSpace(status) || status == "SCANNED")
                status = bookItemId is null || (candidate.ExpectedShelfLevelId ?? book?.ExpectedShelfLevelId) is null
                    ? "UNKNOWN"
                    : candidate.DetectedShelfLevelId is null
                        ? "MISSING"
                        : candidate.DetectedShelfLevelId == (candidate.ExpectedShelfLevelId ?? book?.ExpectedShelfLevelId)
                            ? "AVAILABLE"
                            : "MISPLACED";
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
            if (bookItemId.HasValue) existingIds.Add(bookItemId.Value);
            if (qrCode is not null) existingCodes.Add(qrCode);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static void AddItemArrays(JsonElement root, Action<Candidate> add)
    {
        foreach (var name in new[]
                 {
                     "book_items", "bookItems", "items", "inventory_items", "inventoryItems",
                     "inventory_report_details", "inventoryReportDetails"
                 })
        {
            if (!TryGet(root, out var items, name) || items.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in items.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object)
                    add(ReadCandidate(item));
        }

        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object)
                    add(ReadCandidate(item));
        }
    }

    private static void AddScannedShelfCodes(JsonElement root, Action<Candidate> add)
    {
        if (!TryGet(root, out var shelves, "shelves") || shelves.ValueKind != JsonValueKind.Array) return;
        foreach (var shelf in shelves.EnumerateArray())
        {
            if (!TryGet(shelf, out var levels, "levels") || levels.ValueKind != JsonValueKind.Array) continue;
            foreach (var level in levels.EnumerateArray())
            {
                var levelId = ReadGuid(level, "shelf_level_id", "shelfLevelId", "detected_shelf_level_id");
                if (!TryGet(level, out var codes, "scanned_qr_codes", "scannedQrCodes")
                    || codes.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var code in codes.EnumerateArray())
                {
                    if (code.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(code.GetString())) continue;
                    add(new Candidate
                    {
                        QrCode = code.GetString(),
                        DetectedShelfLevelId = levelId,
                        Status = "SCANNED",
                        Result = JsonSerializer.Serialize(new
                        {
                            qrCode = code.GetString(),
                            detectedShelfLevelId = levelId,
                            source = "INVENTORY_REPORT_DATA"
                        })
                    });
                }
            }
        }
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
        DetectedShelfLevelId = ReadGuid(item, "detected_shelf_level_id", "detectedShelfLevelId",
            "actual_shelf_level_id", "actualShelfLevelId", "shelf_level_id", "shelfLevelId"),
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
