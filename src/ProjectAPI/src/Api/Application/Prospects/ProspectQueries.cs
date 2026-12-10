using Microsoft.EntityFrameworkCore;
using ProjectAPI.Api.Application.Common.Models;
using ProjectAPI.Domain.Crm.Entities;
using ProjectAPI.Domain.Immeubles.Entities;
using ProjectAPI.Domain.Reservations.Entities;
using ProjectAPI.Infrastructure.Context;
using AppointmentEntity = ProjectAPI.Domain.Appointments.Entities.Appointment;
using UnitEntity = ProjectAPI.Domain.Immeubles.Entities.Unit;

namespace ProjectAPI.Api.Application.Prospects;

// ---------------------------------------------------------------------------
// List
// ---------------------------------------------------------------------------

public class GetProspectListQuery : IRequest<PaginatedResponse<ProspectListItem>>
{
    public string? Search { get; set; }
    /// <summary>PROSPECT (default), BUYER (buyers and owners) or ALL.</summary>
    public string? Status { get; set; }
    public string? Source { get; set; }
    /// <summary>Owner agent id; "NONE" for prospects with no owner.</summary>
    public string? AgentId { get; set; }
    public Guid? ProjectId { get; set; }
    /// <summary>DUE: an open follow-up due today or late. NONE: no open follow-up.</summary>
    public string? FollowUp { get; set; }
    public int PageNumber { get; set; } = 1;
    public int PageSize { get; set; } = 25;
}

