using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using SafePassage.Api.Contracts.Devices;
using SafePassage.Api.Data;
using SafePassage.Api.Models;

namespace SafePassage.Api.Services;

public sealed class PendingDeviceRegistrationService(
    ApplicationDbContext dbContext,
    IPasswordHasher<User> passwordHasher,
    IDeviceManagementService deviceManagement,
    IActivationEmailSender? emailSender = null)
{
    private static readonly TimeSpan RecoveryCodeLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RecoveryCodeResendDelay = TimeSpan.FromMinutes(1);
    private const int RecoveryCodeMaxAttempts = 5;
    private readonly User _dummyUser = new();
    private readonly string _dummyPasswordHash = passwordHasher.HashPassword(
        new User(), Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

    public async Task<DeviceManagementResult<DeviceResponse>?> RegisterAsync(
        PendingDeviceRegistrationRequest request,
        CancellationToken cancellationToken)
    {
        var identifier = request.Username.Trim();
        var normalizedIdentifier = identifier.ToUpperInvariant();
        var user = await dbContext.Users.SingleOrDefaultAsync(
            candidate => candidate.IsActive
                && (candidate.Username.ToUpper() == normalizedIdentifier
                    || candidate.Email.ToUpper() == normalizedIdentifier),
            cancellationToken);

        var verification = passwordHasher.VerifyHashedPassword(
            user ?? _dummyUser,
            user?.PasswordHash ?? _dummyPasswordHash,
            request.Password);
        if (user is null || verification == PasswordVerificationResult.Failed)
            return null;

        return await deviceManagement.RegisterAsync(user.Id, new DeviceRegistrationRequest
        {
            DeviceId = request.DeviceId,
            DeviceName = request.DeviceName,
            DeviceType = request.DeviceType,
            OS = request.OS,
            SigningPublicKey = request.SigningPublicKey,
            Posture = request.Posture
        }, cancellationToken);
    }

    public async Task<DeviceManagementResult<DeviceRecoveryCodeResponse>?> RecoverSigningKeyAsync(
        PendingDeviceRegistrationRequest request,
        CancellationToken cancellationToken)
    {
        var identifier = request.Username.Trim();
        var normalizedIdentifier = identifier.ToUpperInvariant();
        var user = await dbContext.Users.SingleOrDefaultAsync(
            candidate => candidate.IsActive
                && (candidate.Username.ToUpper() == normalizedIdentifier
                    || candidate.Email.ToUpper() == normalizedIdentifier),
            cancellationToken);

        var verification = passwordHasher.VerifyHashedPassword(
            user ?? _dummyUser,
            user?.PasswordHash ?? _dummyPasswordHash,
            request.Password);
        if (user is null || verification == PasswordVerificationResult.Failed)
            return null;

        if (!user.IsEmailVerified || string.IsNullOrWhiteSpace(user.Email))
            return DeviceManagementResult<DeviceRecoveryCodeResponse>.Failed(
                DeviceManagementFailure.EmailUnverified,
                "Verify your account email before recovering a mobile approval device.");

        var now = DateTimeOffset.UtcNow;
        var recentChallenge = await dbContext.DeviceSigningKeyRecoveryTokens.AnyAsync(token =>
            token.UserId == user.Id
            && token.DeviceId == request.DeviceId
            && token.UsedAt == null
            && token.ExpiresAt > now
            && token.CreatedAt > now - RecoveryCodeResendDelay,
            cancellationToken);
        if (recentChallenge)
            return DeviceManagementResult<DeviceRecoveryCodeResponse>.Failed(
                DeviceManagementFailure.RecoveryCodeThrottled,
                "A verification code was sent recently. Check your email or wait one minute before requesting another.");

        var deviceResult = await deviceManagement.RequestSigningKeyRecoveryAsync(user.Id, new DeviceSigningKeyRequest
        {
            DeviceId = request.DeviceId,
            SigningPublicKey = request.SigningPublicKey,
            Posture = request.Posture
        }, cancellationToken);
        if (deviceResult.Failure != DeviceManagementFailure.None)
            return DeviceManagementResult<DeviceRecoveryCodeResponse>.Failed(deviceResult.Failure, deviceResult.Detail);

        var supersededChallenges = await dbContext.DeviceSigningKeyRecoveryTokens
            .Where(token => token.UserId == user.Id && token.DeviceId == request.DeviceId && token.UsedAt == null)
            .ToListAsync(cancellationToken);
        dbContext.DeviceSigningKeyRecoveryTokens.RemoveRange(supersededChallenges);

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var token = new DeviceSigningKeyRecoveryToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            DeviceId = request.DeviceId,
            OtpHash = passwordHasher.HashPassword(user, code),
            CreatedAt = now,
            ExpiresAt = now + RecoveryCodeLifetime
        };
        dbContext.DeviceSigningKeyRecoveryTokens.Add(token);
        await dbContext.SaveChangesAsync(cancellationToken);

        try
        {
            if (emailSender is null)
                throw new EmailDeliveryException("Email verification is unavailable. Try again later.");
            await emailSender.SendDeviceRecoveryVerificationAsync(
                user.Email, user.Username, request.DeviceName, code,
                (int)RecoveryCodeLifetime.TotalMinutes, cancellationToken);
        }
        catch
        {
            dbContext.DeviceSigningKeyRecoveryTokens.Remove(token);
            var device = await dbContext.Devices.SingleOrDefaultAsync(candidate =>
                candidate.UserId == user.Id && candidate.DeviceId == request.DeviceId, cancellationToken);
            if (device is not null && device.PendingSigningPublicKey == request.SigningPublicKey)
                device.PendingSigningPublicKey = null;
            await dbContext.SaveChangesAsync(cancellationToken);
            throw;
        }

        return DeviceManagementResult<DeviceRecoveryCodeResponse>.Success(new(
            MaskEmail(user.Email), token.ExpiresAt));
    }

    public async Task<DeviceManagementResult<DeviceResponse>?> ConfirmSigningKeyRecoveryAsync(
        ConfirmDeviceRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        var identifier = request.Username.Trim();
        var normalizedIdentifier = identifier.ToUpperInvariant();
        var user = await dbContext.Users.SingleOrDefaultAsync(candidate =>
            candidate.IsActive
            && (candidate.Username.ToUpper() == normalizedIdentifier
                || candidate.Email.ToUpper() == normalizedIdentifier), cancellationToken);
        if (user is null)
            return null;

        var now = DateTimeOffset.UtcNow;
        var challenge = await dbContext.DeviceSigningKeyRecoveryTokens
            .Where(token => token.UserId == user.Id
                && token.DeviceId == request.DeviceId
                && token.UsedAt == null)
            .OrderByDescending(token => token.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (challenge is null || challenge.ExpiresAt <= now || challenge.FailedAttempts >= RecoveryCodeMaxAttempts)
            return DeviceManagementResult<DeviceResponse>.Failed(
                DeviceManagementFailure.RecoveryCodeInvalid,
                "The verification code is invalid or expired. Start device setup again to request a new code.");

        if (passwordHasher.VerifyHashedPassword(user, challenge.OtpHash, request.Code.Trim()) == PasswordVerificationResult.Failed)
        {
            challenge.FailedAttempts++;
            await dbContext.SaveChangesAsync(cancellationToken);
            return DeviceManagementResult<DeviceResponse>.Failed(
                DeviceManagementFailure.RecoveryCodeInvalid,
                challenge.FailedAttempts >= RecoveryCodeMaxAttempts
                    ? "Too many incorrect codes. Start device setup again to request a new code."
                    : "That verification code is incorrect.");
        }

        var result = await deviceManagement.CompleteSigningKeyRecoveryAsync(user.Id, request.DeviceId, cancellationToken);
        if (result.Failure != DeviceManagementFailure.None)
            return result;

        challenge.UsedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken);
        return result;
    }

    private static string MaskEmail(string email)
    {
        var parts = email.Split('@', 2);
        if (parts.Length != 2) return "your account email";
        var local = parts[0];
        var visibleLocal = local.Length <= 1 ? local : local[..1] + new string('*', Math.Min(local.Length - 1, 5));
        var domainParts = parts[1].Split('.', 2);
        var domain = domainParts[0];
        var visibleDomain = domain.Length <= 1 ? domain : domain[..1] + new string('*', Math.Min(domain.Length - 1, 5));
        return domainParts.Length == 2 ? $"{visibleLocal}@{visibleDomain}.{domainParts[1]}" : $"{visibleLocal}@{visibleDomain}";
    }
}
