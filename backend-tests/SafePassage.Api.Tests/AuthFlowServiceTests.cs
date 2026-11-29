using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Xunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using SafePassage.Api.Contracts.Auth;
using SafePassage.Api.Data;
using SafePassage.Api.Hubs;
using SafePassage.Api.Models;
using SafePassage.Api.Services;

namespace SafePassage.Api.Tests;

public sealed class AuthFlowServiceTests
{
    [Fact]
    public async Task Login_SuspendedUser_ReturnsAccountSuspendedFailure()
    {
        await using var dbContext = CreateDbContext();
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = "banned-user",
            Email = "banned@example.com",
            PasswordHash = new PasswordHasher<User>().HashPassword(null!, "Password123!"),
            Role = "User",
            IsActive = false
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var service = new AuthFlowService(
            dbContext,
            new PasswordHasher<User>(),
            new TestNotificationService(),
            new JwtTokenService(new JwtSettings
            {
                Issuer = "safe-passage",
                Audience = "safe-passage-clients",
                SigningKey = new string('x', 64),
                AccessTokenMinutes = 60
            }),
            new SecurityPolicyEvaluator(dbContext),
            NullLogger<AuthFlowService>.Instance);

        var result = await service.LoginAsync(new LoginRequest
        {
            Username = user.Username,
            Password = "Password123!"
        }, CancellationToken.None);

        Assert.Null(result.Response);
        Assert.Equal(AuthFlowFailure.AccountSuspended, result.Failure);
    }

    [Fact]
    public void MfaDeviceGroups_AreScopedToAccountWhenDeviceIdIsShared()
    {
        var firstUserGroup = MfaHub.DeviceGroupName(Guid.NewGuid(), "shared-phone");
        var secondUserGroup = MfaHub.DeviceGroupName(Guid.NewGuid(), "shared-phone");

        Assert.NotEqual(firstUserGroup, secondUserGroup);
    }