public class ProspectListItem
{
    public Guid Id { get; set; }
    public string ContactNumber { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Source { get; set; }
    public string? OwnerAgentId { get; set; }
    public string? OwnerAgentName { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<string> Projects { get; set; } = new();
    public int Appointments { get; set; }
    public int VisitsDone { get; set; }
    public int Reservations { get; set; }
    public DateTime? NextFollowUpAt { get; set; }
    public string? NextFollowUpNote { get; set; }
    public int OpenFollowUps { get; set; }
}

public class GetProspectListHandler : IRequestHandler<GetProspectListQuery, PaginatedResponse<ProspectListItem>>
{
    private readonly ApplicationDbContext _db;
    private readonly ProspectScope _scope;

    public GetProspectListHandler(ApplicationDbContext db, ProspectScope scope)
    {
        _db = db;
        _scope = scope;
    }

    public async Task<PaginatedResponse<ProspectListItem>> Handle(GetProspectListQuery request, CancellationToken ct)
    {
        var page = Math.Max(1, request.PageNumber);
        var size = Math.Clamp(request.PageSize, 1, 100);
        var query = await _scope.ContactsAsync(ct);
        var followUps = _db.ProspectFollowUps;
        var appointments = _db.Set<AppointmentEntity>();
        var reservations = _db.Set<Reservation>();

        switch (request.Status?.Trim().ToUpperInvariant())
        {
            case "ALL": break;
            case "BUYER":
                query = query.Where(c => c.LifecycleStatus == ContactLifecycleStatus.Buyer || c.LifecycleStatus == ContactLifecycleStatus.DeliveredOwner);
                break;
            default:
                query = query.Where(c => c.LifecycleStatus == ContactLifecycleStatus.Prospect);
                break;
        }

        var needle = request.Search?.Trim().ToLower();
        if (!string.IsNullOrEmpty(needle))
        {
            query = query.Where(c =>
                (c.FirstName + " " + c.LastName).ToLower().Contains(needle)
                || (c.LastName + " " + c.FirstName).ToLower().Contains(needle)
                || (c.Email != null && c.Email.ToLower().Contains(needle))
                || (c.Phone != null && c.Phone.Contains(needle))
                || c.ContactNumber.ToLower().Contains(needle));
        }

        if (!string.IsNullOrWhiteSpace(request.Source))
        {
            var source = request.Source.Trim().ToUpperInvariant();
            query = source == "NONE" ? query.Where(c => c.AcquisitionSourceCode == null) : query.Where(c => c.AcquisitionSourceCode == source);
        }

        if (!string.IsNullOrWhiteSpace(request.AgentId))
        {
            query = request.AgentId == "NONE"
                ? query.Where(c => c.OwnerSalesAgentId == null)
                : query.Where(c => c.OwnerSalesAgentId == request.AgentId);
        }

        if (request.ProjectId is Guid projectId)
        {
            var units = _db.Set<UnitEntity>();
            var immeubles = _db.Set<Immeuble>();
            query = query.Where(c =>
                appointments.Any(a => a.CrmContactId == c.Id && a.ProjectId == projectId)
                || reservations.Any(r => (r.PrimaryContactId == c.Id || r.Buyers.Any(b => b.CrmContactId == c.Id))
                    && units.Any(u => u.Id == r.UnitId && immeubles.Any(im => im.Id == u.ProjectId && im.ProjectId == projectId))));
        }

        var endOfToday = MoroccoTime.EndOfTodayUtc();
        switch (request.FollowUp?.Trim().ToUpperInvariant())
        {
            case "DUE":
                query = query.Where(c => followUps.Any(f => f.CrmContactId == c.Id && f.CompletedAt == null && f.DueAt < endOfToday));
                break;
            case "NONE":
                query = query.Where(c => !followUps.Any(f => f.CrmContactId == c.Id && f.CompletedAt == null));
                break;
        }

        var total = await query.CountAsync(ct);

        // Prospects with the most urgent follow-up first, then the newest.
        var rows = await query
            .Select(c => new
            {
                Contact = c,
                Next = followUps.Where(f => f.CrmContactId == c.Id && f.CompletedAt == null).Min(f => (DateTime?)f.DueAt),
            })
            .OrderBy(x => x.Next == null)
            .ThenBy(x => x.Next)
            .ThenByDescending(x => x.Contact.CreatedAt)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        var ids = rows.Select(r => r.Contact.Id).ToList();

        var appts = await appointments.AsNoTracking()
            .Where(a => a.CrmContactId != null && ids.Contains(a.CrmContactId.Value))
            .Select(a => new { ContactId = a.CrmContactId!.Value, a.Status, ProjectName = a.Project.Name })
            .ToListAsync(ct);

        var resaRows = await (
                from r in reservations.AsNoTracking()
                join u in _db.Set<UnitEntity>() on r.UnitId equals u.Id
                join im in _db.Set<Immeuble>() on u.ProjectId equals im.Id
                join p in _db.Projects on im.ProjectId equals p.Id
                where (r.PrimaryContactId != null && ids.Contains(r.PrimaryContactId.Value)) || r.Buyers.Any(b => ids.Contains(b.CrmContactId))
                select new { r.Id, r.PrimaryContactId, BuyerIds = r.Buyers.Select(b => b.CrmContactId).ToList(), ProjectName = p.Name })
            .ToListAsync(ct);
        var resas = resaRows
            .SelectMany(x => x.BuyerIds.Append(x.PrimaryContactId ?? Guid.Empty)
                .Where(id => ids.Contains(id))
                .Distinct()
                .Select(id => new { ContactId = id, x.Id, x.ProjectName }))
            .ToList();

        var open = await followUps.AsNoTracking()
            .Where(f => ids.Contains(f.CrmContactId) && f.CompletedAt == null)
            .OrderBy(f => f.DueAt)
            .Select(f => new { f.CrmContactId, f.DueAt, f.Note })
            .ToListAsync(ct);

        var ownerIds = rows.Select(r => r.Contact.OwnerSalesAgentId).Where(id => id != null).Distinct().ToList();
        var owners = await _db.Users.AsNoTracking()
            .Where(u => ownerIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim(), ct);

        var data = rows.Select(r =>
        {
            var c = r.Contact;
            var myAppts = appts.Where(a => a.ContactId == c.Id).ToList();
            var myResas = resas.Where(x => x.ContactId == c.Id).DistinctBy(x => x.Id).ToList();
            var myOpen = open.Where(f => f.CrmContactId == c.Id).ToList();
            return new ProspectListItem
            {
                Id = c.Id,
                ContactNumber = c.ContactNumber,
                FirstName = c.FirstName,
                LastName = c.LastName,
                Email = c.Email,
                Phone = c.Phone,
                Status = c.LifecycleStatus.ToCode(),
                Source = c.AcquisitionSourceCode,
                OwnerAgentId = c.OwnerSalesAgentId,
                OwnerAgentName = c.OwnerSalesAgentId != null ? owners.GetValueOrDefault(c.OwnerSalesAgentId) : null,
                CreatedAt = c.CreatedAt,
                Projects = myAppts.Select(a => a.ProjectName).Concat(myResas.Select(x => x.ProjectName))
                    .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList(),
                Appointments = myAppts.Count,
                VisitsDone = myAppts.Count(a => a.Status == "Completed"),
                Reservations = myResas.Count,
                NextFollowUpAt = myOpen.FirstOrDefault()?.DueAt,
                NextFollowUpNote = myOpen.FirstOrDefault()?.Note,
                OpenFollowUps = myOpen.Count,
            };
        }).ToList();

        return new PaginatedResponse<ProspectListItem>(data, page, size, total);
    }
}

// ---------------------------------------------------------------------------
// Detail
// ---------------------------------------------------------------------------

public class GetProspectDetailQuery : IRequest<ProspectDetail>
{
    public Guid Id { get; set; }
}

public class ProspectDetail
{
    public ProspectListItem Contact { get; set; } = new();
    public string? Cin { get; set; }
    public bool HasAccount { get; set; }
    public List<ProspectAppointmentDto> AppointmentHistory { get; set; } = new();
    public List<ProspectReservationDto> ReservationHistory { get; set; } = new();
    public List<ProspectFollowUpDto> FollowUps { get; set; } = new();
}

public class ProspectAppointmentDto
{
    public Guid Id { get; set; }
    public DateTime Date { get; set; }
    public string Status { get; set; } = string.Empty;
    public string ProjectName { get; set; } = string.Empty;
    public string? AgentName { get; set; }
}

public class ProspectReservationDto
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public string Status { get; set; } = string.Empty;
    public string ProjectName { get; set; } = string.Empty;
    public string UnitNumber { get; set; } = string.Empty;
    public decimal? Price { get; set; }
}

public class ProspectFollowUpDto
{
    public Guid Id { get; set; }
    public DateTime DueAt { get; set; }
    public string Note { get; set; } = string.Empty;
    public string AssignedToUserId { get; set; } = string.Empty;
    public string? AssignedToName { get; set; }
    public string? CreatedByName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? CompletedByName { get; set; }
    public string? Outcome { get; set; }
}

public class GetProspectDetailHandler : IRequestHandler<GetProspectDetailQuery, ProspectDetail>
{
    private readonly ApplicationDbContext _db;
    private readonly ProspectScope _scope;
    private readonly IMediator _mediator;

