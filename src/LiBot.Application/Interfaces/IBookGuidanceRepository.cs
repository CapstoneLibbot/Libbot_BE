using LiBot.Application.Models;

namespace LiBot.Application.Interfaces;

public interface IBookGuidanceRepository
{
    Task<BookSearchResponse> SearchAsync(
        string? query,
        string? category,
        bool exact,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>Voice search is intentionally limited to book titles.</summary>
    Task<BookSearchResponse> SearchTitlesAsync(
        string query,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<DispatchBooksPageResponse> GetDispatchBooksAsync(
        Guid mapId,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<BookGuidanceDetail?> GetBookAsync(Guid bookId, CancellationToken cancellationToken);
    Task<BookTargetResolution?> GetBookTargetResolutionAsync(
        Guid bookId,
        Guid? mapId,
        CancellationToken cancellationToken,
        double? robotX = null,
        double? robotY = null);
    Task<BookCopyStartTarget?> GetCopyStartTargetAsync(Guid bookId, Guid bookItemId, CancellationToken cancellationToken, Guid? preferredMapId = null, Guid? preferredEndpointId = null);
    Task<FeedbackResponse?> SaveFeedbackAsync(FeedbackRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<FeedbackResponse>> GetFeedbackAsync(Guid? jobId, CancellationToken cancellationToken);
    Task<FeedbackResponse?> GetFeedbackByIdAsync(Guid feedbackId, CancellationToken cancellationToken);
    Task<FeedbackResponse?> UpdateFeedbackAsync(Guid feedbackId, FeedbackUpdateRequest request, CancellationToken cancellationToken);
    Task<bool> DeleteFeedbackAsync(Guid feedbackId, CancellationToken cancellationToken);
}
