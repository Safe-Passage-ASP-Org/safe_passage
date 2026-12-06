using Microsoft.EntityFrameworkCore;
using SafePassage.Api.Contracts.Devices;
using SafePassage.Api.Data;
using SafePassage.Api.Models;

namespace SafePassage.Api.Services;

public enum DeviceManagementFailure
{
    None,
    UserUnavailable,
    DuplicateDevice,
    NotFound,
    InvalidSigningKey,
    SigningKeyAlreadyRegistered,
    PostureNonCompliant,
    PlanLimitReached,
    EmailUnverified,
    RecoveryCodeInvalid,
    RecoveryCodeThrottled,
    RecoveryCodeRequired
}

public sealed record DeviceManagementResult<T>(T? Response, DeviceManagementFailure Failure, string? Detail = null)
{
    public static DeviceManagementResult<T> Success(T response) => new(response, DeviceManagementFailure.None);
    public static DeviceManagementResult<T> Failed(DeviceManagementFailure failure, string? detail = null) => new(default, failure, detail);
}

public interface IDeviceManagementService
{
    Task<IReadOnlyList<DeviceResponse>> GetAllAsync(Guid requesterId, bool includeAll, CancellationToken cancellationToken);
    Task<DeviceManagementResult<DeviceResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<DeviceManagementResult<DeviceResponse>> RegisterAsync(Guid userId, DeviceRegistrationRequest request, CancellationToken cancellationToken);
    Task<DeviceManagementResult<DeviceResponse>> UpdatePostureAsync(Guid userId, DevicePostureUpdateRequest request, CancellationToken cancellationToken);
    Task<DeviceManagementResult<DeviceResponse>> EnrollSigningKeyAsync(Guid userId, DeviceSigningKeyRequest request, CancellationToken cancellationToken);
    Task<DeviceManagementResult<DeviceResponse>> RequestSigningKeyRecoveryAsync(Guid userId, DeviceSigningKeyRequest request, CancellationToken cancellationToken);
    Task<DeviceManagementResult<DeviceResponse>> CompleteSigningKeyRecoveryAsync(Guid userId, string deviceId, CancellationToken cancellationToken);
    Task<DeviceManagementResult<DeviceResponse>> TrustAsync(Guid id, Guid actorId, CancellationToken cancellationToken);
    Task<DeviceManagementResult<DeviceResponse>> RevokeAsync(Guid id, Guid actorId, CancellationToken cancellationToken);
}

