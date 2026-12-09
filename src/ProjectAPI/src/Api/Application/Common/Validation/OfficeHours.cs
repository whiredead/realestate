namespace ProjectAPI.Api.Application.Common.Validation;

/// <summary>
/// Notary appointments are signed at the office: Monday to Saturday, 08:00–19:00,
/// Casablanca time (a 1 a.m. appointment was accepted).
/// </summary>
public static class OfficeHours
{
    public const int OpensAt = 8;
    public const int ClosesAt = 19;

    private static readonly TimeZoneInfo Casablanca = Resolve();

    private static TimeZoneInfo Resolve()
    {
        foreach (var id in new[] { "Africa/Casablanca", "Morocco Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (TimeZoneNotFoundException) { } catch (InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("Casablanca", TimeSpan.FromHours(1), "Casablanca", "Casablanca");
    }

    /// <summary>Throws a validation error unless the instant is in the future and within office hours.</summary>
    public static void EnsureNotarySlot(DateTime appointment)
    {
        var utc = appointment.Kind == DateTimeKind.Local ? appointment.ToUniversalTime() : DateTime.SpecifyKind(appointment, DateTimeKind.Utc);
        if (utc <= DateTime.UtcNow)
            throw new Exceptions.ValidationException(new[] { new ValidationFailure("AppointmentDate", "Le rendez-vous notaire doit être fixé dans le futur.") });

        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, Casablanca);
        var minutes = local.Hour * 60 + local.Minute;
        if (local.DayOfWeek == DayOfWeek.Sunday || minutes < OpensAt * 60 || minutes > ClosesAt * 60)
            throw new Exceptions.ValidationException(new[]
            {
                new ValidationFailure("AppointmentDate",
                    $"Le rendez-vous notaire doit être pris du lundi au samedi, entre {OpensAt} h et {ClosesAt} h (heure de Casablanca).")
            });
    }
}
