using Microsoft.EntityFrameworkCore;
using ProjectAPI.Domain.Appointments.Entities;
using ProjectAPI.Domain.Purchases.Entities;
using ProjectAPI.Domain.Sales.Entities;
using ProjectAPI.Infrastructure.Context;

namespace ProjectAPI.Api.Application.Purchases;

/// <summary>
/// §6.4 — a staff member reads a buyer's purchases only on the projects of their
/// perimeter: a buyer of project A is not the business of project B's team.
/// </summary>
public static class PurchaseScope
{
    /// <summary>The purchases whose reservation, sale or notary appointment is on a project in <paramref name="projectIds"/>.</summary>
    public static async Task<List<Purchase>> KeepInScopeAsync(
        ApplicationDbContext db, IReadOnlyCollection<Guid> projectIds, IEnumerable<Purchase> purchases, CancellationToken ct)
    {
        var list = purchases.ToList();
        var reservationIds = list.Where(p => p.ReservationId.HasValue).Select(p => p.ReservationId!.Value).Distinct().ToList();
        var saleIds = list.Where(p => p.SaleId.HasValue).Select(p => p.SaleId!.Value).Distinct().ToList();
        var notaryIds = list.Where(p => p.NotaryAppointmentId.HasValue).Select(p => p.NotaryAppointmentId!.Value).Distinct().ToList();

        var reservations = (await db.Reservations.AsNoTracking()
            .Where(r => reservationIds.Contains(r.Id) && projectIds.Contains(r.Unit.Immeuble.ProjectId))
            .Select(r => r.Id).ToListAsync(ct)).ToHashSet();
        var sales = (await SalesInScopeAsync(db, projectIds, saleIds, ct)).ToHashSet();
        var notary = (await db.Set<NotaryAppointment>().AsNoTracking()
            .Where(n => notaryIds.Contains(n.Id) && projectIds.Contains(n.Reservation.Unit.Immeuble.ProjectId))
            .Select(n => n.Id).ToListAsync(ct)).ToHashSet();

        return list.Where(p =>
            (p.ReservationId is Guid r && reservations.Contains(r)) ||
            (p.SaleId is Guid s && sales.Contains(s)) ||
            (p.NotaryAppointmentId is Guid n && notary.Contains(n))).ToList();
    }

    public static Task<List<Guid>> SalesInScopeAsync(
        ApplicationDbContext db, IReadOnlyCollection<Guid> projectIds, IReadOnlyCollection<Guid> saleIds, CancellationToken ct) =>
        db.Set<Sale>().AsNoTracking()
            .Where(s => saleIds.Contains(s.Id) && projectIds.Contains(s.Unit.Immeuble.ProjectId))
            .Select(s => s.Id).ToListAsync(ct);
}
