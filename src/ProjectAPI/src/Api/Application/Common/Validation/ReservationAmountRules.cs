namespace ProjectAPI.Api.Application.Common.Validation;

/// <summary>
/// Floors that keep obviously wrong amounts out of a reservation (a 2 MAD file was accepted):
/// no property sells under <see cref="MinPropertyPrice"/>, and a booking deposit is at least
/// <see cref="MinReservationAmount"/> and never more than the property's final price.
/// </summary>
public static class ReservationAmountRules
{
    public const decimal MinPropertyPrice = 50_000m;
    public const decimal MinReservationAmount = 1_000m;

    public const string PriceTooLow = "Le prix du bien est trop bas (minimum 50 000 MAD).";
    public const string AmountTooLow = "Le montant de réservation est trop bas (minimum 1 000 MAD).";
    public const string AmountAbovePrice = "Le montant de réservation ne peut pas dépasser le prix final du bien.";

    /// <summary>Checks a final price and a deposit together; throws a 400 validation error on the first problem.</summary>
    public static void Ensure(decimal finalPrice, decimal reservationAmount)
    {
        var failures = new List<ValidationFailure>();
        if (finalPrice < MinPropertyPrice) failures.Add(new ValidationFailure("TotalPropertyPrice", PriceTooLow));
        if (reservationAmount < MinReservationAmount) failures.Add(new ValidationFailure("ReservationAmount", AmountTooLow));
        else if (reservationAmount > finalPrice) failures.Add(new ValidationFailure("ReservationAmount", AmountAbovePrice));
        if (failures.Count > 0) throw new Exceptions.ValidationException(failures);
    }
}
