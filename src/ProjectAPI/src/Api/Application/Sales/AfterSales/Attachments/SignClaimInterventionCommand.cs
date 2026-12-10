using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using ProjectAPI.Api.Application.Common.Exceptions;
using ProjectAPI.Api.Application.Common.Security;
using ProjectAPI.Api.Application.Sales.AfterSales.ClaimDetail;
using ProjectAPI.Domain.Common.Interfaces;
using ProjectAPI.Domain.Sales.Entities;
using ProjectAPI.Infrastructure.Context;

namespace ProjectAPI.Api.Application.Sales.AfterSales.Attachments;

/// <summary>
/// The buyer signs on the technician's phone at the end of an intervention.
/// The drawn signature is kept as a PNG attachment (phase SIGNATURE) and a
/// "travaux effectués" message records who signed and when, so the sign-off
/// shows in the claim's thread for the desk and the buyer alike. Only the
/// assigned technician or a supervisor may record it, and only once the work
/// has started (in progress, waiting for the customer, or resolved).
/// </summary>
public class SignClaimInterventionCommand : IRequest<ClaimAttachmentResponse>
{
    public Guid ClaimId { get; set; }
    public string SignerName { get; set; } = string.Empty;
    public IFormFile File { get; set; } = null!;
}

public static class ClaimSignature
{
    public const string Phase = "SIGNATURE";
    public const long MaxSizeBytes = 2 * 1024 * 1024;
    public const int MaxNameLength = 120;

    public static readonly ClaimStatus[] SignableStatuses =
    {
        ClaimStatus.InProgress,
        ClaimStatus.WaitingCustomer,
        ClaimStatus.Resolved,
    };
}

public class SignClaimInterventionHandler : IRequestHandler<SignClaimInterventionCommand, ClaimAttachmentResponse>
{
    private readonly ApplicationDbContext _db;
    private readonly IBlobStorageService _blobStorage;
    private readonly ICurrentUser _currentUser;
    private readonly ProjectScopeService _projectScope;

    public SignClaimInterventionHandler(ApplicationDbContext db, IBlobStorageService blobStorage, ICurrentUser currentUser, ProjectScopeService projectScope)
    {
        _db = db;
        _blobStorage = blobStorage;
        _currentUser = currentUser;
        _projectScope = projectScope;
    }

    public async Task<ClaimAttachmentResponse> Handle(SignClaimInterventionCommand request, CancellationToken ct)
    {
        var claim = await _db.Set<AfterSaleClaim>().FirstOrDefaultAsync(c => c.Id == request.ClaimId, ct)
            ?? throw new NotFoundException($"Claim {request.ClaimId} not found.");

        await ClaimAccessPolicy.EnsureCanAccessAsync(_db, _projectScope, _currentUser, claim, ct);
        if (!ClaimAccessPolicy.IsSupervisor(_currentUser) && !ClaimAccessPolicy.IsAssignedTechnician(_currentUser, claim))
        {
            throw BusinessRuleException.BuyerScopeDenied();
        }

        if (!ClaimSignature.SignableStatuses.Contains(claim.Status))
        {
            throw new BusinessRuleException(BusinessErrorCodes.InvalidStatusTransition,
                "Le client signe une fois l'intervention commencée : passez d'abord la réclamation « En intervention ».",
                StatusCodes.Status409Conflict);
        }

        var signer = (request.SignerName ?? string.Empty).Trim();
        if (signer.Length == 0 || signer.Length > ClaimSignature.MaxNameLength)
        {
            throw new Common.Exceptions.ValidationException(new[]
            {
                new FluentValidation.Results.ValidationFailure("SignerName", $"Le nom du signataire est obligatoire ({ClaimSignature.MaxNameLength} caractères au plus)."),
            });
        }

        if (request.File is null || request.File.Length == 0
            || !string.Equals(request.File.ContentType, "image/png", StringComparison.OrdinalIgnoreCase)
            || request.File.Length > ClaimSignature.MaxSizeBytes)
        {
            throw new Common.Exceptions.ValidationException(new[]
            {
                new FluentValidation.Results.ValidationFailure("File", "La signature doit être une image PNG de 2 Mo au plus."),
            });
        }

        var blobName = $"{claim.Id}/{Guid.NewGuid()}_signature.png";
        await using (var stream = request.File.OpenReadStream())
        {
            var url = await _blobStorage.ForContainer(ClaimAttachmentStorage.ContainerName)
                .UploadAsync(blobName, stream, "image/png", ct);

            var now = DateTime.UtcNow;
            var attachment = new ClaimAttachment
            {
                Id = Guid.NewGuid(),
                ClaimId = claim.Id,
                Url = url,
                FileName = $"Signature du client - {signer}.png",
                ContentType = "image/png",
                Phase = ClaimSignature.Phase,
                SizeBytes = request.File.Length,
                UploadedByUserId = _currentUser.UserId,
                UploadedAt = now,
            };
            _db.Add(attachment);

            _db.Add(new ClaimComment
            {
                Id = Guid.NewGuid(),
                ClaimId = claim.Id,
                AuthorUserId = _currentUser.UserId!,
                Message = $"Intervention signée sur place par le client : {signer}.",
                Kind = ClaimCommentKinds.WorkDone,
                CreatedAt = now,
            });

            claim.UpdatedAt = now;
            await _db.SaveChangesAsync(ct);

            return new ClaimAttachmentResponse
            {
                Id = attachment.Id,
                ClaimId = attachment.ClaimId,
                FileName = attachment.FileName,
                ContentType = attachment.ContentType,
                SizeBytes = attachment.SizeBytes,
                UploadedAt = attachment.UploadedAt,
            };
        }
    }
}
