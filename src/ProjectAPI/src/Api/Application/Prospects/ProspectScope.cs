using Microsoft.EntityFrameworkCore;
using ProjectAPI.Api.Application.Common.Security;
using ProjectAPI.Domain.Crm.Entities;
using ProjectAPI.Domain.Immeubles.Entities;
using ProjectAPI.Domain.Projects.Entities;
using ProjectAPI.Domain.Reservations.Entities;
using ProjectAPI.Domain.Users.Entities;
using ProjectAPI.Infrastructure.Context;
using AppointmentEntity = ProjectAPI.Domain.Appointments.Entities.Appointment;
using UnitEntity = ProjectAPI.Domain.Immeubles.Entities.Unit;

namespace ProjectAPI.Api.Application.Prospects;

/// <summary>
/// Acquisition sources a prospect can be tagged with. Kept as codes (the
/// contact's AcquisitionSourceCode column); the labels live in the frontend.
/// </summary>
public static class ProspectSources
{
    public static readonly string[] All =
    {
        "SITE_WEB", "FACEBOOK", "INSTAGRAM", "GOOGLE", "BOUCHE_A_OREILLE", "PASSAGE_AGENCE",
        "APPEL_ENTRANT", "SALON", "PANNEAU_CHANTIER", "PARRAINAGE", "AUTRE",
    };

    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var value = code.Trim().ToUpperInvariant();
        return All.Contains(value) ? value : throw new Common.Exceptions.ValidationException(new[]
        {
            new FluentValidation.Results.ValidationFailure("AcquisitionSourceCode", "Source inconnue."),
        });
    }
}

/// <summary>
/// Which prospects (CRM contacts) the caller may see and work.
/// Global admin: all. A sales agent alone: the contacts they own, met in an
/// appointment or carried a reservation for. Project and sales admins: the
/// contacts linked to their projects (appointment or reservation) or owned by
/// an agent of those projects.
/// </summary>
public class ProspectScope
{
    private readonly ApplicationDbContext _db;
    private readonly ProjectScopeService _projectScope;
    private readonly ICurrentUser _user;

    public ProspectScope(ApplicationDbContext db, ProjectScopeService projectScope, ICurrentUser user)
    {
        _db = db;
        _projectScope = projectScope;
        _user = user;
    }

    public bool IsManager => _user.IsGlobalAdmin || _user.IsInRole(RoleCodes.ProjectAdmin) || _user.IsInRole(RoleCodes.SalesAdmin);

    public string? UserId => _user.UserId;

    public async Task<IQueryable<CrmContact>> ContactsAsync(CancellationToken ct)
    {
        var contacts = _db.CrmContacts.AsNoTracking().Where(c => c.ArchivedAt == null);
        if (_user.IsGlobalAdmin) return contacts;

        var me = _user.UserId ?? string.Empty;
        var appointments = _db.Set<AppointmentEntity>();
        var reservations = _db.Set<Reservation>();

        if (!IsManager)
        {
            return contacts.Where(c =>
                c.OwnerSalesAgentId == me
                || appointments.Any(a => a.CrmContactId == c.Id && a.SalesAgentId == me)
                || reservations.Any(r => (r.OwnerSalesAgentId == me || r.AgentId == me)
                    && (r.PrimaryContactId == c.Id || r.Buyers.Any(b => b.CrmContactId == c.Id))));
        }

        var projectIds = await _projectScope.GetScopedProjectIdsAsync(ct) ?? new List<Guid>();
        var now = DateTime.UtcNow;
        var agentIds = await _db.Set<ProjectMembership>()
            .Where(m => projectIds.Contains(m.ProjectId) && m.IsActive && (m.ValidUntil == null || m.ValidUntil > now))
            .Select(m => m.UserId)
            .Distinct()
            .ToListAsync(ct);
        var units = _db.Set<UnitEntity>();
        var immeubles = _db.Set<Immeuble>();

        return contacts.Where(c =>
            (c.OwnerSalesAgentId != null && agentIds.Contains(c.OwnerSalesAgentId))
            || appointments.Any(a => a.CrmContactId == c.Id && projectIds.Contains(a.ProjectId))
            || reservations.Any(r => (r.PrimaryContactId == c.Id || r.Buyers.Any(b => b.CrmContactId == c.Id))
                && units.Any(u => u.Id == r.UnitId && immeubles.Any(im => im.Id == u.ProjectId && projectIds.Contains(im.ProjectId)))));
    }

    /// <summary>The contact, if the caller may see it; otherwise a 404 (no hint that it exists).</summary>
    public async Task<CrmContact> GetVisibleAsync(Guid contactId, CancellationToken ct)
    {
        var visible = await (await ContactsAsync(ct)).AnyAsync(c => c.Id == contactId, ct);
        if (!visible) throw new Common.Exceptions.NotFoundException($"Prospect {contactId} not found.");
        return await _db.CrmContacts.FirstAsync(c => c.Id == contactId, ct);
    }
}