    [Fact]
    public async Task Login_WithFreshSignatureFromTrustedMobileDevice_IssuesTokenWithoutMfaChallenge()
    {
        await using var dbContext = CreateDbContext();
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = "alice",
            Email = "alice@example.com",
            PasswordHash = new PasswordHasher<User>().HashPassword(null!, "Password123!"),
            Role = "User",
            IsActive = true
        };
        var device = new Device
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            DeviceId = "device-123",
            DeviceName = "Pixel 9",
            DeviceType = "mobile",
            OS = "Android 15",
            Status = DeviceStatus.Active,
            TrustStatus = DeviceTrustStatus.Trusted,
            ScreenLockEnabled = true,
            IsRootedOrJailbroken = false,
            SigningPublicKey = ExportPublicKey(signingKey),
            User = user
        };
        dbContext.Users.Add(user);
        dbContext.Devices.Add(device);
        dbContext.SecurityPolicies.Add(new SecurityPolicy
        {
            Id = Guid.NewGuid(),
            PolicyName = "Baseline authentication",
            PolicyType = "Authentication",
            IsEnforced = true,
            RulesJson = "{\"requiresTrustedDevice\":true,\"allowTrustedDeviceMfaBypass\":false,\"requiresStepUp\":false,\"requireMfa\":true,\"requiresScreenLock\":true,\"blockRootedDevice\":true,\"blockJailbrokenDevice\":true}"
        });
        await dbContext.SaveChangesAsync();

        var settings = new JwtSettings
        {
            Issuer = "safe-passage",
            Audience = "safe-passage-clients",
            SigningKey = new string('x', 64),
            AccessTokenMinutes = 60
        };
        var notifications = new TestNotificationService();
        var service = new AuthFlowService(
            dbContext,
            new PasswordHasher<User>(),
            notifications,
            new JwtTokenService(settings),
            new SecurityPolicyEvaluator(dbContext),
            NullLogger<AuthFlowService>.Instance);

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var message = MfaApprovalSignature.CreateDeviceLoginMessage(device.DeviceId, timestamp);
        var signature = Convert.ToBase64String(signingKey.SignData(
            Encoding.UTF8.GetBytes(message),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        var result = await service.LoginAsync(new LoginRequest
        {
            Username = user.Username,
            Password = "Password123!",
            DeviceId = device.DeviceId,
            DeviceSignature = signature,
            DeviceSignatureTimestamp = timestamp
        }, CancellationToken.None);

        Assert.NotNull(result.Response);
        Assert.False(result.Response!.MfaRequired);
        Assert.False(string.IsNullOrWhiteSpace(result.Response.AccessToken));
        Assert.Equal(device.DeviceId, result.Response.ApprovalDeviceId);

        var staleTimestamp = timestamp - 120_000;
        var staleMessage = MfaApprovalSignature.CreateDeviceLoginMessage(device.DeviceId, staleTimestamp);
        var staleSignature = Convert.ToBase64String(signingKey.SignData(
            Encoding.UTF8.GetBytes(staleMessage),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var staleResult = await service.LoginAsync(new LoginRequest
        {
            Username = user.Username,
            Password = "Password123!",
            DeviceId = device.DeviceId,
            DeviceSignature = staleSignature,
            DeviceSignatureTimestamp = staleTimestamp
        }, CancellationToken.None);

        Assert.Null(staleResult.Response);
        Assert.Equal(AuthFlowFailure.SelfApprovalNotAllowed, staleResult.Failure);
        Assert.Equal(0, notifications.RequestCount);
    }

    [Fact]
    public async Task Login_Then_Approve_Then_GetStatus_IssuesToken()
    {
        await using var dbContext = CreateDbContext();
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = "alice",
            Email = "alice@example.com",
            PasswordHash = new PasswordHasher<User>().HashPassword(null!, "Password123!"),
            Role = "User",
            IsActive = true
        };

        var device = new Device
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            DeviceId = "device-123",
            DeviceName = "Pixel 9",
            DeviceType = "mobile",
            OS = "Android 15",
            Status = DeviceStatus.Active,
            TrustStatus = DeviceTrustStatus.Trusted,
            ScreenLockEnabled = true,
            IsRootedOrJailbroken = false,
            User = user
        };

        dbContext.Users.Add(user);
        dbContext.Devices.Add(device);
        dbContext.SecurityPolicies.Add(new SecurityPolicy
        {
            Id = Guid.NewGuid(),
            PolicyName = "Baseline authentication",
            PolicyType = "Authentication",
            IsEnforced = true,
            RulesJson = "{\"requiresTrustedDevice\":true,\"allowTrustedDeviceMfaBypass\":false,\"requiresStepUp\":false,\"requireMfa\":true,\"requiresScreenLock\":true,\"blockRootedDevice\":true,\"blockJailbrokenDevice\":true}"
        });
        await dbContext.SaveChangesAsync();

        var settings = new JwtSettings
        {
            Issuer = "safe-passage",
            Audience = "safe-passage-clients",
            SigningKey = new string('x', 64),
            AccessTokenMinutes = 60
        };

        var service = new AuthFlowService(
            dbContext,
            new PasswordHasher<User>(),
            new TestNotificationService(),
            new JwtTokenService(settings),
            new SecurityPolicyEvaluator(dbContext),
            NullLogger<AuthFlowService>.Instance);

        var loginResult = await service.LoginAsync(
            new LoginRequest { Username = "ALICE@example.com", Password = "Password123!" },
            CancellationToken.None);

        Assert.NotNull(loginResult.Response);
        Assert.True(loginResult.Response!.MfaRequired);
        Assert.False(string.IsNullOrWhiteSpace(loginResult.Response.SessionToken));

        var usernameLogin = await service.LoginAsync(
            new LoginRequest { Username = "ALICE", Password = "Password123!" },
            CancellationToken.None);
        Assert.True(usernameLogin.Response!.MfaRequired);

        var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = new byte[65];
        var parameters = signingKey.ExportParameters(false);
        publicKey[0] = 0x04;
        Array.Copy(parameters.Q.X!, 0, publicKey, 1, 32);
        Array.Copy(parameters.Q.Y!, 0, publicKey, 33, 32);
        var publicKeyEncoded = Convert.ToBase64String(publicKey);

        device.SigningPublicKey = publicKeyEncoded;
        await dbContext.SaveChangesAsync();

        var message = MfaApprovalSignature.CreateMessage(loginResult.Response.SessionToken!, device.DeviceId);
        var signature = signingKey.SignData(
            Encoding.UTF8.GetBytes(message),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var signatureEncoded = Convert.ToBase64String(signature);

        var approval = await service.ApproveMfaAsync(
            new MfaApprovalRequest
            {
                SessionToken = loginResult.Response.SessionToken!,
                DeviceId = device.DeviceId,
                Signature = signatureEncoded
            },
            CancellationToken.None);

        Assert.Equal(MfaSessionStatus.Approved, approval.Response!.Status);

        var status = await service.GetMfaStatusAsync(loginResult.Response.SessionToken!, CancellationToken.None);

        Assert.Equal(MfaSessionStatus.Approved, status.Response!.Status);
        Assert.False(string.IsNullOrWhiteSpace(status.Response.AccessToken));
        var accessToken = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler()
            .ReadJwtToken(status.Response.AccessToken);
        Assert.Contains(accessToken.Claims, claim => claim.Type == "device_id" && claim.Value == device.DeviceId);
    }

    [Fact]
    public async Task LoginWithExternalProvider_GitLab_IssuesTokenWhenStepUpNotRequired()
    {
        await using var dbContext = CreateDbContext();
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = "gitlabber",
            Email = "gitlabber@example.com",
            GitLabUserId = "123456",
            Role = "User",
            IsActive = true,
            IsEmailVerified = true
        };
        dbContext.Users.Add(user);
        dbContext.SecurityPolicies.Add(new SecurityPolicy
        {
            Id = Guid.NewGuid(),
            PolicyName = "Allow direct sign-in",
            PolicyType = "Authentication",
            IsEnforced = true,
            RulesJson = "{\"requireStepUp\":false}"
        });
        await dbContext.SaveChangesAsync();

        var service = new AuthFlowService(
            dbContext,
            new PasswordHasher<User>(),
            new TestNotificationService(),
            new JwtTokenService(new JwtSettings
            {
                Issuer = "SafePassage.Api",
                Audience = "SafePassage.Clients",
                SigningKey = new string('x', 64)
            }),
            new SecurityPolicyEvaluator(dbContext),
            NullLogger<AuthFlowService>.Instance);

        var result = await service.LoginWithExternalProviderAsync(user, "GitLab", CancellationToken.None);

        Assert.Equal(AuthFlowFailure.None, result.Failure);
        Assert.NotNull(result.Response);
        Assert.False(result.Response.MfaRequired);
        Assert.False(string.IsNullOrWhiteSpace(result.Response.AccessToken));
        Assert.Contains("GitLab", result.Response.Message);
    }

    [Fact]
    public async Task LoginWithExternalProviderAsync_RejectsAdministratorWithAdminEmailLoginRequired()
    {
        await using var dbContext = CreateDbContext();
        var admin = new User
        {
            Id = Guid.NewGuid(),
            Username = "adminoauth",
            Email = "adminoauth@example.com",
            Role = "Admin",
            IsActive = true,
            IsEmailVerified = true
        };
        dbContext.Users.Add(admin);
        await dbContext.SaveChangesAsync();

        var service = new AuthFlowService(
            dbContext,
            new PasswordHasher<User>(),
            new TestNotificationService(),
            new JwtTokenService(new JwtSettings
            {
                Issuer = "SafePassage.Api",
                Audience = "SafePassage.Clients",
                SigningKey = new string('x', 64)
            }),
            new SecurityPolicyEvaluator(dbContext),
            NullLogger<AuthFlowService>.Instance);

        var result = await service.LoginWithExternalProviderAsync(admin, "GitHub", CancellationToken.None);

        Assert.Equal(AuthFlowFailure.AdminEmailLoginRequired, result.Failure);
        Assert.Null(result.Response);
    }

    [Fact]
    public async Task GetPendingMfaAsync_ReturnsUnexpiredPendingSessionsForUser()
    {
        await using var dbContext = CreateDbContext();
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = "pulluser",
            Email = "pulluser@example.com",
            IsActive = true,
            IsEmailVerified = true
        };
        var device = new Device
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            DeviceId = "phone-pull-1",
            DeviceName = "Pixel 9",
            DeviceType = "Mobile",
            OS = "Android 15",
            Status = DeviceStatus.Active,
            TrustStatus = DeviceTrustStatus.Trusted,
            SigningPublicKey = ExportPublicKey(signingKey)
        };
        var passwordHasher = new PasswordHasher<User>();
        user.PasswordHash = passwordHasher.HashPassword(user, "Password123!");
        dbContext.Users.Add(user);
        dbContext.Devices.Add(device);
        await dbContext.SaveChangesAsync();

        var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new AuthFlowService(
            dbContext,
            passwordHasher,
            new TestNotificationService(),
            new JwtTokenService(new JwtSettings
            {
                Issuer = "SafePassage.Api",
                Audience = "SafePassage.Clients",
                SigningKey = new string('x', 64)
            }),
            new SecurityPolicyEvaluator(dbContext),
            NullLogger<AuthFlowService>.Instance,
            cache: cache);

        var loginResult = await service.LoginAsync(new LoginRequest { Username = "pulluser", Password = "Password123!" }, CancellationToken.None);
        Assert.Equal(AuthFlowFailure.None, loginResult.Failure);
        Assert.True(loginResult.Response!.MfaRequired);

        var pending = await service.GetPendingMfaAsync(user.Id, "phone-pull-1", CancellationToken.None);
        Assert.Single(pending);
        Assert.Equal(loginResult.Response.SessionToken, pending[0].SessionToken);
        Assert.Equal("phone-pull-1", pending[0].DeviceId);
    }

    [Fact]
    public async Task GetPendingMfaAsync_QueryTranslatesWithSqlite()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var dbContext = new ApplicationDbContext(options);
        await dbContext.Database.EnsureCreatedAsync();

        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = "sqlite-pending-user",
            Email = "sqlite-pending-user@example.com",
            IsActive = true,
            IsEmailVerified = true
        };
        var passwordHasher = new PasswordHasher<User>();
        user.PasswordHash = passwordHasher.HashPassword(user, "Password123!");
        var device = new Device
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            DeviceId = "sqlite-pending-device",
            DeviceName = "Pixel 9",
            DeviceType = "Mobile",
            OS = "Android 15",
            Status = DeviceStatus.Active,
            TrustStatus = DeviceTrustStatus.Trusted,
            SigningPublicKey = ExportPublicKey(signingKey)
        };
        dbContext.Users.Add(user);
        dbContext.Devices.Add(device);
        dbContext.MfaSessions.Add(new MfaSession
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            DeviceId = device.Id,
            SessionToken = "sqlite-expired-session-token",
            Status = MfaSessionStatus.Pending,
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-6),
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        });
        await dbContext.SaveChangesAsync();

        var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new AuthFlowService(
            dbContext,
            passwordHasher,
            new TestNotificationService(),
            new JwtTokenService(new JwtSettings
            {
                Issuer = "SafePassage.Api",
                Audience = "SafePassage.Clients",
                SigningKey = new string('x', 64)
            }),
            new SecurityPolicyEvaluator(dbContext),
            NullLogger<AuthFlowService>.Instance,
            cache: cache);

        var loginResult = await service.LoginAsync(
            new LoginRequest { Username = user.Username, Password = "Password123!" },
            CancellationToken.None);
        Assert.Equal(AuthFlowFailure.None, loginResult.Failure);
        Assert.True(loginResult.Response!.MfaRequired);

        var pending = await service.GetPendingMfaAsync(user.Id, null, CancellationToken.None);

        Assert.Single(pending);
        Assert.Equal(loginResult.Response.SessionToken, pending[0].SessionToken);
        Assert.Equal("sqlite-pending-device", pending[0].DeviceId);
    }

    [Fact]
    public async Task SendMfaEmailOtpAsync_AndVerify_ApprovesSessionAndIssuesToken()
    {
        await using var dbContext = CreateDbContext();
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = "otpuser",
            Email = "otpuser@example.com",
            IsActive = true,
            IsEmailVerified = true
        };
        var device = new Device
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            DeviceId = "phone-otp-1",
            DeviceName = "Pixel 9",
            DeviceType = "Mobile",
            OS = "Android 15",
            Status = DeviceStatus.Active,
            TrustStatus = DeviceTrustStatus.Trusted,
            SigningPublicKey = ExportPublicKey(signingKey)
        };
        var passwordHasher = new PasswordHasher<User>();
        user.PasswordHash = passwordHasher.HashPassword(user, "Password123!");
        dbContext.Users.Add(user);
        dbContext.Devices.Add(device);
        await dbContext.SaveChangesAsync();

        var cache = new MemoryCache(new MemoryCacheOptions());
        var emailSender = new CapturingOtpEmailSender();
        var service = new AuthFlowService(
            dbContext,
            passwordHasher,
            new TestNotificationService(),
            new JwtTokenService(new JwtSettings
            {
                Issuer = "SafePassage.Api",
                Audience = "SafePassage.Clients",
                SigningKey = new string('x', 64)
            }),
            new SecurityPolicyEvaluator(dbContext),
            NullLogger<AuthFlowService>.Instance,
            cache: cache,
            emailSender: emailSender);

        var loginResult = await service.LoginAsync(new LoginRequest { Username = "otpuser", Password = "Password123!" }, CancellationToken.None);
        Assert.True(loginResult.Response!.MfaRequired);

        var sendResult = await service.SendMfaEmailOtpAsync(loginResult.Response.SessionToken!, CancellationToken.None);
        Assert.Equal(AuthFlowFailure.None, sendResult.Failure);
        Assert.NotNull(emailSender.LastOtpCode);

        var wrongResult = await service.VerifyMfaEmailOtpAsync(loginResult.Response.SessionToken!, "000000", CancellationToken.None);
        Assert.Equal(AuthFlowFailure.InvalidApprovalSignature, wrongResult.Failure);

        var okResult = await service.VerifyMfaEmailOtpAsync(loginResult.Response.SessionToken!, emailSender.LastOtpCode!, CancellationToken.None);
        Assert.Equal(AuthFlowFailure.None, okResult.Failure);
        Assert.Equal(MfaSessionStatus.Approved, okResult.Response!.Status);
        Assert.False(string.IsNullOrWhiteSpace(okResult.Response.AccessToken));
    }

    private static ApplicationDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new ApplicationDbContext(options);
    }

    private static string ExportPublicKey(ECDsa signingKey)
    {
        var parameters = signingKey.ExportParameters(false);
        var publicKey = new byte[65];
        publicKey[0] = 0x04;
        Array.Copy(parameters.Q.X!, 0, publicKey, 1, 32);
        Array.Copy(parameters.Q.Y!, 0, publicKey, 33, 32);
        return Convert.ToBase64String(publicKey);
    }

    private sealed class TestNotificationService : INotificationService
    {
        public int RequestCount { get; private set; }

        public Task SendMfaApprovalRequestAsync(User user, Device device, string sessionToken, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingOtpEmailSender : IActivationEmailSender
    {
        public string? LastOtpCode { get; private set; }

        public Task SendActivationEmailAsync(string email, string username, string activationUrl, bool requiresPasswordSetup, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendAdminLoginLinkAsync(string email, string username, string loginUrl, int tokenLifetimeMinutes, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendAdminEmailChangeVerificationAsync(string email, string username, string verificationUrl, string otpCode, int lifetimeMinutes, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendBackupEmailVerificationAsync(string email, string username, string verificationUrl, string otpCode, int lifetimeMinutes, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendSubscriptionReceiptAsync(SubscriptionReceiptEmail receipt, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendSignInOtpAsync(string email, string username, string otpCode, int lifetimeMinutes, bool isAdminLogin, CancellationToken cancellationToken)
        {
            LastOtpCode = otpCode;
            return Task.CompletedTask;
        }
    }
}
