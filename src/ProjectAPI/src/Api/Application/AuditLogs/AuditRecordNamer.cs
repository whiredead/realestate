using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using ProjectAPI.Infrastructure.Context;

namespace ProjectAPI.Api.Application.AuditLogs;

/// <summary>
/// Names any audited record the way a reader recognises it: its own label (a person, a title,
/// a unit number) followed by what it belongs to ("Salma Bennani · lot 8-0-1 · Immeuble A",
/// "Fuite sous l'évier", "Note · Réclamation Fuite sous l'évier"). Works from the EF model,
/// so a new entity is named without a new query. One instance per request: results are cached.
/// </summary>
public sealed class AuditRecordNamer
{
    /// <summary>Own-label properties, best first. A pair is a first name + last name.</summary>
    private static readonly string[][] LabelProperties =
    [
        ["FirstName", "LastName"], ["BuyerFirstName", "BuyerLastName"], ["Name", "LastName"],
        ["Title"], ["TitleFr"], ["NameFr"], ["LabelFr"], ["Label"], ["UnitNumber"], ["Name"],
        ["FileName"], ["Email"], ["Code"]
    ];

    /// <summary>Parents worth naming after a record, closest meaning first. Projects are shown apart.</summary>
    private static readonly string[] ContextTypes =
    [
        "Reservation", "Unit", "AfterSaleClaim", "Appointment", "FinalVisitCase", "FinalVisitAppointment",
        "Sale", "HandoverAppointment", "Immeuble", "TypeBien", "Quartier", "User"
    ];

    /// <summary>Foreign keys the model does not declare, by property name.</summary>
    private static readonly Dictionary<string, string> ContextByProperty = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ReservationId"] = "Reservation", ["UnitId"] = "Unit", ["ClaimId"] = "AfterSaleClaim",
        ["AppointmentId"] = "Appointment", ["CaseId"] = "FinalVisitCase", ["SaleId"] = "Sale",
        ["ImmeubleId"] = "Immeuble", ["TypeBienId"] = "TypeBien", ["QuartierId"] = "Quartier",
        ["UserId"] = "User", ["AgentId"] = "User", ["TechnicianId"] = "User", ["BuyerId"] = "User", ["NotaireId"] = "User"
    };

    /// <summary>How a parent reads after a record ("lot 8-0-1").</summary>
    private static readonly Dictionary<string, string> ContextPrefix = new()
    {
        ["Unit"] = "lot ", ["AfterSaleClaim"] = "réclamation ", ["TypeBien"] = "type "
    };

    private const int MaxDepth = 2;
    private readonly ApplicationDbContext _db;
    private readonly Dictionary<string, string?> _cache = new();

    public AuditRecordNamer(ApplicationDbContext db) => _db = db;

    public async Task<string?> NameAsync(string? type, string? id, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(id) ? null : await NameAsync(type, id, 0, ct);

    private async Task<string?> NameAsync(string type, string id, int depth, CancellationToken ct)
    {
        var cacheKey = $"{type}|{id}|{depth}";
        if (_cache.TryGetValue(cacheKey, out var cached)) return cached;
        string? name = null;
        try
        {
            name = await ComputeAsync(type, id, depth, ct);
        }
        catch (Exception)
        {
            // A name is a convenience: an odd key or a removed row never breaks the journal.
        }
        _cache[cacheKey] = name;
        return name;
    }

    private async Task<string?> ComputeAsync(string type, string id, int depth, CancellationToken ct)
    {
        var entityType = FindType(type);
        var key = entityType?.FindPrimaryKey();
        if (entityType is null || key is null || key.Properties.Count != 1 || id.Contains('|')) return null;
        var keyValue = ConvertKey(id, key.Properties[0].ClrType);
        if (keyValue is null) return null;

        var entity = await _db.FindAsync(entityType.ClrType, [keyValue], ct);
        if (entity is null) return null;

        var own = OwnLabel(entity);
        string? context = null;
        if (depth < MaxDepth)
        {
            foreach (var (parentType, parentId) in Parents(entityType, entity))
            {
                // A person's own account is not "about" another person; a parent of the same type would loop.
                if (parentType == "User" && (type == "User" || own is not null)) continue;
                if (parentType == type) continue;
                var parent = await NameAsync(parentType, parentId, depth + 1, ct);
                if (parent is null) continue;
                context = (ContextPrefix.GetValueOrDefault(parentType) ?? "") + parent;
                break;
            }
        }

        if (own is null) return context;
        if (context is null || context.Contains(own, StringComparison.OrdinalIgnoreCase)) return context ?? own;
        return $"{own} · {context}";
    }

    private IEntityType? FindType(string type)
    {
        var types = _db.Model.GetEntityTypes().Where(t => !t.IsOwned() && t.ClrType.Name == type).ToList();
        // Identity subclasses (Agent, Notary…) are all named through their base user.
        return types.FirstOrDefault(t => t.BaseType is null) ?? types.FirstOrDefault();
    }

    private static object? ConvertKey(string id, Type keyType)
    {
        keyType = Nullable.GetUnderlyingType(keyType) ?? keyType;
        if (keyType == typeof(Guid)) return Guid.TryParse(id, out var g) ? g : null;
        if (keyType == typeof(int)) return int.TryParse(id, out var i) ? i : null;
        if (keyType == typeof(long)) return long.TryParse(id, out var l) ? l : null;
        if (keyType == typeof(string)) return id;
        return null;
    }

    private static string? OwnLabel(object entity)
    {
        var clr = entity.GetType();
        foreach (var names in LabelProperties)
        {
            var parts = names.Select(n => Read(clr, entity, n)).ToList();
            if (parts[0] is null) continue;
            var text = string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p))).Trim();
            if (text.Length > 0) return text.Length > 80 ? text[..79] + "…" : text;
        }
        return null;
    }

    private static string? Read(Type clr, object entity, string property)
    {
        var prop = clr.GetProperty(property, BindingFlags.Public | BindingFlags.Instance);
        if (prop is null || prop.PropertyType != typeof(string)) return null;
        var value = prop.GetValue(entity) as string;
        return string.IsNullOrWhiteSpace(value) || value.TrimStart().StartsWith('<') ? null : value.Trim();
    }

    /// <summary>The record's parents (declared foreign keys first, then known *Id properties), in <see cref="ContextTypes"/> order.</summary>
    private IEnumerable<(string Type, string Id)> Parents(IEntityType entityType, object entity)
    {
        var found = new List<(string Type, string Id)>();
        var entry = _db.Entry(entity);
        foreach (var fk in entityType.GetForeignKeys())
        {
            if (fk.Properties.Count != 1) continue;
            var value = entry.Property(fk.Properties[0].Name).CurrentValue;
            var principal = fk.PrincipalEntityType.ClrType;
            var name = typeof(ProjectAPI.Domain.Users.Entities.User).IsAssignableFrom(principal) ? "User" : principal.Name;
            if (value is not null && ContextTypes.Contains(name)) found.Add((name, Convert.ToString(value)!));
        }
        foreach (var (property, type) in ContextByProperty)
        {
            if (found.Any(f => f.Type == type)) continue;
            var prop = entity.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.Instance);
            var value = prop?.GetValue(entity);
            if (value is null || (value is Guid g && g == Guid.Empty)) continue;
            // Unit.ProjectId and Assignments.ProjectId point at a building (legacy naming): declared FKs cover those.
            found.Add((type, Convert.ToString(value)!));
        }
        return found.OrderBy(f => Array.IndexOf(ContextTypes, f.Type));
    }
}
