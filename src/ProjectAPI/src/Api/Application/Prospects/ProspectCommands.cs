using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using ProjectAPI.Api.Application.Common.Exceptions;
using ProjectAPI.Domain.Crm.Entities;
using ProjectAPI.Domain.Reservations.Entities;
using ProjectAPI.Domain.Users.Entities;
using ProjectAPI.Infrastructure.Context;
using AppointmentEntity = ProjectAPI.Domain.Appointments.Entities.Appointment;

namespace ProjectAPI.Api.Application.Prospects;

internal static class ProspectRules
{
    public static Common.Exceptions.ValidationException Invalid(string field, string message) =>
        new(new[] { new FluentValidation.Results.ValidationFailure(field, message) });

    /// <summary>A follow-up is planned for now or later (a minute of slack for clock drift).</summary>
    public static void EnsureFuture(DateTime dueAt)
    {
        if (dueAt.ToUniversalTime() < DateTime.UtcNow.AddMinutes(-1))
            throw Invalid("DueAt", "La date de relance doit être dans le futur.");
    }

    public static string CleanNote(string? note, string field = "Note", bool required = true)
    {
        var value = (note ?? string.Empty).Trim();
        if (required && value.Length == 0) throw Invalid(field, "Indiquez ce qu'il faut faire.");
        if (value.Length > 1000) throw Invalid(field, "1000 caractères au plus.");
        return value;
    }

    /// <summary>The person a follow-up goes to must be an active staff member who works prospects.</summary>
    public static async Task EnsureAssignableAsync(ApplicationDbContext db, string userId, CancellationToken ct)
    {
        var roles = new[] { RoleCodes.SalesAgent, RoleCodes.ProjectAdmin, RoleCodes.SalesAdmin, RoleCodes.GlobalAdmin };
        var ok = await (
                from ur in db.UserRoles
                join r in db.Roles on ur.RoleId equals r.Id
                where ur.UserId == userId && roles.Contains(r.Name!)
                select ur.UserId)
            .AnyAsync(ct);
        if (!ok) throw Invalid("AssignedToUserId", "Cette personne ne peut pas suivre de prospects.");
    }
}

// ---------------------------------------------------------------------------
// Source and owner
// ---------------------------------------------------------------------------

public class UpdateProspectCommand : IRequest<Unit>
{
    public Guid Id { get; set; }
    public string? AcquisitionSourceCode { get; set; }
    /// <summary>Managers only. Empty string clears the owner.</summary>
    public string? OwnerSalesAgentId { get; set; }
}

public class UpdateProspectHandler : IRequestHandler<UpdateProspectCommand, Unit>
{
    private readonly ApplicationDbContext _db;
    private readonly ProspectScope _scope;

    public UpdateProspectHandler(ApplicationDbContext db, ProspectScope scope)
    {
        _db = db;
        _scope = scope;
    }

