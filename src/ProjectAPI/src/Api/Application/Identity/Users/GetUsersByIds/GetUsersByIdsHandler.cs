using ProjectAPI.Api.Application.Common.Models;
using ProjectAPI.Domain.Identity.Entities;
using ProjectAPI.Domain.Users.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ProjectAPI.Api.Application.Identity.Users.GetUsersByIds;

/// <summary>
/// Handler for the <see cref="GetUsersByIdsQuery"/> class.
/// </summary>
public class GetUsersByIdsHandler : IRequestHandler<GetUsersByIdsQuery, List<UserResponse>>
{
    private readonly UserManager<User> _userManager;
    private readonly Common.Security.ICurrentUser _currentUser;

    /// <summary>
    /// Initializes a new instance of the <see cref="GetUsersByIdsHandler"/> class.
    /// </summary>
    /// <param name="userManager">The user manager.</param>
    /// <param name="currentUser">The caller: only a global admin may read customer accounts here.</param>
    public GetUsersByIdsHandler(UserManager<User> userManager, Common.Security.ICurrentUser currentUser)
    {
        _userManager = userManager;
        _currentUser = currentUser;
    }

    /// <summary>
    /// Handles the request to get users by IDs.
    /// </summary>
    /// <param name="request">The query request.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A list of user responses.</returns>
    public async Task<List<UserResponse>> Handle(GetUsersByIdsQuery request, CancellationToken cancellationToken)
    {
        // Retrieve all users with the provided Ids from the UserManager
        var users = await _userManager.Users
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .Where(p => request.Ids.Contains(p.Id))
            .ToListAsync(cancellationToken);

        // Staff accounts only, except for a global admin: a customer's contact details are read
        // through the reservation, sale or claim the caller is allowed to open, never by bare id.
        if (!_currentUser.IsGlobalAdmin)
        {
            users = users
                .Where(u => u.UserRoles.Any(ur => ur.Role?.Name is string name && RoleCodes.Internal.Contains(RoleCodes.Normalize(name))))
                .ToList();
        }
        // Adapt the User entities to UserResponse models
        var response = users.Adapt<List<UserResponse>>();

        return response;
    }
}
