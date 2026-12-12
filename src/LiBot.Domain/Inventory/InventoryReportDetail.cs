using LiBot.Domain.Common;

namespace LiBot.Domain.Inventory;

public sealed class InventoryReportDetail : Entity
{
    public Guid ReportId { get; private set; }
    public Guid? BookItemId { get; private set; }
    public string? QrCode { get; private set; }
    public Guid? ExpectedShelfLevelId { get; private set; }
    public Guid? DetectedShelfLevelId { get; private set; }
    public string Status { get; private set; }
    public string Result { get; private set; }

    public InventoryReportDetail(
        Guid reportId,
        Guid? bookItemId,
        string? qrCode,
        Guid? expectedShelfLevelId,
        Guid? detectedShelfLevelId,
        string status,
        string result)
    {
        if (reportId == Guid.Empty || bookItemId == Guid.Empty || expectedShelfLevelId == Guid.Empty || detectedShelfLevelId == Guid.Empty)
            throw new ArgumentException("Identifiers must be valid when provided.");
        if (!bookItemId.HasValue && string.IsNullOrWhiteSpace(qrCode))
            throw new ArgumentException("A book item or QR code is required.");
        if (string.IsNullOrWhiteSpace(status) || string.IsNullOrWhiteSpace(result))
            throw new ArgumentException("Status and result are required.");

        ReportId = reportId;
        BookItemId = bookItemId;
        QrCode = string.IsNullOrWhiteSpace(qrCode) ? null : qrCode.Trim();
        ExpectedShelfLevelId = expectedShelfLevelId;
        DetectedShelfLevelId = detectedShelfLevelId;
        Status = status.Trim();
        Result = result.Trim();
    }

    public void UpdateObservation(Guid? detectedShelfLevelId, string status, string result)
    {
        DetectedShelfLevelId = detectedShelfLevelId;
        Status = status;
        Result = result;
    }
}
