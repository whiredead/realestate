using Microsoft.AspNetCore.Identity;
using ProjectAPI.Api.Application.Common.Exceptions;
using ProjectAPI.Domain.FeedBacks.Entities;
using ProjectAPI.Domain.FeedBacks.Interfaces;
using ProjectAPI.Domain.Immeubles.Entities;
using ProjectAPI.Domain.Immeubles.Interfaces;
using ProjectAPI.Domain.Users.Entities;
using Microsoft.EntityFrameworkCore;
using ProjectAPI.Api.Application.Common.Security;
using ProjectAPI.Domain.Sales.Entities;
using ProjectAPI.Infrastructure.Context;

namespace ProjectAPI.Api.Application.Feedbacks.SubmitFeedback;

/// <summary>
/// Handler for submitting feedback on a project or the application.
/// 08/12 review: only a client who actually bought may leave a review. The author is the
/// signed-in account (never a user id sent in the body), and they must hold a confirmed
/// sale, in that building when one is given.
/// </summary>
public class SubmitFeedbackHandler : IRequestHandler<SubmitFeedbackCommand, string>
{
    private readonly IFeedbackRepository _feedbackRepository;
    private readonly IImmeubleRepository _projectRepository;
    private readonly ApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;

    public SubmitFeedbackHandler(IFeedbackRepository feedbackRepository, IImmeubleRepository projectRepository, ApplicationDbContext db, ICurrentUser currentUser)
    {
        _feedbackRepository = feedbackRepository;
        _projectRepository = projectRepository;
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<string> Handle(SubmitFeedbackCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUser.UserId
            ?? throw new BusinessRuleException(BusinessErrorCodes.Unauthorized, "Connectez-vous pour laisser un avis.", StatusCodes.Status401Unauthorized);

        Immeuble project = null;
        if (request.ProjectId.HasValue)
        {
            project = await _projectRepository.GetByIDAsync(request.ProjectId.Value);
            if (project == null)
            {
                throw new NotFoundException("Project not found.");
            }
        }

        var hasBought = await _db.Set<Sale>().AnyAsync(s =>
            s.BuyerId == userId
            && s.Status == SaleStatus.Confirmed
            && (!request.ProjectId.HasValue || s.Unit.ProjectId == request.ProjectId.Value), cancellationToken);
        if (!hasBought)
        {
            throw new BusinessRuleException(
                BusinessErrorCodes.Unauthorized,
                "Seul un client ayant acheté un bien peut laisser un avis.",
                StatusCodes.Status403Forbidden);
        }

        var feedback = new Feedback
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = request.ProjectId,
            Rating = request.Rating,
            Comments = request.Comments,
            Attachments = request.Attachements,
            CreatedAt = DateTime.UtcNow
        };

        await _feedbackRepository.InsertAsync(feedback);
        await _feedbackRepository.SaveAsync();

        return "Feedback submitted successfully.";
    }
}
