namespace ProjectAPI.Api.Application.Internal.ProvisionInternalUser;

public class ProvisionInternalUserResponse
{
    /// <summary>An unverified self-registered account was taken over by the invitation holder: end its sessions.</summary>
    public bool TookOverUnverifiedAccount { get; set; }

    public required string UserId { get; init; }
    public required string Email { get; init; }

    /// <summary>True if this call found and reused an existing account (attached a role) rather than creating one.</summary>
    public required bool WasExistingAccount { get; init; }

    public required IReadOnlyList<string> RolesAfter { get; init; }
}
