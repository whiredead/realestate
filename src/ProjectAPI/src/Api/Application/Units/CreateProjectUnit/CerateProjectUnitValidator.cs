namespace ProjectAPI.Api.Application.Units.CreateProjectUnit;

/// <summary>
/// Validator for the <see cref="CreateProjectUnitCommand"/> class.
/// </summary>
public class CreateProjectUnitValidator : AbstractValidator<CreateProjectUnitCommand>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CreateProjectUnitValidator"/> class.
    /// </summary>
    public CreateProjectUnitValidator()
    {
        RuleFor(command => command.FloorId)
            .NotEmpty()
            .WithMessage("FloorId is required.");

        RuleFor(command => command.UnitNumber)
            .NotEmpty()
            .WithMessage("Unit number is required.")
            .MaximumLength(100)
            .WithMessage("Unit number must not exceed 100 characters.");

        RuleFor(command => command.NumberOfBedrooms)
            .GreaterThanOrEqualTo(0)
            .WithMessage("Number of bedrooms must be at least 0.");

        RuleFor(command => command.NumberOfBathrooms)
            .GreaterThanOrEqualTo(0)
            .WithMessage("Number of bathrooms must be at least 0.");

        RuleFor(command => command.ApartmentSurface)
            .GreaterThan(0)
            .WithMessage("Apartment surface must be greater than 0.");

        // 08/12 review: no more units without a type or a price.
        RuleFor(command => command.TypeBienId)
            .NotNull()
            .WithMessage("Choisissez le type de bien du logement.");

        RuleFor(command => command)
            .Must(c => c.LatestPrice > 0 || c.PriceSaleableValue > 0 || c.PriceSaleableValue1 > 0)
            .WithName("LatestPrice")
            .WithMessage("Indiquez le prix du logement.");
    }
}