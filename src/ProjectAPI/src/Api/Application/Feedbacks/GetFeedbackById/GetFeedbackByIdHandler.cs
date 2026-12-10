using ProjectAPI.Api.Application.Common.Exceptions;
using ProjectAPI.Api.Application.Common.Models;
using ProjectAPI.Domain.FeedBacks.Entities;
using ProjectAPI.Domain.FeedBacks.Interfaces;
using System.Linq.Expressions;

namespace ProjectAPI.Api.Application.Feedbacks.GetFeedbackById;

/// <summary>
/// Handler for retrieving feedback details along with user and project info.
/// </summary>
public class GetFeedbackByIdHandler : IRequestHandler<GetFeedbackByIdQuery, FeedbackDetailsResponse>
{
    private readonly IFeedbackRepository _feedbackRepository;
    private readonly Common.Security.ProjectScopeService _projectScope;
    private readonly Common.Security.ICurrentUser _currentUser;
    private readonly ProjectAPI.Infrastructure.Context.ApplicationDbContext _db;

    public GetFeedbackByIdHandler(IFeedbackRepository feedbackRepository, Common.Security.ProjectScopeService projectScope,
        Common.Security.ICurrentUser currentUser, ProjectAPI.Infrastructure.Context.ApplicationDbContext db)
    {
        _feedbackRepository = feedbackRepository;
        _projectScope = projectScope;
        _currentUser = currentUser;
        _db = db;
    }

    public async Task<FeedbackDetailsResponse> Handle(GetFeedbackByIdQuery request, CancellationToken cancellationToken)
    {
        var includes = new Expression<Func<Feedback, object>>[]
            {
                f => f.User,
                f => f.FeedBack_Project
            };

        var feedback = (await _feedbackRepository.Find(f => f.Id == request.FeedbackId, includes)).FirstOrDefault();

        // A buyer reads their own review; staff read the reviews of their projects. Anything else is "not found".
        if (feedback is not null)
        {
            var isInternal = _currentUser.Roles.Any(r => ProjectAPI.Domain.Users.Entities.RoleCodes.Internal.Contains(ProjectAPI.Domain.Users.Entities.RoleCodes.Normalize(r)));
            var allowed = isInternal
                ? await FeedbackScope.AllowedBuildingsAsync(_projectScope, _db, cancellationToken) is not { } buildings
                  || (feedback.ProjectId is Guid building && buildings.Contains(building))
                : string.Equals(feedback.UserId, _currentUser.UserId, StringComparison.Ordinal);
            if (!allowed) feedback = null;
        }

        return feedback == null
            ? throw new NotFoundException("Feedback not found.")
            : new FeedbackDetailsResponse
        {
            FeedbackId = feedback.Id,
            User = new UserDto
            {
                Id = feedback.User.Id,
                UserName = feedback.User.UserName!,
                Email = feedback.User.Email!
            },
            Project = feedback.FeedBack_Project != null ? new ImmeubleResponse
            {
                Id = feedback.FeedBack_Project.Id,
                Name = feedback.FeedBack_Project.Name,
                Location = feedback.FeedBack_Project.Location,
                Type =feedback.FeedBack_Project.Type ?? string.Empty,
                MinPrice = 0,
                MaxPrice = 0
            } : null,
            Rating = feedback.Rating,
            Comments = feedback.Comments,
            Attachments = feedback.Attachments,
            CreatedAt = feedback.CreatedAt
        };
    }
}
