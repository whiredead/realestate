using Microsoft.EntityFrameworkCore;
using ProjectAPI.Api.Application.Common.Security;
using ProjectAPI.Domain.Common.Interfaces;
using ProjectAPI.Domain.Reservations.Entities;
using ProjectAPI.Infrastructure.Context;

namespace ProjectAPI.Api.Application.Reservations.UploadReservationDocument;

public class UploadReservationDocumentHandler : IRequestHandler<UploadReservationDocumentCommand, UploadReservationDocumentResponse>
{
    /// <summary>
    /// Reservation documents (contracts, CIN scans, blueprints) live in their
    /// own container, separate from the public "images" container used by
    /// property photos — same connection (BlobStorageSettings), different
    /// container, chosen per call via IBlobStorageService.ForContainer.
    /// </summary>
    public const string ContainerName = "documents";

    private readonly ApplicationDbContext _db;
    private readonly IBlobStorageService _blobStorageService;
    private readonly ProjectScopeService _projectScope;
    private readonly ICurrentUser _currentUser;

    public UploadReservationDocumentHandler(
        ApplicationDbContext db,
        IBlobStorageService blobStorageService,
        ProjectScopeService projectScope,
        ICurrentUser currentUser)
    {
        _db = db;
        _blobStorageService = blobStorageService;
        _projectScope = projectScope;
        _currentUser = currentUser;
    }

    public async Task<UploadReservationDocumentResponse> Handle(UploadReservationDocumentCommand request, CancellationToken cancellationToken)
    {
        await _projectScope.EnsureReservationAccessAsync(request.ReservationId, cancellationToken);

        // KeyNotFoundException is not mapped by ApiExceptionFilter (it was a 500).
        var status = await _db.Set<Reservation>()
            .Where(r => r.Id == request.ReservationId)
            .Select(r => (ReservationStatus?)r.Status)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new Common.Exceptions.NotFoundException($"Reservation {request.ReservationId} not found.");

        Common.Reservations.ReservationDocumentPolicy.EnsureCanAdd(status);

        // The contract step has its own endpoints; a "signed contract" filed here would skip it.
        if (ReservationContractDocumentTypes.IsReserved(request.DocumentType))
        {
            throw new Common.Exceptions.BusinessRuleException(
                Common.Exceptions.BusinessErrorCodes.ValidationFailed,
                "Le contrat se dépose depuis l'étape « Contrat » de la réservation, pas comme pièce libre.");
        }

        // The type comes from the file's own bytes, never from what the browser declared:
        // a file stored as text/html would run as a page on the app's origin when opened.
        var inspected = await Common.Files.UploadedFileInspector.InspectAsync(request.File, nameof(request.File), cancellationToken);
        var blobName = $"{request.ReservationId}/{Guid.NewGuid()}_{inspected.FileName}";
        var contentType = inspected.ContentType;

        using var stream = request.File.OpenReadStream();
        var url = await _blobStorageService.ForContainer(ContainerName)
            .UploadAsync(blobName, stream, contentType, cancellationToken);

        var document = new ReservationDocument
        {
            Id = Guid.NewGuid(),
            ReservationId = request.ReservationId,
            FileName = inspected.FileName,
            Url = url,
            ContentType = contentType,
            SizeBytes = inspected.SizeBytes,
            DocumentType = request.DocumentType,
            UploadedAt = DateTime.UtcNow,
            UploadedBy = _currentUser.UserId,
        };

        _db.Set<ReservationDocument>().Add(document);
        await _db.SaveChangesAsync(cancellationToken);

        return new UploadReservationDocumentResponse
        {
            Id = document.Id,
            FileName = document.FileName,
            Url = document.Url,
            UploadedAt = document.UploadedAt,
        };
    }
}
