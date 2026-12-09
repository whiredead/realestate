using ProjectAPI.Api.Application.Common.Media;
using ProjectAPI.Api.Application.Common.Security;
using ProjectAPI.Domain.Construction.Entities;
using ProjectAPI.Domain.Projects.Entities;
using ProjectAPI.Domain.Projects.Interfaces;
using ProjectAPI.Api.Application.Common.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ProjectAPI.Api.Application.Projects.UpdateProjects;

public class UpdateProjectHandler : IRequestHandler<UpdateProjectCommand, ProjectResponse>
{
    private readonly IProjectRepository _projectRepository;
    private readonly IQuartierRepository _quartierRepository;
    private readonly ProjectScopeService _projectScope;
    private readonly MediaUrlPolicy _media;
    private readonly Infrastructure.Context.ApplicationDbContext _db;
    private readonly ICurrentUser? _currentUser;

    public UpdateProjectHandler(
        IProjectRepository projectRepository,
        IQuartierRepository quartierRepository,
        ProjectScopeService projectScope,
        MediaUrlPolicy media,
        Infrastructure.Context.ApplicationDbContext db,
        ICurrentUser? currentUser = null)
    {
        _currentUser = currentUser;
        _projectRepository = projectRepository;
        _quartierRepository = quartierRepository;
        _projectScope = projectScope;
        _media = media;
        _db = db;
    }

    public async Task<ProjectResponse> Handle(UpdateProjectCommand request, CancellationToken cancellationToken)
    {
        var project = await _projectRepository.GetByIDAsync(request.Id)
            ?? throw new NotFoundException($"Project with ID {request.Id} not found.");

        await _projectScope.EnsureProjectNotArchivedAsync(request.Id, cancellationToken);

        // §7.2 — only what the client is ADDING is checked. An edit form resends
        // the images it was given, so validating the whole list would make a
        // project whose catalogue predates this policy unsavable for a reason
        // that has nothing to do with the edit being made (§9 — existing data
        // is preserved, not retroactively rejected).
        _media.EnsureImageUrls(request.Images, "Images", project.Images);
        if (request.Module3DLink is not null && request.Module3DLink != project.Module3DLink)
        {
            _media.Ensure3DLink(request.Module3DLink, "Module3DLink");
        }
        _media.EnsureImageUrl(request.QuartierImages, "QuartierImages");
        await ProjectTypeBienLinks.EnsureQuartierExistsAsync(_db, request.QuartierId, cancellationToken);

        // Update Quartier if needed
        if (request.QuartierId.HasValue)
        {
            project.QuartierId = request.QuartierId;
        }
        else if (!string.IsNullOrEmpty(request.QuartierName))
        {
            var newQuartier = new Quartier
            {
                Id = Guid.NewGuid(),
                Name = request.QuartierName!,
                Description = request.QuartierDescription ?? "",
                Images = request.QuartierImages ?? ""
            };

            await _quartierRepository.InsertAsync(newQuartier);
            await _quartierRepository.SaveAsync();
            project.QuartierId = newQuartier.Id;
        }

        // Update project fields
        project.Name = request.Name ?? project.Name;
        project.Location = request.Location ?? project.Location;
        project.Address = request.Address ?? project.Address;
        project.Description = request.Description ?? project.Description;
        project.Module3DLink = request.Module3DLink ?? project.Module3DLink;
        project.Images = request.Images ?? project.Images;
        project.Type = request.Type ?? project.Type;

        // The project's ONE status (sur plan / en livraison / finalisé) can be changed from the edit form.
        // The Construction panel's "Terminer le projet" stays the guided route (it checks 100% progress);
        // changing it here skips that check, so every change leaves an internal audit entry (who, from,
        // to, when). A finalised project never gets here: the read-only guard refuses every write on it.
        if (!string.IsNullOrWhiteSpace(request.StatusGlobal))
        {
            var targetStatus = ProjectStatusCodes.Normalize(request.StatusGlobal);
            var currentStatus = ProjectStatusCodes.Normalize(project.StatusGlobal);
            if (targetStatus != currentStatus)
            {
                var decidedAt = DateTime.UtcNow;
                var actorUserId = _currentUser?.UserId;
                project.StatusGlobal = targetStatus;
                _db.Add(new ConstructionUpdate
                {
                    Id = Guid.NewGuid(),
                    ProjectId = project.Id,
                    VersionNo = 1,
                    ProgressPercent = project.OverAllProgress,
                    TitleFr = "Changement de statut",
                    TitleEn = "Status change",
                    DescriptionFr = $"Statut modifié de {currentStatus} à {targetStatus} depuis la fiche projet " +
                                    $"par {actorUserId ?? "?"} le {decidedAt:yyyy-MM-dd HH:mm} UTC.",
                    Visibility = UpdateVisibility.Internal,
                    AuthorUserId = actorUserId,
                    PublishedAt = decidedAt,
                    CreatedAt = decidedAt
                });
            }
        }

        project.OverAllProgress = request.OverallProgress ?? project.OverAllProgress;

        // §8 — takes effect for sales opened from now on; sales already created
        // carry their own frozen copy and are unaffected.
        project.WarrantyMonths = request.WarrantyMonths ?? project.WarrantyMonths;

        // BaseRepository.Update already persists (it awaits SaveAsync internally).
        // The previous code fired Update() un-awaited AND then called SaveAsync()
        // again, racing two operations on the same DbContext → 500 "a second
        // operation was started on this context". Await the single save.
        await _projectRepository.Update(project);

        if (request.TypeBienIds is not null)
        {
            await ProjectTypeBienLinks.SyncAsync(_db, project.Id, request.TypeBienIds, cancellationToken);
        }

        return new ProjectResponse
        {
            Id = project.Id,
            Name = project.Name,
            Location = project.Location,
            Address = project.Address,
            Description = project.Description,
            Images = project.Images,
            Module3DLink = project.Module3DLink,
            QuartierId = project.QuartierId,
            StatusGlobal = project.StatusGlobal,
            WarrantyMonths = project.WarrantyMonths,
        };
    }
}
