using LiBot.Application.Models.Authentication;

namespace LiBot.Application.Interfaces;

public interface IAccountService
{
    Task<AccountListResponse> GetAllAsync(AccountQuery query, CancellationToken cancellationToken);
    Task<AccountResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<AccountResponse> CreateAsync(AccountCreateRequest request, CancellationToken cancellationToken);
    Task<AccountResponse?> UpdateAsync(Guid id, AccountUpdateRequest request, CancellationToken cancellationToken);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}
