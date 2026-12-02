using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafePassage.Api.Data;
using SafePassage.Api.Middleware;
using SafePassage.Api.Models;
using SafePassage.Api.Services;
using SafePassage.Api.Contracts.Subscriptions;

namespace SafePassage.Api.Controllers;

[Authorize]
[SensitiveApplication]
[ApiController]
[Route("api/activity")]
public sealed class ActivityController(ApplicationDbContext dbContext, ISubscriptionService? subscriptionService = null) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetActivities(CancellationToken cancellationToken)
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(claim, out var userId))
            return Unauthorized();

        var entitlements = subscriptionService is null
            ? new SubscriptionEntitlementsResponse("free", false, 2, 5, 7, false)
            : await subscriptionService.GetUserEntitlementsAsync(userId, cancellationToken);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-entitlements.ActivityHistoryDays);
        var resultLimit = entitlements.IsPro ? 250 : 25;
        var activityQuery = dbContext.ActivityLogs.AsNoTracking()
            .Where(activity => activity.TargetUserId == userId
                || (activity.TargetUserId == null && activity.UserId == userId));
        List<ActivityLog> userLogs;
        if (dbContext.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            // SQLite cannot translate DateTimeOffset comparisons or ordering.
            userLogs = (await activityQuery.ToListAsync(cancellationToken))
                .Where(log => log.Timestamp >= cutoff)
                .OrderByDescending(log => log.Timestamp)
                .Take(resultLimit)
                .ToList();
        }
        else
        {
            userLogs = await activityQuery
                .Where(activity => activity.Timestamp >= cutoff)
                .OrderByDescending(activity => activity.Timestamp)
                .Take(resultLimit)
                .ToListAsync(cancellationToken);
        }

        var result = userLogs
            .Select(log =>
        {
            var isSuccess = log.Status == ActivityLogStatus.Success;
            var (icon, color) = log.Action.ToLowerInvariant() switch
            {
                var a when a.Contains("new device registered") && isSuccess => ("warning", "#f59e0b"),
                var a when a.Contains("login") && isSuccess => ("log-in", "#10b981"),
                var a when a.Contains("login") && !isSuccess => ("close-circle", "#ef4444"),
                var a when a.Contains("mfa") && isSuccess => ("shield-checkmark", "#10b981"),
                var a when a.Contains("mfa") && !isSuccess => ("warning", "#ef4444"),
                var a when a.Contains("device") => ("hardware-chip", isSuccess ? "#f59e0b" : "#ef4444"),
                var a when a.Contains("suspended") => ("ban", "#ef4444"),
                var a when a.Contains("app") => ("apps", "#0ea5e9"),
                _ => (isSuccess ? "shield-checkmark" : "close-circle", isSuccess ? "#10b981" : "#ef4444")
            };

            return new
            {
                id = log.Id.ToString(),
                action = log.Action,
                target = log.Resource,
                deviceId = log.DeviceId,
                reason = log.Reason,
                time = GetRelativeTime(log.Timestamp),
                icon,
                color
            };
        });

        return Ok(result);
    }

    private static string GetRelativeTime(DateTimeOffset timestamp)
    {
        var elapsed = DateTimeOffset.UtcNow - timestamp;
        if (elapsed.TotalMinutes < 1) return "Just now";
        if (elapsed.TotalMinutes < 60) return $"{(int)elapsed.TotalMinutes} mins ago";
        if (elapsed.TotalHours < 24) return $"{(int)elapsed.TotalHours} hours ago";
        if (elapsed.TotalDays < 7) return $"{(int)elapsed.TotalDays} days ago";
        return timestamp.ToString("MMM dd, yyyy");
    }
}
