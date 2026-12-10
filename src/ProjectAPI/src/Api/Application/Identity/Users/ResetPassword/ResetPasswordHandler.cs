using ProjectAPI.Api.Application.Common.Exceptions;
using ProjectAPI.Domain.Identity.Entities;
using ProjectAPI.Domain.Users.Entities;
using Microsoft.AspNetCore.Identity;

namespace ProjectAPI.Api.Application.Identity.Users.ResetPassword;

/// <summary>
/// Was previously self-issuing a reset token and consuming it in the same
/// call — [AllowAnonymous] plus a bare UserId meant anyone could reset any
/// account's password with no proof they ever received a reset link. Now
/// requires and validates the token from ForgotPasswordHandler; a wrong or
/// expired token fails the same way ResetPasswordAsync already reports
/// ASP.NET Identity token failures (IdentityResult.Errors), via
/// ValidationException like every other Identity-backed handler here.
/// </summary>
public class ResetPasswordHandler : IRequestHandler<ResetPasswordCommand, Unit>
{
    private readonly UserManager<User> _userManager;
    private readonly ProjectAPI.Infrastructure.Context.ApplicationDbContext _db;

    public ResetPasswordHandler(UserManager<User> userManager, ProjectAPI.Infrastructure.Context.ApplicationDbContext db)
    {
        _userManager = userManager;
        _db = db;
    }

    public async Task<Unit> Handle(ResetPasswordCommand request, CancellationToken cancellationToken)
    {
        var user = await _userManager.FindByIdAsync(request.UserId) ??
            throw new NotFoundException("User Not found!!");

        var result = await _userManager.ResetPasswordAsync(user, request.Token, request.NewPassword);
        if (!result.Succeeded)
        {
            var failures = result.Errors
                .Select(e => new ValidationFailure(e.Code, e.Description));
            throw new Common.Exceptions.ValidationException(failures);
        }

        // The code was e-mailed to the account's address: whoever used it controls that mailbox.
        if (!user.EmailConfirmed)
        {
            user.EmailConfirmed = true;
            await _userManager.UpdateAsync(user);
        }
        // A reset is how a stolen session is cut off: every open session ends.
        await Session.SessionRevocation.RevokeAllAsync(_db, user.Id, cancellationToken);

        return Unit.Value;
    }
}
