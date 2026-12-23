using System.Text.Json;
using LiBot.Application.Models;

namespace LiBot.Application.Workflow.BookGuidance;

public interface IBookGuidanceService
{
    Task<BookSearchResponse> SearchAsync(
        string? query,
        string? category,
        string matchMode,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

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

    Task<BookGuidanceDetail?> GetBookAsync(
        Guid bookId,
        CancellationToken cancellationToken);

    Task<BookCopyStartTarget?> GetCopyStartTargetAsync(
        Guid bookId,
        Guid bookItemId,
        CancellationToken cancellationToken,
        Guid? preferredMapId = null);

    Task<FeedbackResponse?> SaveFeedbackAsync(
        FeedbackRequest request,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<FeedbackResponse>> GetFeedbackAsync(Guid? jobId, CancellationToken cancellationToken);
    Task<FeedbackResponse?> GetFeedbackByIdAsync(Guid feedbackId, CancellationToken cancellationToken);
    Task<FeedbackResponse?> UpdateFeedbackAsync(Guid feedbackId, FeedbackUpdateRequest request, CancellationToken cancellationToken);
    Task<bool> DeleteFeedbackAsync(Guid feedbackId, CancellationToken cancellationToken);

    Task<BookGuidanceLoadedWorkflow?> LoadWorkflowAsync(CancellationToken cancellationToken);

    Task<BookGuidanceStartResult> StartAsync(
        StartBookGuidanceRequest request,
        string backendBaseUrl,
        CancellationToken cancellationToken);

    Task<JsonElement> SubmitEventAsync(
        BookGuidanceEventRequest request,
        CancellationToken cancellationToken);

    Task<JsonElement> GetExecutionAsync(
        string jobId,
        CancellationToken cancellationToken);

    Task<bool> CompleteTaskAsync(
        Guid jobId,
        CompleteBookGuidanceRequest request,
        CancellationToken cancellationToken);
}
