using Microsoft.EntityFrameworkCore;
using ProjectAPI.Infrastructure.Context;

namespace ProjectAPI.Api.Application.Identity.Session;

/// <summary>
/// Ends every session of an account: its live refresh tokens are revoked, so the
/// next /api/session/refresh answers 401. Access tokens already issued stay valid
/// until they expire (one hour). Used when an account is deactivated, when its
/// password is reset or changed by an admin, and when an activation link takes
/// over an unverified account.
/// </summary>
public static class SessionRevocation
{
    public static Task<int> RevokeAllAsync(ApplicationDbContext db, string userId, CancellationToken ct) =>
        db.SessionRefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow), ct);
}
