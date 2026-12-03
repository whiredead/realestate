using Microsoft.EntityFrameworkCore;
using ProjectAPI.Api.Application.Common.Exceptions;
using ProjectAPI.Api.Application.Common.Security;
using ProjectAPI.Domain.Projects.Entities;
using ProjectAPI.Infrastructure.Context;

namespace ProjectAPI.Api.Application.Projects.ArchiveProject;

/// <summary>
/// Archives a project (GLOBAL_ADMIN only): hidden from the public site and the default admin lists,
/// read-only, every record and its history kept. The alternative to deleting a project that has history.
/// </summary>
public class ArchiveProjectCommand : IRequest<ArchiveProjectResponse>
{
    public Guid ProjectId { get; set; }
    public string? Reason { get; set; }
}

/// <summary>Restores an archived project (GLOBAL_ADMIN only): visible and editable again, as before.</summary>
public class RestoreProjectCommand : IRequest<ArchiveProjectResponse>
{
    public Guid ProjectId { get; set; }
}

public class ArchiveProjectResponse
{
    public Guid ProjectId { get; set; }
    public bool IsArchived { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class ArchiveProjectHandler :
    IRequestHandler<ArchiveProjectCommand, ArchiveProjectResponse>,
    IRequestHandler<RestoreProjectCommand, ArchiveProjectResponse>
{
    private readonly ApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;

    public ArchiveProjectHandler(ApplicationDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<ArchiveProjectResponse> Handle(ArchiveProjectCommand request, CancellationToken ct)
    {
        var project = await LoadAsync(request.ProjectId, "archiver", ct);
        if (project.IsArchived)
            throw new BusinessRuleException(BusinessErrorCodes.InvalidStatusTransition, "Ce projet est déjà archivé.", StatusCodes.Status409Conflict);

        project.IsArchived = true;
        project.ArchivedAt = DateTime.UtcNow;
        project.ArchivedBy = _currentUser.UserId;
        project.ArchiveReason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        await _db.SaveChangesAsync(ct);

        return new ArchiveProjectResponse
        {
            ProjectId = project.Id,
            IsArchived = true,
            Message = "Projet archivé : il n'apparaît plus sur le site et reste consultable en lecture seule."
        };
    }

    public async Task<ArchiveProjectResponse> Handle(RestoreProjectCommand request, CancellationToken ct)
    {
        var project = await LoadAsync(request.ProjectId, "restaurer", ct);
        if (!project.IsArchived)
            throw new BusinessRuleException(BusinessErrorCodes.InvalidStatusTransition, "Ce projet n'est pas archivé.", StatusCodes.Status409Conflict);

        project.IsArchived = false;
        project.ArchivedAt = null;
        project.ArchivedBy = null;
        project.ArchiveReason = null;
        await _db.SaveChangesAsync(ct);

        return new ArchiveProjectResponse
        {
            ProjectId = project.Id,
            IsArchived = false,
            Message = "Projet restauré : il est de nouveau visible et modifiable."
        };
    }

    private async Task<Project> LoadAsync(Guid projectId, string verb, CancellationToken ct)
    {
        if (!_currentUser.IsGlobalAdmin)
            throw new BusinessRuleException(BusinessErrorCodes.Unauthorized,
                $"Seul un administrateur global peut {verb} un projet.", StatusCodes.Status403Forbidden);

        return await _db.Set<Project>().FirstOrDefaultAsync(p => p.Id == projectId, ct)
            ?? throw new NotFoundException($"Project {projectId} not found.");
    }
}
