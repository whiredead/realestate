using ProjectAPI.Api.Application.Common.Validation;

namespace ProjectAPI.Api.Application.Sales.AfterSales.CreateAfterSaleClaim;

public class CreateAfterSaleClaimValidator : AbstractValidator<CreateAfterSaleClaimCommand>
{
    public CreateAfterSaleClaimValidator()
    {
        RuleFor(x => x.GuestPhone).OptionalMoroccanPhoneNumber();
    }
}
