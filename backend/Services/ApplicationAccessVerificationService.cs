using Microsoft.EntityFrameworkCore;
using SafePassage.Api.Data;
using SafePassage.Api.Models;

namespace SafePassage.Api.Services;

public sealed record ApplicationAccessVerificationResult(
    bool Allowed,
    string Reason,
    Guid ApplicationId,
    bool RequiresTrustedDevice,
    DateTimeOffset EvaluatedAt);

public interface IApplicationAccessVerificationService
{
    Task<ApplicationAccessVerificationResult> VerifyAsync(
        Guid userId,
        string? deviceId,
        Guid applicationId,
        CancellationToken cancellationToken);
}

public sealed class ApplicationAccessVerificationService(
    ApplicationDbContext dbContext,
    ISecurityPolicyEvaluator policyEvaluator) : IApplicationAccessVerificationService
{
    public async Task<ApplicationAccessVerificationResult> VerifyAsync(
        Guid userId,
        string? deviceId,
        Guid applicationId,
        CancellationToken cancellationToken)
    {
        var user = await dbContext.Users.AsNoTracking()
            .Where(candidate => candidate.Id == userId)
            .Select(candidate => new { candidate.Id, candidate.IsActive })
            .SingleOrDefaultAsync(cancellationToken);

        if (user is null || !user.IsActive)
            return await DenyAsync(applicationId, user is null ? null : user.Id, "account_inactive", cancellationToken);

        var applicationLaunchUrl = await dbContext.Applications.AsNoTracking()
            .Where(application => application.Id == applicationId)
            .Select(application => application.LaunchUrl)
            .SingleOrDefaultAsync(cancellationToken);
        if (applicationLaunchUrl is null)
            return await DenyAsync(applicationId, userId, "application_not_found", cancellationToken);

        var hasOrganizationAssignment = await dbContext.ApplicationOrganizationAccesses
            .AnyAsync(access => access.ApplicationId == applicationId
                && dbContext.Organizations.Any(organization => organization.Id == access.OrganizationId
                    && organization.IsActive
                    && dbContext.OrganizationMemberships.Any(membership =>
                        membership.OrganizationId == organization.Id
                        && membership.UserId == userId
                        && membership.Status == OrganizationMembershipStatus.Active)),
                cancellationToken);

        var hasSharedShortcutAssignment = false;
        if (!hasOrganizationAssignment)
        {
            var sharedShortcutUrls = await dbContext.OrganizationApplicationShortcutAccesses.AsNoTracking()
                .Where(access => access.Organization.IsActive
                    && access.Organization.Memberships.Any(membership =>
                        membership.UserId == userId
                        && membership.Status == OrganizationMembershipStatus.Active))
                .Select(access => access.Shortcut.LaunchUrl)
                .ToListAsync(cancellationToken);
            hasSharedShortcutAssignment = sharedShortcutUrls.Any(shortcutUrl =>
                IsSameApplicationUrl(shortcutUrl, applicationLaunchUrl));
        }

        if (!hasOrganizationAssignment && !hasSharedShortcutAssignment)
            return await DenyAsync(applicationId, userId, "access_not_assigned", cancellationToken);

        var policy = await policyEvaluator.EvaluateAsync(cancellationToken);
        if (!policy.IsValid)
            return await DenyAsync(applicationId, userId, "security_policy_unavailable", cancellationToken);

        if (policy.RequiresTrustedDevice)
        {
            var device = !string.IsNullOrWhiteSpace(deviceId)
                ? await dbContext.Devices.AsNoTracking().SingleOrDefaultAsync(candidate =>
                    candidate.DeviceId == deviceId
                    && candidate.UserId == userId
                    && candidate.Status == DeviceStatus.Active
                    && candidate.TrustStatus == DeviceTrustStatus.Trusted,
                    cancellationToken)
                : null;

            if (device is null)
                return await DenyAsync(applicationId, userId, "trusted_device_required", cancellationToken, true);

            var posture = DevicePostureEvaluator.Evaluate(device, policy);
            if (!posture.IsCompliant)
                return await DenyAsync(applicationId, userId, "device_posture_noncompliant", cancellationToken, true);
        }
        else if (policy.RequiresScreenLock || policy.BlocksRootedDevices || policy.BlocksJailbrokenDevices)
        {
            var device = !string.IsNullOrWhiteSpace(deviceId)
                ? await dbContext.Devices.AsNoTracking().SingleOrDefaultAsync(candidate =>
                    candidate.DeviceId == deviceId
                    && candidate.UserId == userId
                    && candidate.Status == DeviceStatus.Active,
                    cancellationToken)
                : null;

            if (device is null || !DevicePostureEvaluator.Evaluate(device, policy).IsCompliant)
                return await DenyAsync(applicationId, userId, "device_posture_noncompliant", cancellationToken, false);
        }

        dbContext.ActivityLogs.Add(CreateActivity(userId, applicationId, ActivityLogStatus.Success));
        await dbContext.SaveChangesAsync(cancellationToken);
        return new(true, "access_granted", applicationId, policy.RequiresTrustedDevice, DateTimeOffset.UtcNow);
    }

    private static bool IsSameApplicationUrl(string shortcutUrl, string applicationUrl)
    {
        if (!Uri.TryCreate(shortcutUrl, UriKind.Absolute, out var shortcutUri)
            || !Uri.TryCreate(applicationUrl, UriKind.Absolute, out var applicationUri))
            return false;

        return string.Equals(shortcutUri.Scheme, applicationUri.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(shortcutUri.Host, applicationUri.Host, StringComparison.OrdinalIgnoreCase)
            && shortcutUri.Port == applicationUri.Port
            && string.Equals(shortcutUri.AbsolutePath.TrimEnd('/'), applicationUri.AbsolutePath.TrimEnd('/'), StringComparison.Ordinal);
    }

    private async Task<ApplicationAccessVerificationResult> DenyAsync(
        Guid applicationId,
        Guid? userId,
        string reason,
        CancellationToken cancellationToken,
        bool requiresTrustedDevice = false)
    {
        dbContext.ActivityLogs.Add(CreateActivity(userId, applicationId, ActivityLogStatus.Denied));
        await dbContext.SaveChangesAsync(cancellationToken);
        return new(false, reason, applicationId, requiresTrustedDevice, DateTimeOffset.UtcNow);
    }

    private static ActivityLog CreateActivity(Guid? userId, Guid applicationId, ActivityLogStatus status) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        Timestamp = DateTimeOffset.UtcNow,
        Action = "Application Access Verification",
        Resource = applicationId.ToString(),
        Status = status
    };
}
