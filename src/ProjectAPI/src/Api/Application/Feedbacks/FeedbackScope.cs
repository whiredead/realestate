using Microsoft.EntityFrameworkCore;
using ProjectAPI.Api.Application.Common.Security;
using ProjectAPI.Domain.Immeubles.Entities;
using ProjectAPI.Infrastructure.Context;

namespace ProjectAPI.Api.Application.Feedbacks;

/// <summary>
/// §6.4 — a buyer's review is read by the staff of the project it is about.
/// Feedback.ProjectId holds the building (Immeuble) id, so the caller's projects
/// are turned into their buildings.
/// </summary>
public static class FeedbackScope
{
    /// <summary>The buildings whose reviews the caller may read; null for a global admin (all).</summary>
    public static async Task<HashSet<Guid>?> AllowedBuildingsAsync(ProjectScopeService projectScope, ApplicationDbContext db, CancellationToken ct)
    {
        var scope = await projectScope.GetScopedProjectIdsAsync(ct);
        if (scope is null) return null;
        return (await db.Set<Immeuble>().AsNoTracking()
                .Where(im => scope.Contains(im.ProjectId))
                .Select(im => im.Id)
                .ToListAsync(ct))
            .ToHashSet();
    }
}
