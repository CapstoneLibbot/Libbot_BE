using LiBot.Domain.Common;
using LiBot.Domain.Enums;

namespace LiBot.Domain.Inventory;

public sealed class InventoryReportDetail : Entity
{
    public Guid ReportId { get; private set; }
    public Guid? BookItemId { get; private set; }
    public string? QrCode { get; private set; }
    public Guid? ExpectedShelfLevelId { get; private set; }
    public Guid? DetectedShelfLevelId { get; private set; }
    public InventoryReportDetailStatus Status { get; private set; }
    public InventoryReportDetailResult? Result { get; private set; }
    public InventoryReportDetailReviewStatus ReviewStatus { get; private set; } = InventoryReportDetailReviewStatus.Pending;
    public bool IsTilted { get; private set; }

    public InventoryReportDetail(
        Guid reportId,
        Guid? bookItemId,
        string? qrCode,
        Guid? expectedShelfLevelId,
        Guid? detectedShelfLevelId,
        InventoryReportDetailStatus status,
        InventoryReportDetailResult? result,
        bool isTilted = false,
        InventoryReportDetailReviewStatus reviewStatus = InventoryReportDetailReviewStatus.Pending)
    {
        if (reportId == Guid.Empty || bookItemId == Guid.Empty || expectedShelfLevelId == Guid.Empty || detectedShelfLevelId == Guid.Empty)
            throw new ArgumentException("Identifiers must be valid when provided.");
        if (!bookItemId.HasValue && string.IsNullOrWhiteSpace(qrCode))
            throw new ArgumentException("A book item or QR code is required.");
        if (!Enum.IsDefined(status)) throw new ArgumentException("Invalid detail status.");
        if (!Enum.IsDefined(reviewStatus)) throw new ArgumentException("Invalid review status.");

        ReportId = reportId;
        BookItemId = bookItemId;
        QrCode = string.IsNullOrWhiteSpace(qrCode) ? null : qrCode.Trim();
        ExpectedShelfLevelId = expectedShelfLevelId;
        DetectedShelfLevelId = detectedShelfLevelId;
        Status = status;
        Result = result;
        IsTilted = isTilted;
        ReviewStatus = reviewStatus;
    }

    public void UpdateObservation(
        Guid? detectedShelfLevelId,
        InventoryReportDetailStatus status,
        InventoryReportDetailResult? result,
        bool isTilted = false)
    {
        DetectedShelfLevelId = detectedShelfLevelId;
        Status = status;
        Result = result;
        IsTilted = isTilted;
    }

    public void SetReviewStatus(InventoryReportDetailReviewStatus reviewStatus)
    {
        if (!Enum.IsDefined(reviewStatus))
            throw new ArgumentOutOfRangeException(nameof(reviewStatus));
        ReviewStatus = reviewStatus;
    }
}