public sealed class DeviceManagementService(
    ApplicationDbContext dbContext,
    ISecurityPolicyEvaluator? policyEvaluator = null,
    ISubscriptionService? subscriptionService = null) : IDeviceManagementService
{
    public async Task<IReadOnlyList<DeviceResponse>> GetAllAsync(
        Guid requesterId,
        bool includeAll,
        CancellationToken cancellationToken)
    {
        var query = dbContext.Devices.AsNoTracking();
        if (!includeAll)
            query = query.Where(device => device.UserId == requesterId);

        var devices = await query.ToListAsync(cancellationToken);
        devices.Sort((left, right) => right.RegistrationDate.CompareTo(left.RegistrationDate));
        return devices.Select(ToResponse).ToList();
    }

    public async Task<DeviceManagementResult<DeviceResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var device = await dbContext.Devices.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
        return device is null
            ? DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.NotFound)
            : DeviceManagementResult<DeviceResponse>.Success(ToResponse(device));
    }

    public async Task<DeviceManagementResult<DeviceResponse>> RegisterAsync(
        Guid userId,
        DeviceRegistrationRequest request,
        CancellationToken cancellationToken)
    {
        if (!MfaApprovalSignature.IsValidPublicKey(request.SigningPublicKey))
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.InvalidSigningKey);

        var userIsActive = await dbContext.Users.AnyAsync(
            user => user.Id == userId && user.IsActive,
            cancellationToken);
        if (!userIsActive)
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.UserUnavailable);

        var deviceId = request.DeviceId.Trim();
        var existingDevice = await dbContext.Devices.SingleOrDefaultAsync(
            candidate => candidate.UserId == userId && candidate.DeviceId == deviceId,
            cancellationToken);
        var canCompletePendingRegistration = existingDevice is
            {
                Status: DeviceStatus.PendingApproval,
                PendingSigningPublicKey: null
            }
            && string.Equals(existingDevice.SigningPublicKey, request.SigningPublicKey, StringComparison.Ordinal);
        if (existingDevice is not null && !canCompletePendingRegistration)
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.DuplicateDevice);

        if (subscriptionService is not null)
        {
            var entitlements = await subscriptionService.GetUserEntitlementsAsync(userId, cancellationToken);
            if (entitlements.MaxTrustedDevices is { } limit)
            {
                var enrolledCount = await dbContext.Devices.CountAsync(
                    candidate => candidate.UserId == userId
                        && candidate.Status != DeviceStatus.Disabled
                        && candidate.DeviceId != deviceId,
                    cancellationToken);
                if (enrolledCount >= limit)
                    return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.PlanLimitReached,
                        $"The Free plan allows up to {limit} trusted devices. Upgrade to Pro to add more devices.");
            }
        }

        var device = existingDevice ?? new Device
        {
            Id = Guid.NewGuid(),
            DeviceId = deviceId,
            RegistrationDate = DateTimeOffset.UtcNow,
            UserId = userId
        };
        device.DeviceId = deviceId;
        device.DeviceName = request.DeviceName.Trim();
        device.DeviceType = request.DeviceType.Trim();
        device.OS = request.OS.Trim();
        device.SigningPublicKey = request.SigningPublicKey;
        device.ScreenLockEnabled = request.Posture?.ScreenLockEnabled;
        device.IsRootedOrJailbroken = request.Posture?.IsRootedOrJailbroken;
        device.PostureUpdatedAt = request.Posture is not null ? DateTimeOffset.UtcNow : null;
        device.LastActiveDate = DateTimeOffset.UtcNow;

        var evaluator = policyEvaluator ?? new SecurityPolicyEvaluator(dbContext);
        var policy = await evaluator.EvaluateAsync(cancellationToken);
        var postureResult = DevicePostureEvaluator.Evaluate(device, policy);
        if (!postureResult.IsCompliant)
        {
            AddActivity(
                userId,
                userId,
                deviceId,
                "Device Registration Blocked",
                device.DeviceName,
                ActivityLogStatus.Denied,
                postureResult.FailureReason);
            await dbContext.SaveChangesAsync(cancellationToken);
            return DeviceManagementResult<DeviceResponse>.Failed(
                DeviceManagementFailure.PostureNonCompliant,
                postureResult.FailureReason);
        }

        device.Status = DeviceStatus.Active;
        device.TrustStatus = DeviceTrustStatus.Trusted;

        if (existingDevice is null)
            dbContext.Devices.Add(device);
        AddActivity(
            userId,
            userId,
            deviceId,
            "New Device Registered",
            device.DeviceName,
            ActivityLogStatus.Success,
            $"A new device ({device.DeviceName}) was registered to your account. Was this you? If not, disable it in My Devices and change your password.");
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.DuplicateDevice);
        }

        return DeviceManagementResult<DeviceResponse>.Success(ToResponse(device));
    }

    public async Task<DeviceManagementResult<DeviceResponse>> UpdatePostureAsync(
        Guid userId,
        DevicePostureUpdateRequest request,
        CancellationToken cancellationToken)
    {
        var device = await dbContext.Devices.SingleOrDefaultAsync(
            candidate => candidate.UserId == userId && candidate.DeviceId == request.DeviceId.Trim(),
            cancellationToken);
        if (device is null)
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.NotFound);

        device.ScreenLockEnabled = request.Posture?.ScreenLockEnabled;
        device.IsRootedOrJailbroken = request.Posture?.IsRootedOrJailbroken;
        device.PostureUpdatedAt = DateTimeOffset.UtcNow;
        AddActivity(userId, "Device Posture Updated", device.DeviceId, ActivityLogStatus.Success);
        await dbContext.SaveChangesAsync(cancellationToken);
        return DeviceManagementResult<DeviceResponse>.Success(ToResponse(device));
    }

    public async Task<DeviceManagementResult<DeviceResponse>> EnrollSigningKeyAsync(
        Guid userId,
        DeviceSigningKeyRequest request,
        CancellationToken cancellationToken)
    {
        if (!MfaApprovalSignature.IsValidPublicKey(request.SigningPublicKey))
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.InvalidSigningKey);

        var device = await dbContext.Devices.SingleOrDefaultAsync(candidate =>
            candidate.UserId == userId
            && candidate.DeviceId == request.DeviceId
            && candidate.Status == DeviceStatus.Active
            && candidate.TrustStatus == DeviceTrustStatus.Trusted,
            cancellationToken);
        if (device is null)
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.NotFound);

        if (!string.IsNullOrWhiteSpace(device.SigningPublicKey))
        {
            return string.Equals(device.SigningPublicKey, request.SigningPublicKey, StringComparison.Ordinal)
                ? DeviceManagementResult<DeviceResponse>.Success(ToResponse(device))
                : DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.SigningKeyAlreadyRegistered);
        }

        device.SigningPublicKey = request.SigningPublicKey;
        AddActivity(userId, "Device Signing Key Enrolled", device.DeviceId, ActivityLogStatus.Success);
        await dbContext.SaveChangesAsync(cancellationToken);
        return DeviceManagementResult<DeviceResponse>.Success(ToResponse(device));
    }

    public async Task<DeviceManagementResult<DeviceResponse>> RequestSigningKeyRecoveryAsync(
        Guid userId,
        DeviceSigningKeyRequest request,
        CancellationToken cancellationToken)
    {
        var device = await dbContext.Devices.SingleOrDefaultAsync(candidate =>
            candidate.UserId == userId
            && candidate.DeviceId == request.DeviceId,
            cancellationToken);
        if (device is null)
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.NotFound);

        if (!MfaApprovalSignature.IsValidPublicKey(request.SigningPublicKey))
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.InvalidSigningKey);

        if (request.Posture is not null)
        {
            device.ScreenLockEnabled = request.Posture.ScreenLockEnabled;
            device.IsRootedOrJailbroken = request.Posture.IsRootedOrJailbroken;
            device.PostureUpdatedAt = DateTimeOffset.UtcNow;
        }
        device.PendingSigningPublicKey = request.SigningPublicKey;
        AddActivity(userId, userId, device.DeviceId, "Device Signing Key Recovery Requested", device.DeviceName, ActivityLogStatus.Success, "Verification code sent to the account email address");
        await dbContext.SaveChangesAsync(cancellationToken);
        return DeviceManagementResult<DeviceResponse>.Success(ToResponse(device));
    }

    public async Task<DeviceManagementResult<DeviceResponse>> CompleteSigningKeyRecoveryAsync(
        Guid userId,
        string deviceId,
        CancellationToken cancellationToken)
    {
        var device = await dbContext.Devices.SingleOrDefaultAsync(candidate =>
            candidate.UserId == userId
            && candidate.DeviceId == deviceId
            && candidate.PendingSigningPublicKey != null
            && candidate.PendingSigningPublicKey != "", cancellationToken);
        if (device is null)
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.NotFound);

        var evaluator = policyEvaluator ?? new SecurityPolicyEvaluator(dbContext);
        var policy = await evaluator.EvaluateAsync(cancellationToken);
        var postureResult = DevicePostureEvaluator.Evaluate(device, policy);
        if (!postureResult.IsCompliant)
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.PostureNonCompliant, postureResult.FailureReason);

        device.SigningPublicKey = device.PendingSigningPublicKey;
        device.PendingSigningPublicKey = null;
        device.Status = DeviceStatus.Active;
        device.TrustStatus = DeviceTrustStatus.Trusted;
        device.LastActiveDate = DateTimeOffset.UtcNow;
        AddActivity(userId, userId, device.DeviceId, "Device Signing Key Recovery Approved", device.DeviceName, ActivityLogStatus.Success, "Replacement key verified using the account email address");
        await dbContext.SaveChangesAsync(cancellationToken);
        return DeviceManagementResult<DeviceResponse>.Success(ToResponse(device));
    }

    public async Task<DeviceManagementResult<DeviceResponse>> TrustAsync(
        Guid id,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        var device = await dbContext.Devices.SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
        if (device is null)
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.NotFound);
        if (!string.IsNullOrWhiteSpace(device.PendingSigningPublicKey))
            return DeviceManagementResult<DeviceResponse>.Failed(
                DeviceManagementFailure.RecoveryCodeRequired,
                "Replacement signing keys must be confirmed using the account email verification code.");

        var evaluator = policyEvaluator ?? new SecurityPolicyEvaluator(dbContext);
        var policy = await evaluator.EvaluateAsync(cancellationToken);
        var postureResult = DevicePostureEvaluator.Evaluate(device, policy);
        if (!postureResult.IsCompliant)
        {
            AddActivity(actorId, device.UserId, device.DeviceId, "Device Trust Blocked", device.DeviceName, ActivityLogStatus.Denied, postureResult.FailureReason);
            await dbContext.SaveChangesAsync(cancellationToken);
            return DeviceManagementResult<DeviceResponse>.Failed(
                DeviceManagementFailure.PostureNonCompliant,
                postureResult.FailureReason);
        }

        device.Status = DeviceStatus.Active;
        device.TrustStatus = DeviceTrustStatus.Trusted;
        if (!string.IsNullOrWhiteSpace(device.PendingSigningPublicKey))
        {
            device.SigningPublicKey = device.PendingSigningPublicKey;
            device.PendingSigningPublicKey = null;
            AddActivity(actorId, device.UserId, device.DeviceId, "Device Signing Key Recovery Approved", device.DeviceName, ActivityLogStatus.Success, "Replacement signing key approved by administrator");
        }
        AddActivity(actorId, device.UserId, device.DeviceId, "Device Trusted", device.DeviceName, ActivityLogStatus.Success, "Device approved and marked trusted");
        await dbContext.SaveChangesAsync(cancellationToken);
        return DeviceManagementResult<DeviceResponse>.Success(ToResponse(device));
    }

    public async Task<DeviceManagementResult<DeviceResponse>> RevokeAsync(
        Guid id,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        var device = await dbContext.Devices.SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
        if (device is null)
            return DeviceManagementResult<DeviceResponse>.Failed(DeviceManagementFailure.NotFound);

        var now = DateTimeOffset.UtcNow;
        device.Status = DeviceStatus.Disabled;
        device.TrustStatus = DeviceTrustStatus.Untrusted;
        device.PendingSigningPublicKey = null;

        var activeSessions = await dbContext.UserSessions
            .Where(s => s.UserId == device.UserId && s.DeviceId == device.DeviceId && s.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var session in activeSessions)
        {
            session.RevokedAt = now;
            session.RevokedReason = "DeviceRevoked";
        }

        var pendingMfa = await dbContext.MfaSessions
            .Where(m => m.DeviceId == device.Id && m.Status == MfaSessionStatus.Pending)
            .ToListAsync(cancellationToken);
        foreach (var mfa in pendingMfa)
            mfa.Status = MfaSessionStatus.Denied;

        AddActivity(actorId, device.UserId, device.DeviceId, "Device Revoked", device.DeviceName, ActivityLogStatus.Success, "Device disabled and active sessions revoked");
        await dbContext.SaveChangesAsync(cancellationToken);
        return DeviceManagementResult<DeviceResponse>.Success(ToResponse(device));
    }

    private void AddActivity(
        Guid actorUserId,
        Guid targetUserId,
        string? deviceId,
        string action,
        string resource,
        ActivityLogStatus status,
        string? reason = null) =>
        dbContext.ActivityLogs.Add(new ActivityLog
        {
            Id = Guid.NewGuid(),
            UserId = targetUserId,
            ActorUserId = actorUserId,
            TargetUserId = targetUserId,
            DeviceId = deviceId,
            Timestamp = DateTimeOffset.UtcNow,
            Action = action,
            Resource = resource,
            Reason = reason,
            Status = status
        });

    private void AddActivity(Guid userId, string action, string resource, ActivityLogStatus status) =>
        AddActivity(userId, userId, null, action, resource, status);

    private static DeviceResponse ToResponse(Device device) => new(
        device.Id,
        device.DeviceId,
        device.DeviceName,
        device.DeviceType,
        device.OS,
        device.RegistrationDate,
        device.LastActiveDate,
        device.Status switch
        {
            DeviceStatus.PendingApproval => "PENDING_APPROVAL",
            DeviceStatus.Active => "ACTIVE",
            DeviceStatus.Disabled => "DISABLED",
            _ => "UNKNOWN"
        },
        device.TrustStatus == DeviceTrustStatus.Trusted ? "TRUSTED" : "UNTRUSTED",
        device.UserId,
        !string.IsNullOrWhiteSpace(device.SigningPublicKey),
        !string.IsNullOrWhiteSpace(device.PendingSigningPublicKey),
        new DevicePostureResponse(
            device.ScreenLockEnabled,
            device.IsRootedOrJailbroken,
            device.PostureUpdatedAt));
}
