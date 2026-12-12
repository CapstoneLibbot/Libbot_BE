namespace LiBot.Application.Models.Authentication;

public enum AuthenticationFailureReason
{
    None,
    AccountNotFound,
    IncorrectPassword,
    InactiveAccount,
    PasswordNotConfigured,
    UnsupportedRole
}

public sealed record AuthenticationResult(
    AuthenticatedUser? User,
    AuthenticationFailureReason FailureReason)
{
    public bool Succeeded => User is not null && FailureReason == AuthenticationFailureReason.None;
}
