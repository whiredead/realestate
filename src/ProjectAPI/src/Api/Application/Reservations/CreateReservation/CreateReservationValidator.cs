using ProjectAPI.Api.Application.Common.Validation;

namespace ProjectAPI.Api.Application.Reservations.CreateReservation;

/// <summary>Refuses obviously wrong input before anything is written (amounts, phone numbers).</summary>
public class CreateReservationValidator : AbstractValidator<CreateReservationCommand>
{
    public CreateReservationValidator()
    {
        RuleFor(x => x.UnitId).NotEmpty().WithMessage("Le bien est obligatoire.");
        RuleFor(x => x.TotalPropertyPrice)
            .GreaterThanOrEqualTo(ReservationAmountRules.MinPropertyPrice).WithMessage(ReservationAmountRules.PriceTooLow);
        RuleFor(x => x.ReservationAmount)
            .GreaterThanOrEqualTo(ReservationAmountRules.MinReservationAmount).WithMessage(ReservationAmountRules.AmountTooLow);
        RuleFor(x => x.Discount).GreaterThanOrEqualTo(0).WithMessage("La remise ne peut pas être négative.");

        // A prospect picked from the CRM already carries their number.
        When(x => x.ProspectContactId is null, () => RuleFor(x => x.PhoneNumber).OptionalMoroccanPhoneNumber());
        RuleForEach(x => x.CoBuyers).ChildRules(c => c.RuleFor(b => b.Phone).OptionalMoroccanPhoneNumber());
    }
}
