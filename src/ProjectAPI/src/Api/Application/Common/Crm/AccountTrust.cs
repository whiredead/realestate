using Microsoft.EntityFrameworkCore;
using ProjectAPI.Domain.Users.Entities;
using ProjectAPI.Infrastructure.Context;

namespace ProjectAPI.Api.Application.Common.Crm;

/// <summary>
/// Whether an account's e-mail address is proven to belong to its holder.
///
/// Anyone can open an account under any address (public sign-up does not
/// confirm it), so the address alone never ties an account to a person known
/// to the CRM. An account is "verified" once its holder used an activation
/// link the sales team handed to that person, or a reset code mailed to the
/// address. Only a verified account is linked to a contact or a reservation
/// automatically; an unverified one is reached through an activation link,
/// whose holder then takes the account over.
/// </summary>
public static class AccountTrust
{
    public static Task<bool> IsVerifiedAsync(ApplicationDbContext db, string? userId, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(userId)
            ? Task.FromResult(false)
            : db.Users.AnyAsync(u => u.Id == userId && u.EmailConfirmed, ct);

    /// <summary>
    /// True when an account already holds this address and an activation link
    /// must not be issued for it: a verified account, or a staff account. An
    /// unverified self-registered account does not block the link: accepting
    /// it takes that account over.
    /// </summary>
    public static async Task<bool> BlocksActivationAsync(ApplicationDbContext db, string email, CancellationToken ct)
    {
        var normalized = email.Trim().ToUpperInvariant();
        var accounts = await db.Users
            .Where(u => u.NormalizedEmail == normalized)
            .Select(u => new { u.EmailConfirmed, Roles = u.UserRoles.Select(r => r.Role.Name) })
            .ToListAsync(ct);
        return accounts.Any(a => a.EmailConfirmed
            || a.Roles.Any(r => r != null && RoleCodes.Internal.Contains(RoleCodes.Normalize(r))));
    }
}
