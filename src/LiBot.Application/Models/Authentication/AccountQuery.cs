using LiBot.Domain.Enums;

namespace LiBot.Application.Models.Authentication;

public sealed class AccountQuery(
    int Page = 1,
    int PageSize = 20,
    string? Search = null,
    Role? Role = null,
    AccountStatus? Status = null,
    string SortBy = "email",
    string SortOrder = "asc")
{
    public int Page { get; } = Page;
    public int PageSize { get; } = PageSize;
    public string? Search { get; } = Search;
    public Role? Role { get; } = Role;
    public AccountStatus? Status { get; } = Status;
    public string SortBy { get; } = SortBy;
    public string SortOrder { get; } = SortOrder;
}
