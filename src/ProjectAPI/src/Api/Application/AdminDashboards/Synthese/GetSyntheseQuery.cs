using Microsoft.EntityFrameworkCore;
using ProjectAPI.Api.Application.Common.Security;
using ProjectAPI.Domain.Immeubles.Entities;
using ProjectAPI.Domain.Sales.Entities;
using ProjectAPI.Infrastructure.Context;
using UnitEntity = ProjectAPI.Domain.Immeubles.Entities.Unit;

namespace ProjectAPI.Api.Application.AdminDashboards.Synthese;

/// <summary>
/// The "Synthèse" of the sales team's pricing workbook, rebuilt from live
/// data: per project and per building, how many units are available,
/// reserved, sold and blocked, what the unsold stock is worth ("CA à faire")
/// and what the signed sales total ("CA vendu"). Same perimeter rules as the
/// dashboard: project-scoped for non-global admins, archived projects left
/// out unless asked for by id.
/// </summary>
public class GetSyntheseQuery : IRequest<SyntheseResponse>
{
    public Guid? ProjectId { get; set; }
}

public class SyntheseResponse
{
    public DateTime GeneratedAt { get; set; }
    public List<SyntheseProjectDto> Projects { get; set; } = new();
    public SyntheseFiguresDto Totals { get; set; } = new();
}

public class SyntheseProjectDto
{
    public Guid ProjectId { get; set; }
    public string ProjectName { get; set; } = string.Empty;
    public bool IsArchived { get; set; }
    public List<SyntheseBuildingDto> Buildings { get; set; } = new();
    public SyntheseFiguresDto Totals { get; set; } = new();
}

public class SyntheseBuildingDto
{
    public Guid ImmeubleId { get; set; }
    public string ImmeubleName { get; set; } = string.Empty;
    public SyntheseFiguresDto Figures { get; set; } = new();
}

public class SyntheseFiguresDto
{
    public int TotalUnits { get; set; }
    /// <summary>AVAILABLE.</summary>
    public int AvailableUnits { get; set; }
    /// <summary>HOLD_PENDING_APPROVAL, RESERVED and CONTRACTED: engaged, not yet sold.</summary>
    public int ReservedUnits { get; set; }
    /// <summary>SOLD and DELIVERED.</summary>
    public int SoldUnits { get; set; }
    /// <summary>SUSPENDED: taken off the market.</summary>
    public int BlockedUnits { get; set; }
    /// <summary>Units still to sell (not sold, not delivered) that have no price.</summary>
    public int UnpricedUnits { get; set; }
    /// <summary>"CA à faire": list price of every unit not yet sold, blocked units included, as in the workbook.</summary>
    public decimal RemainingValue { get; set; }
    /// <summary>"CA vendu": total of the sales completed at the notary.</summary>
    public decimal SoldValue { get; set; }
    /// <summary>Sold units / all units, in %.</summary>
    public double SoldPct { get; set; }

    public static SyntheseFiguresDto Sum(IEnumerable<SyntheseFiguresDto> parts)
    {
        var list = parts.ToList();
        var total = new SyntheseFiguresDto
        {
            TotalUnits = list.Sum(p => p.TotalUnits),
            AvailableUnits = list.Sum(p => p.AvailableUnits),
            ReservedUnits = list.Sum(p => p.ReservedUnits),
            SoldUnits = list.Sum(p => p.SoldUnits),
            BlockedUnits = list.Sum(p => p.BlockedUnits),
            UnpricedUnits = list.Sum(p => p.UnpricedUnits),
            RemainingValue = list.Sum(p => p.RemainingValue),
            SoldValue = list.Sum(p => p.SoldValue),
        };
        total.SoldPct = total.TotalUnits == 0 ? 0 : Math.Round(total.SoldUnits * 100.0 / total.TotalUnits, 1);
        return total;
    }
}

public class GetSyntheseHandler : IRequestHandler<GetSyntheseQuery, SyntheseResponse>
{
    private static readonly UnitCommercialStatus[] Engaged =
    {
        UnitCommercialStatus.HoldPendingApproval,
        UnitCommercialStatus.Reserved,
        UnitCommercialStatus.Contracted,
    };

    private static readonly UnitCommercialStatus[] Sold =
    {
        UnitCommercialStatus.Sold,
        UnitCommercialStatus.Delivered,
    };

