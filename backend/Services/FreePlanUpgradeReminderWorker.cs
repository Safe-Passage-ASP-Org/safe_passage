using Microsoft.EntityFrameworkCore;
using SafePassage.Api.Data;
using SafePassage.Api.Models;

namespace SafePassage.Api.Services;

public sealed class FreePlanUpgradeReminderWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<FreePlanUpgradeReminderWorker> logger) : BackgroundService
{
    private static readonly TimeSpan ReminderInterval = TimeSpan.FromHours(3);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SendDueRemindersAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Free plan Pro reminder check failed.");
            }

            await Task.Delay(CheckInterval, stoppingToken);
        }
    }

    private async Task SendDueRemindersAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var pushSender = scope.ServiceProvider.GetRequiredService<IUserNotificationPushSender>();
        var now = DateTimeOffset.UtcNow;

        var proUserIds = await dbContext.UserSubscriptions.AsNoTracking()
            .Where(subscription => subscription.Status == SubscriptionStatus.Active
                && (subscription.PlanCode == "pro-monthly" || subscription.PlanCode == "pro-annual")
                && (subscription.CurrentPeriodEnd == null || subscription.CurrentPeriodEnd > now))
            .Select(subscription => subscription.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var lastReminderByUser = await dbContext.UserNotifications.AsNoTracking()
            .Where(notification => notification.Category == "UpgradeReminder")
            .GroupBy(notification => notification.UserId)
            .Select(group => new { UserId = group.Key, SentAt = group.Max(notification => notification.CreatedAt) })
            .ToDictionaryAsync(item => item.UserId, item => item.SentAt, cancellationToken);

        var freeUsers = await dbContext.Users.AsNoTracking()
            .Where(user => user.IsActive
                && user.Role.ToLower() != "admin"
                && user.Role.ToLower() != "administrator"
                && user.Role.ToLower() != "super admin"
                && !proUserIds.Contains(user.Id))
            .Select(user => user.Id)
            .ToListAsync(cancellationToken);

        var notifications = freeUsers
            .Where(userId => !lastReminderByUser.TryGetValue(userId, out var sentAt)
                || now - sentAt >= ReminderInterval)
            .Select(userId => new UserNotification
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Category = "UpgradeReminder",
                Title = "Get more with Safe Passage Pro",
                Message = "Upgrade to Pro for browser extension autofill, more trusted devices, and more saved logins.",
                Href = "/subscription",
                CreatedAt = now
            })
            .ToList();

        if (notifications.Count == 0)
            return;

        dbContext.UserNotifications.AddRange(notifications);
        await dbContext.SaveChangesAsync(cancellationToken);

        var notificationUserIds = notifications.Select(notification => notification.UserId).ToArray();
        var tokensByUser = await dbContext.Devices.AsNoTracking()
            .Where(device => notificationUserIds.Contains(device.UserId)
                && device.Status == DeviceStatus.Active
                && device.PushToken != null)
            .Select(device => new { device.UserId, device.PushToken })
            .ToListAsync(cancellationToken);

        foreach (var notification in notifications)
        {
            var tokens = tokensByUser
                .Where(device => device.UserId == notification.UserId)
                .Select(device => device.PushToken!);
            await pushSender.SendAsync(
                tokens,
                notification.Title,
                notification.Message,
                notification.Id,
                notification.Href,
                cancellationToken);
        }

        logger.LogInformation("Sent {ReminderCount} Free plan Pro reminders.", notifications.Count);
    }
}
