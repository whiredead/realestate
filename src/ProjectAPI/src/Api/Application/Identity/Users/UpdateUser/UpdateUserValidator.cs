using ProjectAPI.Api.Application.Common.Validation;

namespace ProjectAPI.Api.Application.Identity.Users.UpdateUser;

public class UpdateUserValidator : AbstractValidator<UpdateUserCommand>
{
    public UpdateUserValidator()
    {
        RuleFor(x => x.PhoneNumber).OptionalMoroccanPhoneNumber();
    }
}
