namespace ProjectAPI.Domain.Crm.Entities;

/// <summary>
/// A planned follow-up with a prospect ("relance"): call back on a date, with
/// a note of what to do. The assigned staff member is reminded when it falls
/// due; marking it done records the outcome. Follow-ups are never deleted, so
/// the history of what was done with a prospect stays readable.
/// </summary>
public class ProspectFollowUp
{
    public Guid Id { get; set; }

    public Guid CrmContactId { get; set; }
    public CrmContact CrmContact { get; set; } = null!;

    /// <summary>Who must do it (an agent or an admin).</summary>
    public string AssignedToUserId { get; set; } = string.Empty;

    /// <summary>When it is due (UTC).</summary>
    public DateTime DueAt { get; set; }

    /// <summary>What to do: "rappeler pour le F3 du 2e étage", …</summary>
    public string Note { get; set; } = string.Empty;

    public string CreatedByUserId { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? CompletedAt { get; set; }
    public string? CompletedByUserId { get; set; }

    /// <summary>What came of it, written when it is marked done.</summary>
    public string? Outcome { get; set; }

    /// <summary>Set once the due-date reminder has been sent, so it is sent once.</summary>
    public DateTime? ReminderSentAt { get; set; }
}
