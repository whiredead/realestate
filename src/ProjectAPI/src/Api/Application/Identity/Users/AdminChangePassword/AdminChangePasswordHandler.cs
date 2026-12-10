using ProjectAPI.Api.Application.Common.Exceptions;
using ProjectAPI.Domain.Identity.Entities;
using ProjectAPI.Domain.Users.Entities;
using Microsoft.AspNetCore.Identity;

namespace ProjectAPI.Api.Application.Identity.Users.AdminChangePassword;

public class AdminChangePasswordHandler : IRequestHandler<AdminChangePasswordCommand, Unit>
{
    private readonly UserManager<User> _userManager;
    private readonly ProjectAPI.Infrastructure.Context.ApplicationDbContext _db;

    public AdminChangePasswordHandler(UserManager<User> userManager, ProjectAPI.Infrastructure.Context.ApplicationDbContext db)
    {
        _userManager = userManager;
        _db = db;
    }

    public async Task<Unit> Handle(AdminChangePasswordCommand request, CancellationToken cancellationToken)
    {
        var user = await _userManager.FindByIdAsync(request.UserId)
            ?? throw new NotFoundException("User Not found!!");

        // RemovePasswordAsync fails harmlessly if the account somehow has no
        // password yet — AddPasswordAsync right after is what actually needs
        // to succeed, so only that result is checked.
        await _userManager.RemovePasswordAsync(user);

        var result = await _userManager.AddPasswordAsync(user, request.NewPassword);
        if (!result.Succeeded)
        {
            var failures = result.Errors
                .Select(e => new ValidationFailure(e.Code, e.Description));
            throw new Common.Exceptions.ValidationException(failures);
        }

        // The old password no longer opens anything, and neither do sessions opened with it.
        await Session.SessionRevocation.RevokeAllAsync(_db, user.Id, cancellationToken);

        return Unit.Value;
    }
}
