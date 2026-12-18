namespace LiBot.Application.Interfaces;

public interface IPendingJobDispatcher
{
    void RequestDispatch(Guid robotId, string executionMode, string backendBaseUrl);
}
