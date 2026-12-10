using ProjectAPI.Api.Application.Common.Models;
using ProjectAPI.Domain.Identity.Interfaces;

namespace ProjectAPI.Api.Application.Identity.Users.GetUsersByRole;


/// <summary>
/// Handler for retrieving users by role.
/// </summary>
public class GetUsersByRoleHandler : IRequestHandler<GetUsersByRoleQuery, List<UserResponse>>
{
    private readonly IUserRepository _repository;

    /// <summary>
    /// Initializes a new instance of the <see cref="GetUsersByRoleHandler"/> class.
    /// </summary>
    /// <param name="repository">The user repository.</param>
    public GetUsersByRoleHandler(IUserRepository repository)
    {
        _repository = repository;
    }

    /// <summary>
    /// Handles the request to retrieve users by role.
    /// </summary>
    /// <param name="request">The query request.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A list of users with the specified role.</returns>
    public async Task<List<UserResponse>> Handle(GetUsersByRoleQuery request, CancellationToken cancellationToken)
    {
        // Staff pickers only: listing BUYER or PROSPECT would hand any staff account (a technician,
        // the agent of another project) the name, e-mail and phone of every customer. Normalize
        // maps an unknown string to PROSPECT, so made-up names are refused here too.
        if (!ProjectAPI.Domain.Users.Entities.RoleCodes.Internal.Contains(ProjectAPI.Domain.Users.Entities.RoleCodes.Normalize(request.Role)))
        {
            throw new Common.Exceptions.ValidationException(new[]
            {
                new ValidationFailure("Role", "Seuls les comptes internes peuvent être listés par rôle.")
            });
        }

        var users = await _repository.GetUsersByRole(request.Role);

        // Adapt the User entities to UserResponse models
        var response = users.Adapt<IEnumerable<UserResponse>>().ToList();

        return response;
    }
}

