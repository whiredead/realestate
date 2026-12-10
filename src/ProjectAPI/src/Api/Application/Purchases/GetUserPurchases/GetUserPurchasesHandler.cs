using Microsoft.EntityFrameworkCore;
using ProjectAPI.Api.Application.Common.Exceptions;
using ProjectAPI.Api.Application.Common.Security;
using ProjectAPI.Domain.Purchases.Interfaces;
using ProjectAPI.Domain.Reservations.Interface;
using ProjectAPI.Domain.Sales.Interfaces;
using ProjectAPI.Domain.Users.Entities;

namespace ProjectAPI.Api.Application.Purchases.GetUserPurchases
{
    /// <summary>
    /// Handler to retrieve purchases for a given user and calculate aggregated totals.
    ///
    /// §6.4 — same gap as GetSalesByUserHandler: UserId came from the route
    /// with no ownership check, so any authenticated caller could read
    /// another buyer's full purchase history.
    /// </summary>
    public class GetUserPurchasesHandler : IRequestHandler<GetUserPurchasesQuery, PurchaseSummaryResponse>
    {
        private readonly IPurchaseRepository _purchaseRepository;
        private readonly IReservationRepository _reservationRepository;
        private readonly ISaleRepository _saleRepository;
        private readonly ICurrentUser _currentUser;
        private readonly ProjectScopeService _projectScope;
        private readonly ProjectAPI.Infrastructure.Context.ApplicationDbContext _db;

        public GetUserPurchasesHandler(
            IPurchaseRepository purchaseRepository,
            IReservationRepository reservationRepository,
            ISaleRepository saleRepository,
            ICurrentUser currentUser,
            ProjectScopeService projectScope,
            ProjectAPI.Infrastructure.Context.ApplicationDbContext db)
        {
            _projectScope = projectScope;
            _db = db;
            _purchaseRepository = purchaseRepository;
            _reservationRepository = reservationRepository;
            _saleRepository = saleRepository;
            _currentUser = currentUser;
        }

        public async Task<PurchaseSummaryResponse> Handle(GetUserPurchasesQuery request, CancellationToken cancellationToken)
        {
            var isInternal = _currentUser.Roles.Any(role => RoleCodes.Internal.Contains(role, StringComparer.Ordinal));
            if (!isInternal && !string.Equals(_currentUser.UserId, request.UserId, StringComparison.Ordinal))
            {
                throw BusinessRuleException.BuyerScopeDenied();
            }

            IEnumerable<Domain.Purchases.Entities.Purchase> purchases = await _purchaseRepository.Find(p => p.UserId == request.UserId);

            // §6.4 — staff see this buyer's purchases on their own projects only (a global admin sees all).
            if (isInternal && await _projectScope.GetScopedProjectIdsAsync(cancellationToken) is { } scope)
            {
                purchases = await PurchaseScope.KeepInScopeAsync(_db, scope, purchases, cancellationToken);
            }
            var totalCount = purchases.Count();

            var pagedPurchases = purchases
                // Stable order before paging: without it page contents are
                // nondeterministic and rows repeat or vanish between pages.
                .OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id)
                .Skip((request.PageNumber - 1) * request.PageSize)
                .Take(request.PageSize)
                .ToList();

            var responseItems = new List<PurchaseResponseItem>();
            decimal totalReservationsSpent = 0;
            decimal totalSalesSpent = 0;
            decimal totalNotaryAppointmentsSpent = 0;

            foreach (var purchase in pagedPurchases)
            {
                string purchaseType;
                string? projectName = null;
                List<string>? projectImages = null;
                string? unitNumber = null;
                string? immeubleName = null;

                if (purchase.ReservationId.HasValue)
                {
                    purchaseType = "Reservation";
                    totalReservationsSpent += purchase.PaidAmount;

                    var reservations = await _reservationRepository.FindWithIncludesAsync(
                        r => r.Id == purchase.ReservationId.Value,
                        query => query
                            .Include(r => r.Unit)
                                .ThenInclude(u => u.Immeuble)
                                    .ThenInclude(i => i.Project));

                    var reservation = reservations.FirstOrDefault();
                    if (reservation?.Unit != null)
                    {
                        unitNumber = reservation.Unit.UnitNumber;
                        if (reservation.Unit.Immeuble != null)
                        {
                            immeubleName = reservation.Unit.Immeuble.Name;
                            if (reservation.Unit.Immeuble.Project != null)
                            {
                                projectName = reservation.Unit.Immeuble.Project.Name;
                                projectImages = reservation.Unit.Immeuble.Project.Images;
                            }
                        }
                    }
                }
                else if (purchase.SaleId.HasValue)
                {
                    purchaseType = "Sale";
                    totalSalesSpent += purchase.PaidAmount;

                    var sales = await _saleRepository.FindWithIncludesAsync(
                        s => s.Id == purchase.SaleId.Value,
                        query => query
                            .Include(s => s.Unit)
                                .ThenInclude(u => u.Immeuble)
                                    .ThenInclude(i => i.Project));

                    var sale = sales.FirstOrDefault();
                    if (sale?.Unit != null)
                    {
                        unitNumber = sale.Unit.UnitNumber;
                        if (sale.Unit.Immeuble != null)
                        {
                            immeubleName = sale.Unit.Immeuble.Name;
                            if (sale.Unit.Immeuble.Project != null)
                            {
                                projectName = sale.Unit.Immeuble.Project.Name;
                                projectImages = sale.Unit.Immeuble.Project.Images;
                            }
                        }
                    }
                }
                else if (purchase.NotaryAppointmentId.HasValue)
                {
                    purchaseType = "Notary Appointment";
                    totalNotaryAppointmentsSpent += purchase.PaidAmount;
                }
                else
                {
                    purchaseType = "Unknown";
                }

                responseItems.Add(new PurchaseResponseItem
                {
                    Id = purchase.Id,
                    SaleId = purchase.SaleId,
                    ReservationId = purchase.ReservationId,
                    NotaryAppointmentId = purchase.NotaryAppointmentId,
                    TotalPrice = purchase.TotalPrice,
                    PaidAmount = purchase.PaidAmount,
                    RemainingAmount = purchase.RemainingAmount,
                    CreatedAt = purchase.CreatedAt,
                    PurchaseType = purchaseType,
                    ProjectName = projectName,
                    ProjectImages = projectImages,
                    UnitNumber = unitNumber,
                    ImmeubleName = immeubleName
                });
            }

            return new PurchaseSummaryResponse
            {
                Purchases = responseItems,
                TotalReservationsSpent = totalReservationsSpent,
                TotalSalesSpent = totalSalesSpent,
                TotalNotaryAppointmentsSpent = totalNotaryAppointmentsSpent,
                TotalCount = totalCount
            };
        }
    }
}
