using Microsoft.EntityFrameworkCore;
using ProjectAPI.Domain.Construction.Entities;
using ProjectAPI.Domain.Projects.Entities;
using ProjectAPI.Infrastructure.Context;

namespace ProjectAPI.Api.Application.Common.Construction;

/// <summary>
/// The one construction-progress rule (decided 08/12): a milestone counts once it is
/// finished AND validated by an admin, weighted by its WeightPercent. The project page,
/// the client space, the public site and the dashboard all show this figure.
/// </summary>
public static class ConstructionProgress
{
    public static bool Counts(ConstructionMilestone m) => m.IsValidated && m.Status == MilestoneStatus.Completed;

    /// <summary>Weighted percentage (0–100, 2 decimals), or null when the project has no weighted milestone.</summary>
    public static decimal? Compute(IEnumerable<ConstructionMilestone> milestones)
    {
        var list = milestones as IList<ConstructionMilestone> ?? milestones.ToList();
        var total = list.Sum(m => m.WeightPercent);
        if (total <= 0) return null;
        return Math.Round(list.Where(Counts).Sum(m => m.WeightPercent) / total * 100, 2);
    }

    /// <summary>
    /// Re-derives Project.OverAllProgress (the field the client space and public site read)
    /// from the milestones, including the unsaved changes tracked in this context.
    /// Projects without milestones keep their stored figure.
    /// </summary>
    public static async Task RefreshAsync(ApplicationDbContext db, Guid projectId, CancellationToken ct)
    {
        var stored = await db.Set<ConstructionMilestone>().Where(m => m.ProjectId == projectId).ToListAsync(ct);
        // Tracked entities already carry the pending changes; add milestones created in this unit of work.
        var pending = db.ChangeTracker.Entries<ConstructionMilestone>()
            .Where(e => e.State == EntityState.Added && e.Entity.ProjectId == projectId)
            .Select(e => e.Entity);
        var progress = Compute(stored.Concat(pending).DistinctBy(m => m.Id));
        if (progress is null) return;

        var project = await db.Set<Project>().FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project is not null && project.OverAllProgress != progress.Value) project.OverAllProgress = progress.Value;
    }
}
