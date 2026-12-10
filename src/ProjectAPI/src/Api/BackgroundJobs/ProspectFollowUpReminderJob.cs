using Microsoft.EntityFrameworkCore;
using ProjectAPI.Api.Application.Common.Notifications;
using ProjectAPI.Infrastructure.Context;

namespace ProjectAPI.Api.BackgroundJobs;

/// <summary>
/// Reminds the assigned staff member when a prospect follow-up ("relance")
/// falls due: one in-app notification per follow-up, sent once.
/// </summary>
public class ProspectFollowUpReminderJob : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    private readonly IServiceProvider _services;
    private readonly ILogger<ProspectFollowUpReminderJob> _logger;

    public ProspectFollowUpReminderJob(IServiceProvider services, ILogger<ProspectFollowUpReminderJob> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(50), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SendDueAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[ProspectFollowUpReminder] Pass failed.");
            }

            try { await Task.Delay(Interval, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task SendDueAsync(CancellationToken ct)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();

        var now = DateTime.UtcNow;
        var due = await db.ProspectFollowUps
            .Include(f => f.CrmContact)
            .Where(f => f.CompletedAt == null && f.ReminderSentAt == null && f.DueAt <= now)
            .OrderBy(f => f.DueAt)
            .Take(200)
            .ToListAsync(ct);

        foreach (var followUp in due)
        {
            var name = $"{followUp.CrmContact.FirstName} {followUp.CrmContact.LastName}".Trim();
            await notifications.NotifyAsync(followUp.AssignedToUserId, "PROSPECT_FOLLOW_UP",
                "Relance prospect à faire",
                $"{name} : {followUp.Note}",
                followUp.CrmContactId, "CrmContact", ct);
            followUp.ReminderSentAt = now;
        }

        if (due.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("[ProspectFollowUpReminder] {Count} reminder(s) sent.", due.Count);
        }
    }
}