    public GetProspectDetailHandler(ApplicationDbContext db, ProspectScope scope, IMediator mediator)
    {
        _db = db;
        _scope = scope;
        _mediator = mediator;
    }

    public async Task<ProspectDetail> Handle(GetProspectDetailQuery request, CancellationToken ct)
    {
        var contact = await _scope.GetVisibleAsync(request.Id, ct);

        // The list's own projection, for one row (status filter off).
        var row = (await _mediator.Send(new GetProspectListQuery { Status = "ALL", Search = contact.ContactNumber, PageSize = 100 }, ct))
            .Data.FirstOrDefault(x => x.Id == contact.Id)
            ?? new ProspectListItem { Id = contact.Id, ContactNumber = contact.ContactNumber, FirstName = contact.FirstName, LastName = contact.LastName };

        var appointments = await _db.Set<AppointmentEntity>().AsNoTracking()
            .Where(a => a.CrmContactId == contact.Id)
            .OrderByDescending(a => a.AppointmentDate)
            .Select(a => new { a.Id, a.AppointmentDate, a.Status, ProjectName = a.Project.Name, a.SalesAgentId })
            .ToListAsync(ct);

        var reservations = await (
                from r in _db.Set<Reservation>().AsNoTracking()
                where r.PrimaryContactId == contact.Id || r.Buyers.Any(b => b.CrmContactId == contact.Id)
                join u in _db.Set<UnitEntity>() on r.UnitId equals u.Id
                join im in _db.Set<Immeuble>() on u.ProjectId equals im.Id
                join p in _db.Projects on im.ProjectId equals p.Id
                orderby r.CreatedAt descending
                select new ProspectReservationDto
                {
                    Id = r.Id,
                    CreatedAt = r.CreatedAt,
                    Status = r.Status.ToString(),
                    ProjectName = p.Name,
                    UnitNumber = u.UnitNumber,
                    Price = r.FinalPrice ?? r.TotalPropertyPrice,
                })
            .ToListAsync(ct);

        var followUps = await _db.ProspectFollowUps.AsNoTracking()
            .Where(f => f.CrmContactId == contact.Id)
            .OrderBy(f => f.CompletedAt != null)
            .ThenBy(f => f.CompletedAt == null ? f.DueAt : DateTime.MaxValue)
            .ThenByDescending(f => f.CompletedAt)
            .ToListAsync(ct);

        var userIds = appointments.Select(a => a.SalesAgentId)
            .Concat(followUps.SelectMany(f => new[] { f.AssignedToUserId, f.CreatedByUserId, f.CompletedByUserId }))
            .Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        var names = await _db.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim(), ct);
        string? Name(string? id) => id is null ? null : names.GetValueOrDefault(id);

        return new ProspectDetail
        {
            Contact = row,
            Cin = contact.Cin,
            HasAccount = !string.IsNullOrEmpty(contact.UserId),
            AppointmentHistory = appointments.Select(a => new ProspectAppointmentDto
            {
                Id = a.Id, Date = a.AppointmentDate, Status = a.Status, ProjectName = a.ProjectName, AgentName = Name(a.SalesAgentId),
            }).ToList(),
            ReservationHistory = reservations,
            FollowUps = followUps.Select(f => new ProspectFollowUpDto
            {
                Id = f.Id,
                DueAt = f.DueAt,
                Note = f.Note,
                AssignedToUserId = f.AssignedToUserId,
                AssignedToName = Name(f.AssignedToUserId),
                CreatedByName = Name(f.CreatedByUserId),
                CreatedAt = f.CreatedAt,
                CompletedAt = f.CompletedAt,
                CompletedByName = Name(f.CompletedByUserId),
                Outcome = f.Outcome,
            }).ToList(),
        };
    }
}

/// <summary>Day boundaries in Morocco time, for "due today" lists.</summary>
public static class MoroccoTime
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "Morocco Standard Time" : "Africa/Casablanca");

    public static DateTime EndOfTodayUtc()
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone).Date.AddDays(1);
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Zone);
    }
}
