using Microsoft.EntityFrameworkCore;
using ProjectAPI.Api.Application.Common.Exceptions;
using ProjectAPI.Api.Application.Common.Security;
using ProjectAPI.Domain.Appointments.Entities;
using ProjectAPI.Domain.FinalVisits.Entities;
using ProjectAPI.Domain.Immeubles.Entities;
using ProjectAPI.Domain.Reservations.Entities;
using ProjectAPI.Domain.Sales.Entities;
using ProjectAPI.Infrastructure.Context;

namespace ProjectAPI.Api.Application.Projects.ProjectOverview;

/// <summary>
/// GET /api/Projects/{projectId}/overview — every figure of one project in a single call, for the
/// project page: stock, reservations, sales, visits, notary appointments, final visits, after-sales
/// claims and leads. Counts only (no personal data), within the caller's project perimeter.
/// </summary>
public sealed record GetProjectOverviewQuery(Guid ProjectId) : IRequest<ProjectOverviewDto>;

public sealed record ProjectOverviewDto(
    UnitFigures Units,
    ReservationFigures Reservations,
    SaleFigures Sales,
    AppointmentFigures Visits,
    AppointmentFigures NotaryAppointments,
    FinalVisitFigures FinalVisits,
    ClaimFigures Claims,
    int Leads);

public sealed record UnitFigures(int Total, int Available, int PendingApproval, int Reserved, int Contracted, int Sold, int Delivered);
/// <summary>InProgress: draft, submitted or sent back for changes. Closed: rejected, cancelled or expired.</summary>
public sealed record ReservationFigures(int Total, int InProgress, int Approved, int Converted, int Closed);
public sealed record SaleFigures(int Confirmed, int PendingNotary, decimal ConfirmedValue);
/// <summary>Upcoming: scheduled from now on and still active.</summary>
public sealed record AppointmentFigures(int Total, int Upcoming, int Completed);
public sealed record FinalVisitFigures(int Open, int ReadyForNotary, int Closed);
public sealed record ClaimFigures(int Total, int Open, int Resolved);

public sealed class GetProjectOverviewHandler : IRequestHandler<GetProjectOverviewQuery, ProjectOverviewDto>
{
    /// <summary>Appointment statuses (stored as text) that are no longer going to happen.</summary>
    private static readonly string[] InactiveAppointment = ["CANCELLED", "CANCELED", "REJECTED", "COMPLETED", "NO_SHOW", "NOSHOW"];

    private readonly ApplicationDbContext _db;
    private readonly ProjectScopeService _scope;

    public GetProjectOverviewHandler(ApplicationDbContext db, ProjectScopeService scope)
    {
        _db = db;
        _scope = scope;
    }

    public async Task<ProjectOverviewDto> Handle(GetProjectOverviewQuery request, CancellationToken ct)
    {
        var id = request.ProjectId;
        if (!await _db.Projects.AnyAsync(p => p.Id == id, ct)) throw new NotFoundException($"Project {id} not found.");
        await _scope.EnsureProjectAccessAsync(id, ct);

        var now = DateTime.UtcNow;
        // Unit.ProjectId holds the building id (legacy naming): units reach the project through it.
        var units = _db.Set<ProjectAPI.Domain.Immeubles.Entities.Unit>().AsNoTracking()
            .Where(u => _db.Immeubles.Any(i => i.Id == u.ProjectId && i.ProjectId == id));
        var unitIds = units.Select(u => u.Id);
        var reservations = _db.Reservations.AsNoTracking().Where(r => unitIds.Contains(r.UnitId));
        var reservationIds = reservations.Select(r => r.Id);

        var unitStatus = await units.GroupBy(u => u.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int U(UnitCommercialStatus s) => unitStatus.FirstOrDefault(x => x.Key == s)?.Count ?? 0;

        var reservationStatus = await reservations.GroupBy(r => r.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int R(params ReservationStatus[] s) => reservationStatus.Where(x => s.Contains(x.Key)).Sum(x => x.Count);

        var sales = _db.Set<Sale>().AsNoTracking().Where(s => unitIds.Contains(s.UnitId));
        var confirmedSales = sales.Where(s => s.Status == SaleStatus.Confirmed);

        var visits = _db.Appointments.AsNoTracking().Where(a => a.ProjectId == id);
        var notary = _db.Set<NotaryAppointment>().AsNoTracking().Where(n => reservationIds.Contains(n.ReservationId));

        var finalVisits = await _db.FinalVisitCases.AsNoTracking().Where(c => reservationIds.Contains(c.ReservationId))
            .GroupBy(c => c.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int F(params FinalVisitCaseStatus[] s) => finalVisits.Where(x => s.Contains(x.Key)).Sum(x => x.Count);

        var claims = await _db.AfterSaleClaims.AsNoTracking().Where(c => unitIds.Contains(c.UnitId))
            .GroupBy(c => c.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var closedClaim = new[] { ClaimStatus.Resolved, ClaimStatus.Closed, ClaimStatus.Rejected, ClaimStatus.Cancelled };

        return new ProjectOverviewDto(
            new UnitFigures(unitStatus.Sum(x => x.Count), U(UnitCommercialStatus.Available), U(UnitCommercialStatus.HoldPendingApproval),
                U(UnitCommercialStatus.Reserved), U(UnitCommercialStatus.Contracted), U(UnitCommercialStatus.Sold), U(UnitCommercialStatus.Delivered)),
            new ReservationFigures(reservationStatus.Sum(x => x.Count),
                R(ReservationStatus.Draft, ReservationStatus.Pending, ReservationStatus.ChangesRequested),
                R(ReservationStatus.Approved), R(ReservationStatus.Sold),
                R(ReservationStatus.Rejected, ReservationStatus.Cancelled, ReservationStatus.Expired)),
            new SaleFigures(await confirmedSales.CountAsync(ct), await sales.CountAsync(s => s.Status == SaleStatus.PendingNotary, ct),
                await confirmedSales.SumAsync(s => s.FinalPrice ?? s.TotalPrice, ct)),
            new AppointmentFigures(await visits.CountAsync(ct),
                await visits.CountAsync(a => a.AppointmentDate >= now && !InactiveAppointment.Contains(a.Status.ToUpper()), ct),
                await visits.CountAsync(a => a.Status.ToUpper() == "COMPLETED", ct)),
            new AppointmentFigures(await notary.CountAsync(ct),
                await notary.CountAsync(n => n.AppointmentDate >= now && !InactiveAppointment.Contains(n.Status.ToUpper()), ct),
                await notary.CountAsync(n => n.Status.ToUpper() == "COMPLETED", ct)),
            new FinalVisitFigures(F(FinalVisitCaseStatus.Open, FinalVisitCaseStatus.RevisitRequired), F(FinalVisitCaseStatus.ReadyForNotary), F(FinalVisitCaseStatus.Closed)),
            new ClaimFigures(claims.Sum(x => x.Count), claims.Where(x => !closedClaim.Contains(x.Key)).Sum(x => x.Count),
                claims.Where(x => closedClaim.Contains(x.Key)).Sum(x => x.Count)),
            await _db.Set<ProjectAPI.Domain.Users.Entities.Lead>().AsNoTracking().CountAsync(l => l.ProjectId == id, ct));
    }
}