    private readonly ApplicationDbContext _context;
    private readonly ProjectScopeService _projectScope;

    public GetSyntheseHandler(ApplicationDbContext context, ProjectScopeService projectScope)
    {
        _context = context;
        _projectScope = projectScope;
    }

    public async Task<SyntheseResponse> Handle(GetSyntheseQuery request, CancellationToken ct)
    {
        var scoped = await _projectScope.GetScopedProjectIdsAsync(ct);

        var projectsQuery = _context.Projects.AsNoTracking();
        if (scoped is not null) projectsQuery = projectsQuery.Where(p => scoped.Contains(p.Id));
        projectsQuery = request.ProjectId.HasValue
            ? projectsQuery.Where(p => p.Id == request.ProjectId.Value)
            : projectsQuery.Where(p => !p.IsArchived);

        var projects = await projectsQuery
            .OrderBy(p => p.Name)
            .Select(p => new { p.Id, p.Name, p.IsArchived })
            .ToListAsync(ct);
        var projectIds = projects.Select(p => p.Id).ToList();

        // Unit.ProjectId holds the immeuble id (see Unit.cs).
        var units = await (
                from unit in _context.Set<UnitEntity>().AsNoTracking()
                join immeuble in _context.Set<Immeuble>().AsNoTracking() on unit.ProjectId equals immeuble.Id
                where projectIds.Contains(immeuble.ProjectId)
                select new
                {
                    unit.Id,
                    unit.Status,
                    Price = unit.LatestPrice ?? unit.PriceSaleableValue ?? unit.PriceSaleableValue1,
                    ImmeubleId = immeuble.Id,
                    ImmeubleName = immeuble.Name,
                    immeuble.ProjectId,
                })
            .ToListAsync(ct);

        var unitIds = units.Select(u => u.Id).ToList();
        var saleValues = await _context.Set<Sale>().AsNoTracking()
            .Where(s => unitIds.Contains(s.UnitId) && s.Status == SaleStatus.Confirmed)
            .GroupBy(s => s.UnitId)
            .Select(g => new { UnitId = g.Key, Value = g.Sum(s => s.TotalPrice) })
            .ToDictionaryAsync(x => x.UnitId, x => x.Value, ct);

        // Buildings without units still appear, so an empty building is visible.
        var buildings = await _context.Set<Immeuble>().AsNoTracking()
            .Where(im => projectIds.Contains(im.ProjectId))
            .Select(im => new { im.Id, im.Name, im.ProjectId })
            .ToListAsync(ct);

        var response = new SyntheseResponse { GeneratedAt = DateTime.UtcNow };
        foreach (var project in projects)
        {
            var dto = new SyntheseProjectDto { ProjectId = project.Id, ProjectName = project.Name, IsArchived = project.IsArchived };
            foreach (var building in buildings.Where(b => b.ProjectId == project.Id).OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var rows = units.Where(u => u.ImmeubleId == building.Id).ToList();
                var unsold = rows.Where(u => !Sold.Contains(u.Status)).ToList();
                var figures = new SyntheseFiguresDto
                {
                    TotalUnits = rows.Count,
                    AvailableUnits = rows.Count(u => u.Status == UnitCommercialStatus.Available),
                    ReservedUnits = rows.Count(u => Engaged.Contains(u.Status)),
                    SoldUnits = rows.Count(u => Sold.Contains(u.Status)),
                    BlockedUnits = rows.Count(u => u.Status == UnitCommercialStatus.Suspended),
                    UnpricedUnits = unsold.Count(u => !(u.Price > 0)),
                    RemainingValue = unsold.Sum(u => u.Price ?? 0m),
                    SoldValue = rows.Sum(u => saleValues.GetValueOrDefault(u.Id)),
                };
                figures.SoldPct = figures.TotalUnits == 0 ? 0 : Math.Round(figures.SoldUnits * 100.0 / figures.TotalUnits, 1);
                dto.Buildings.Add(new SyntheseBuildingDto { ImmeubleId = building.Id, ImmeubleName = building.Name, Figures = figures });
            }
            dto.Totals = SyntheseFiguresDto.Sum(dto.Buildings.Select(b => b.Figures));
            response.Projects.Add(dto);
        }
        response.Totals = SyntheseFiguresDto.Sum(response.Projects.Select(p => p.Totals));
        return response;
    }
}
