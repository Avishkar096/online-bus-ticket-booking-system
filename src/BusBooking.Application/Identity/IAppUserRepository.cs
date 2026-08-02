using BusBooking.Domain.Identity.Entities;
using BusBooking.Domain.Identity.Enums;

namespace BusBooking.Application.Identity;

public interface IAppUserRepository
{
    Task<AppUser?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<AppUser?> GetByProviderKeyAsync(LoginProvider provider, string providerKey, CancellationToken ct = default);
    Task<AppUser?> GetByEmailAsync(string email, CancellationToken ct = default); // for searching the database to see if a user with the given email already exists
    Task<IReadOnlyList<AppUser>> GetAllAsync(int skip, int take, CancellationToken ct = default); // AppUse? - Return an AppUser if found, otherwise return null.
    Task AddAsync(AppUser user, CancellationToken ct = default);
    Task AddExternalLoginAsync(ExternalLogin login, CancellationToken ct = default);
    Task RemoveExternalLoginAsync(Guid appUserId, LoginProvider provider, CancellationToken ct = default);
    Task AddRoleAsync(AppUserRole role, CancellationToken ct = default);
    Task RemoveRoleAsync(Guid appUserId, string roleName, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}
