using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SafePassage.Api.Contracts.Auth;
using SafePassage.Api.Data;
using SafePassage.Api.Models;

namespace SafePassage.Api.Services;

public sealed class AdminLoginOptions
{
    public const string SectionName = "AdminLogin";
    public string? PublicUrl { get; set; }
}

public interface IAdminEmailLoginService
{
    Task<AdminEmailLoginStatus> GetLoginStatusAsync(string email, CancellationToken cancellationToken);
    Task RequestOtpAsync(string email, CancellationToken cancellationToken);
    Task RequestOtpAsync(string email, bool forceResend, CancellationToken cancellationToken);
    Task<AuthFlowResult<LoginResponse>> CompleteOtpAsync(string email, string code, CancellationToken cancellationToken);
}

public sealed record AdminEmailLoginStatus(bool IsAdministrator, bool HasActiveOtp);

public sealed class AdminEmailLoginService(
    ApplicationDbContext dbContext,
    IActivationEmailSender emailSender,
    IJwtTokenService jwtTokenService,
    JwtSettings jwtSettings,
    ILogger<AdminEmailLoginService> logger) : IAdminEmailLoginService
{
    private static readonly TimeSpan OtpLifetime = TimeSpan.FromDays(7);

    public async Task<AdminEmailLoginStatus> GetLoginStatusAsync(string email, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(email))
            return new(false, false);

        var user = await FindActiveAdministratorAsync(email, cancellationToken);
        if (user is null)
            return new(false, false);

        var now = DateTimeOffset.UtcNow;
        var activeExpirations = await dbContext.AdminLoginTokens
            .Where(token => token.UserId == user.Id && token.UsedAt == null)
            .Select(token => token.ExpiresAt)
            .ToListAsync(cancellationToken);
        return new(true, activeExpirations.Any(expiresAt => expiresAt > now));
    }

    public Task RequestOtpAsync(string email, CancellationToken cancellationToken) =>
        RequestOtpAsync(email, forceResend: true, cancellationToken);

    public async Task RequestOtpAsync(string email, bool forceResend, CancellationToken cancellationToken)
    {
        var user = await FindActiveAdministratorAsync(email, cancellationToken);
        if (user is null) return;

        var normalizedEmail = NormalizeEmail(email);
        var now = DateTimeOffset.UtcNow;
        var unusedOtps = await dbContext.AdminLoginTokens
            .Where(token => token.UserId == user.Id && token.UsedAt == null)
            .ToListAsync(cancellationToken);
        var activeOtp = unusedOtps
            .Where(token => token.ExpiresAt > now)
            .OrderByDescending(token => token.CreatedAt)
            .FirstOrDefault();
        if (activeOtp is not null)
        {
            if (!forceResend) return;

            var existingCode = TryUnprotectOtp(activeOtp.ProtectedOtpCode);
            if (existingCode is not null)
            {
                var remainingLifetimeMinutes = Math.Max(
                    1,
                    (int)Math.Ceiling((activeOtp.ExpiresAt - now).TotalMinutes));
                await SendOtpEmailAsync(
                    user,
                    existingCode,
                    remainingLifetimeMinutes,
                    cancellationToken);
                return;
            }
        }

        await dbContext.AdminLoginTokens
            .Where(token => token.UserId == user.Id && token.UsedAt == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(token => token.UsedAt, (DateTimeOffset?)now),
                cancellationToken);

        var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var otp = new AdminLoginToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = HashOtp(normalizedEmail, code),
            ProtectedOtpCode = ProtectOtp(code),
            CreatedAt = now,
            ExpiresAt = now.Add(OtpLifetime)
        };
        dbContext.AdminLoginTokens.Add(otp);
        await dbContext.SaveChangesAsync(cancellationToken);

        try
        {
            await SendOtpEmailAsync(user, code, (int)OtpLifetime.TotalMinutes, cancellationToken);
        }
        catch (Exception exception)
        {
            otp.UsedAt = DateTimeOffset.UtcNow;
            await dbContext.SaveChangesAsync(CancellationToken.None);
            logger.LogError(exception, "Could not deliver an administrator sign-in OTP for user {UserId}.", user.Id);
            throw;
        }
    }

    private async Task SendOtpEmailAsync(
        User user,
        string code,
        int lifetimeMinutes,
        CancellationToken cancellationToken)
    {
        await emailSender.SendSignInOtpAsync(
            user.Email,
            user.FullName ?? user.Username,
            code,
            lifetimeMinutes,
            isAdminLogin: true,
            cancellationToken);
    }

    private string ProtectOtp(string code)
    {
        var plaintext = Encoding.UTF8.GetBytes(code);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(GetOtpProtectionKey(), tag.Length);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);

        var protectedBytes = new byte[nonce.Length + tag.Length + ciphertext.Length];
        nonce.CopyTo(protectedBytes, 0);
        tag.CopyTo(protectedBytes, nonce.Length);
        ciphertext.CopyTo(protectedBytes, nonce.Length + tag.Length);
        return Convert.ToBase64String(protectedBytes);
    }

    private string? TryUnprotectOtp(string? protectedCode)
    {
        if (string.IsNullOrWhiteSpace(protectedCode))
            return null;

        try
        {
            var protectedBytes = Convert.FromBase64String(protectedCode);
            if (protectedBytes.Length != 34)
                return null;

            var nonce = protectedBytes.AsSpan(0, 12);
            var tag = protectedBytes.AsSpan(12, 16);
            var ciphertext = protectedBytes.AsSpan(28, 6);
            var plaintext = new byte[6];
            using var aes = new AesGcm(GetOtpProtectionKey(), tag.Length);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);

            var code = Encoding.UTF8.GetString(plaintext);
            return code.Length == 6 && code.All(character => character is >= '0' and <= '9')
                ? code
                : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private byte[] GetOtpProtectionKey() => HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(jwtSettings.SigningKey),
        Encoding.UTF8.GetBytes("SafePassage.AdminLoginOtpProtection.v1"));

    public async Task<AuthFlowResult<LoginResponse>> CompleteOtpAsync(
        string email,
        string code,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(email)
            || string.IsNullOrWhiteSpace(code)
            || code.Length != 6
            || code.Any(character => character is < '0' or > '9'))
            return AuthFlowResult<LoginResponse>.Failed(AuthFlowFailure.InvalidCredentials);

        var normalizedEmail = NormalizeEmail(email);
        var user = await FindActiveAdministratorAsync(email, cancellationToken);
        if (user is null) return AuthFlowResult<LoginResponse>.Failed(AuthFlowFailure.InvalidCredentials);

        var now = DateTimeOffset.UtcNow;
        var activeTokens = await dbContext.AdminLoginTokens
            .Where(token => token.UserId == user.Id && token.UsedAt == null)
            .ToListAsync(cancellationToken);
        var otp = activeTokens
            .Where(token => token.ExpiresAt > now)
            .OrderByDescending(token => token.CreatedAt)
            .FirstOrDefault();
        if (otp is null) return AuthFlowResult<LoginResponse>.Failed(AuthFlowFailure.InvalidCredentials);

        var suppliedHash = Convert.FromHexString(HashOtp(normalizedEmail, code.Trim()));
        var expectedHash = Convert.FromHexString(otp.TokenHash);
        if (!CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash))
            return AuthFlowResult<LoginResponse>.Failed(AuthFlowFailure.InvalidCredentials);

        dbContext.ActivityLogs.Add(new ActivityLog
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Timestamp = now,
            Action = "Admin Email OTP",
            Resource = "Administrator email OTP verified; administrator signed in",
            Status = ActivityLogStatus.Success
        });
        await dbContext.SaveChangesAsync(cancellationToken);

        var accessToken = jwtTokenService.CreateAccessToken(user);
        return AuthFlowResult<LoginResponse>.Success(new(
            false, null, null, null, null, accessToken, "Bearer", "Administrator sign-in successful."));
    }

    private async Task<User?> FindActiveAdministratorAsync(string email, CancellationToken cancellationToken)
    {
        var normalizedEmail = NormalizeEmail(email);
        return await dbContext.Users.SingleOrDefaultAsync(candidate =>
            candidate.Email.ToUpper() == normalizedEmail
            && candidate.IsActive
            && candidate.IsEmailVerified
            && (candidate.Role.ToUpper() == "ADMIN"
                || candidate.Role.ToUpper() == "ADMINISTRATOR"
                || candidate.Role.ToUpper() == "SUPER ADMIN"), cancellationToken);
    }

    private static string NormalizeEmail(string email) => email.Trim().ToUpperInvariant();

    private string HashOtp(string normalizedEmail, string code) => Convert.ToHexString(
        HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(jwtSettings.SigningKey),
            Encoding.UTF8.GetBytes($"{normalizedEmail}:{code}")));

    private static bool IsAdministrator(string role) =>
        string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "Administrator", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "Super Admin", StringComparison.OrdinalIgnoreCase);
}
