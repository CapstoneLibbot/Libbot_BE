namespace LiBot.Application.Models;

public enum RobotCommandFailure
{
    NetworkError,
    ResponseTimeout
}

public sealed class RobotCommandException : Exception
{
    public RobotCommandException(
        RobotCommandFailure failure,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
    }

    public RobotCommandFailure Failure { get; }
}