    public async Task<Unit> Handle(UpdateProspectCommand request, CancellationToken ct)
    {
        var contact = await _scope.GetVisibleAsync(request.Id, ct);
        contact.AcquisitionSourceCode = ProspectSources.Normalize(request.AcquisitionSourceCode);

        if (request.OwnerSalesAgentId is not null && request.OwnerSalesAgentId != contact.OwnerSalesAgentId)
        {
            if (!_scope.IsManager)
                throw new BusinessRuleException(BusinessErrorCodes.ValidationFailed, "Seul un administrateur peut changer l'agent responsable.", StatusCodes.Status403Forbidden);
            var owner = request.OwnerSalesAgentId.Trim();
            if (owner.Length == 0)
            {
                contact.OwnerSalesAgentId = null;
            }
            else
            {
                var isAgent = await (
                        from ur in _db.UserRoles
                        join r in _db.Roles on ur.RoleId equals r.Id
                        where ur.UserId == owner && r.Name == RoleCodes.SalesAgent
                        select ur.UserId)
                    .AnyAsync(ct);
                if (!isAgent) throw ProspectRules.Invalid("OwnerSalesAgentId", "Choisissez un agent commercial.");
                contact.OwnerSalesAgentId = owner;
            }
        }

        contact.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

// ---------------------------------------------------------------------------
// Follow-ups
// ---------------------------------------------------------------------------

public class AddProspectFollowUpCommand : IRequest<Guid>
{
    public Guid ContactId { get; set; }
    public DateTime DueAt { get; set; }
    public string Note { get; set; } = string.Empty;
    /// <summary>Defaults to the caller. Managers may give it to someone else.</summary>
    public string? AssignedToUserId { get; set; }
}

public class AddProspectFollowUpHandler : IRequestHandler<AddProspectFollowUpCommand, Guid>
{
    private readonly ApplicationDbContext _db;
    private readonly ProspectScope _scope;

    public AddProspectFollowUpHandler(ApplicationDbContext db, ProspectScope scope)
    {
        _db = db;
        _scope = scope;
    }

    public async Task<Guid> Handle(AddProspectFollowUpCommand request, CancellationToken ct)
    {
        var contact = await _scope.GetVisibleAsync(request.ContactId, ct);
        ProspectRules.EnsureFuture(request.DueAt);
        var note = ProspectRules.CleanNote(request.Note);

        var me = _scope.UserId ?? throw new UnauthorizedAccessException();
        var assignee = string.IsNullOrWhiteSpace(request.AssignedToUserId) ? me : request.AssignedToUserId.Trim();
        if (assignee != me)
        {
            if (!_scope.IsManager)
                throw new BusinessRuleException(BusinessErrorCodes.ValidationFailed, "Vous ne pouvez planifier une relance que pour vous-même.", StatusCodes.Status403Forbidden);
            await ProspectRules.EnsureAssignableAsync(_db, assignee, ct);
        }

        var followUp = new ProspectFollowUp
        {
            Id = Guid.NewGuid(),
            CrmContactId = contact.Id,
            AssignedToUserId = assignee,
            DueAt = request.DueAt.ToUniversalTime(),
            Note = note,
            CreatedByUserId = me,
            CreatedAt = DateTime.UtcNow,
        };
        _db.ProspectFollowUps.Add(followUp);
        await _db.SaveChangesAsync(ct);
        return followUp.Id;
    }
}

public class CompleteProspectFollowUpCommand : IRequest<Unit>
{
    public Guid FollowUpId { get; set; }
    public string? Outcome { get; set; }
    /// <summary>Optional: plan the next follow-up in the same step.</summary>
    public DateTime? NextDueAt { get; set; }
    public string? NextNote { get; set; }
}

public class CompleteProspectFollowUpHandler : IRequestHandler<CompleteProspectFollowUpCommand, Unit>
{
    private readonly ApplicationDbContext _db;
    private readonly ProspectScope _scope;

    public CompleteProspectFollowUpHandler(ApplicationDbContext db, ProspectScope scope)
    {
        _db = db;
        _scope = scope;
    }

    public async Task<Unit> Handle(CompleteProspectFollowUpCommand request, CancellationToken ct)
    {
        var followUp = await _db.ProspectFollowUps.FirstOrDefaultAsync(f => f.Id == request.FollowUpId, ct)
            ?? throw new NotFoundException($"Follow-up {request.FollowUpId} not found.");
        await _scope.GetVisibleAsync(followUp.CrmContactId, ct);

        var me = _scope.UserId ?? throw new UnauthorizedAccessException();
        if (!_scope.IsManager && followUp.AssignedToUserId != me && followUp.CreatedByUserId != me)
            throw new BusinessRuleException(BusinessErrorCodes.ValidationFailed, "Cette relance est confiée à quelqu'un d'autre.", StatusCodes.Status403Forbidden);
        if (followUp.CompletedAt is not null)
            throw new BusinessRuleException(BusinessErrorCodes.InvalidStatusTransition, "Cette relance est déjà faite.", StatusCodes.Status409Conflict);

        var now = DateTime.UtcNow;
        followUp.CompletedAt = now;
        followUp.CompletedByUserId = me;
        followUp.Outcome = ProspectRules.CleanNote(request.Outcome, "Outcome", required: false) is { Length: > 0 } o ? o : null;

        if (request.NextDueAt is DateTime next)
        {
            ProspectRules.EnsureFuture(next);
            _db.ProspectFollowUps.Add(new ProspectFollowUp
            {
                Id = Guid.NewGuid(),
                CrmContactId = followUp.CrmContactId,
                AssignedToUserId = followUp.AssignedToUserId,
                DueAt = next.ToUniversalTime(),
                Note = ProspectRules.CleanNote(request.NextNote, "NextNote"),
                CreatedByUserId = me,
                CreatedAt = now,
            });
        }

        await _db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

// ---------------------------------------------------------------------------
// Conversion
// ---------------------------------------------------------------------------

public class GetProspectStatsQuery : IRequest<ProspectStats>
{
    /// <summary>Contacts created from this day (inclusive), optional.</summary>
    public DateTime? From { get; set; }
    /// <summary>Contacts created up to this day (inclusive), optional.</summary>
    public DateTime? To { get; set; }
}

public class ProspectStats
{
    public ProspectFunnel Total { get; set; } = new();
    public List<ProspectFunnel> ByAgent { get; set; } = new();
    public List<ProspectFunnel> BySource { get; set; } = new();
    /// <summary>Open follow-ups due today or late, in the caller's perimeter.</summary>
    public int DueFollowUps { get; set; }
}

public class ProspectFunnel
{
    /// <summary>Agent id or source code; null for "not assigned" / "not given".</summary>
    public string? Key { get; set; }
    public string? Label { get; set; }
    public int Contacts { get; set; }
    public int WithVisit { get; set; }
    public int WithReservation { get; set; }
    public int Buyers { get; set; }
    /// <summary>Buyers / contacts, in %.</summary>
    public double ConversionPct { get; set; }
}

internal sealed record FunnelRow(string? OwnerSalesAgentId, string? AcquisitionSourceCode, bool Buyer, bool Visit, bool Reservation);

public class GetProspectStatsHandler : IRequestHandler<GetProspectStatsQuery, ProspectStats>
{
    private readonly ApplicationDbContext _db;
    private readonly ProspectScope _scope;

    public GetProspectStatsHandler(ApplicationDbContext db, ProspectScope scope)
    {
        _db = db;
        _scope = scope;
    }

    public async Task<ProspectStats> Handle(GetProspectStatsQuery request, CancellationToken ct)
    {
        var contacts = await _scope.ContactsAsync(ct);
        if (request.From is DateTime from) contacts = contacts.Where(c => c.CreatedAt >= from.Date);
        if (request.To is DateTime to) contacts = contacts.Where(c => c.CreatedAt < to.Date.AddDays(1));

        var appointments = _db.Set<AppointmentEntity>();
        var reservations = _db.Set<Reservation>();
        var rows = await contacts
            .Select(c => new FunnelRow(
                c.OwnerSalesAgentId,
                c.AcquisitionSourceCode,
                c.LifecycleStatus == ContactLifecycleStatus.Buyer || c.LifecycleStatus == ContactLifecycleStatus.DeliveredOwner,
                appointments.Any(a => a.CrmContactId == c.Id && a.Status == "Completed"),
                reservations.Any(r => (r.PrimaryContactId == c.Id || r.Buyers.Any(b => b.CrmContactId == c.Id))
                    && r.Status != ReservationStatus.Rejected)))
            .ToListAsync(ct);

        static ProspectFunnel Funnel(string? key, string? label, IEnumerable<FunnelRow> group)
        {
            var list = group.ToList();
            var buyers = list.Count(x => x.Buyer);
            return new ProspectFunnel
            {
                Key = key,
                Label = label,
                Contacts = list.Count,
                WithVisit = list.Count(x => x.Visit),
                WithReservation = list.Count(x => x.Reservation),
                Buyers = buyers,
                ConversionPct = list.Count == 0 ? 0 : Math.Round(buyers * 100.0 / list.Count, 1),
            };
        }

        var ownerIds = rows.Select(r => r.OwnerSalesAgentId).Where(id => id != null).Distinct().ToList();
        var names = await _db.Users.AsNoTracking()
            .Where(u => ownerIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim(), ct);

        var byAgent = rows.GroupBy(r => r.OwnerSalesAgentId)
            .Select(g => Funnel(g.Key, g.Key is null ? null : names.GetValueOrDefault(g.Key), g))
            .OrderByDescending(f => f.Buyers).ThenByDescending(f => f.Contacts)
            .ToList();

        // A sales agent sees their own line only (08/12 review), not their colleagues'.
        if (!_scope.IsManager) byAgent = byAgent.Where(f => f.Key == _scope.UserId).ToList();

        var endOfToday = MoroccoTime.EndOfTodayUtc();
        var visibleIds = contacts.Select(c => c.Id);
        var dueQuery = _db.ProspectFollowUps.Where(f => f.CompletedAt == null && f.DueAt < endOfToday && visibleIds.Contains(f.CrmContactId));
        if (!_scope.IsManager) dueQuery = dueQuery.Where(f => f.AssignedToUserId == _scope.UserId);
        var due = await dueQuery.CountAsync(ct);

        return new ProspectStats
        {
            Total = Funnel("ALL", null, rows),
            ByAgent = byAgent,
            BySource = rows.GroupBy(r => r.AcquisitionSourceCode)
                .Select(g => Funnel(g.Key, null, g))
                .OrderByDescending(f => f.Contacts)
                .ToList(),
            DueFollowUps = due,
        };
    }
}
