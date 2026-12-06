using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SafePassage.Api.Contracts.Subscriptions;
using SafePassage.Api.Controllers;
using SafePassage.Api.Data;
using SafePassage.Api.Models;
using SafePassage.Api.Services;
using Xunit;

namespace SafePassage.Api.Tests;

public sealed class BrowserAccessAuthorizationTests
{
    [Fact]
    public void AccountSecretKeyVerifier_MatchesStoredHashAndRejectsInvalidInput()
    {
        const string secretKey = "sp_sk_test-account-secret-key";
        var storedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secretKey)));

        Assert.True(AccountSecretKeyVerifier.Matches(storedHash, secretKey));
        Assert.False(AccountSecretKeyVerifier.Matches(storedHash, secretKey + "x"));
        Assert.False(AccountSecretKeyVerifier.Matches("not-a-hash", secretKey));
        Assert.False(AccountSecretKeyVerifier.Matches(storedHash, null));
    }

    [Fact]
    public void BrowserAccessTokenScope_LimitsSecretKeyAuthorizationToItsOrigin()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(BrowserAccessTokenScope.OriginClaimType, "https://example.com")
        ]));

        Assert.True(BrowserAccessTokenScope.AllowsOrigin(principal, "https://example.com"));
        Assert.True(BrowserAccessTokenScope.AllowsOrigin(principal, "https://EXAMPLE.com"));
        Assert.False(BrowserAccessTokenScope.AllowsOrigin(principal, "https://other.example"));
    }

    [Fact]
    public void BrowserAccessTokenScope_AllowsMobileApprovalTokensWithoutAnOriginClaim()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity());

        Assert.True(BrowserAccessTokenScope.AllowsOrigin(principal, "https://example.com"));
    }

    [Fact]
    public async Task AuthorizeWithSecretKey_ReturnsShortLivedOriginScopedTokenForVerifiedSite()
    {
        const string origin = "https://example.com";
        const string secretKey = "sp_sk_test-account-secret-key";
        var user = CreateUser(secretKey);
        await using var dbContext = await CreateDbContextAsync(user, origin);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var jwtTokenService = new CapturingJwtTokenService();
        var controller = CreateController(dbContext, cache, jwtTokenService, user.Id, isPro: true);

        var result = await controller.AuthorizeWithSecretKey(
            new IntegrationAccessController.BrowserAccessSecretKeyRequest(secretKey, origin),
            CancellationToken.None);

        var response = Assert.IsType<IntegrationAccessController.BrowserAccessSecretKeyResponse>(
            Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("test-token", response.AccessToken);
        Assert.Equal(origin, jwtTokenService.BrowserOrigin);
        Assert.Equal("BrowserAppAccess", jwtTokenService.AuthContext);
        Assert.InRange(response.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(4), DateTimeOffset.UtcNow.AddMinutes(5));
    }

    [Fact]
    public async Task AuthorizeWithSecretKey_RejectsInvalidKeyWithoutIssuingToken()
    {
        const string origin = "https://example.com";
        var user = CreateUser("sp_sk_test-account-secret-key");
        await using var dbContext = await CreateDbContextAsync(user, origin);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var jwtTokenService = new CapturingJwtTokenService();
        var controller = CreateController(dbContext, cache, jwtTokenService, user.Id, isPro: true);

        var result = await controller.AuthorizeWithSecretKey(
            new IntegrationAccessController.BrowserAccessSecretKeyRequest("sp_sk_wrong-account-secret", origin),
            CancellationToken.None);

        var problem = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status401Unauthorized, problem.StatusCode);
        Assert.Null(jwtTokenService.BrowserOrigin);
    }

    [Fact]
    public async Task AuthorizeWithSecretKey_RequiresProBeforeIssuingBrowserAccessToken()
    {
        const string origin = "https://example.com";
        const string secretKey = "sp_sk_test-account-secret-key";
        var user = CreateUser(secretKey);
        await using var dbContext = await CreateDbContextAsync(user, origin);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var jwtTokenService = new CapturingJwtTokenService();
        var controller = CreateController(dbContext, cache, jwtTokenService, user.Id, isPro: false);

        var result = await controller.AuthorizeWithSecretKey(
            new IntegrationAccessController.BrowserAccessSecretKeyRequest(secretKey, origin),
            CancellationToken.None);

        var problem = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);
        Assert.Equal("Pro plan required", Assert.IsType<ProblemDetails>(problem.Value).Title);
        Assert.Null(jwtTokenService.BrowserOrigin);
    }

    [Fact]
    public async Task RequestBrowserAccessApproval_RequiresPro()
    {
        var user = CreateUser("sp_sk_test-account-secret-key");
        await using var dbContext = await CreateDbContextAsync(user, "https://example.com");
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var controller = CreateController(dbContext, cache, new CapturingJwtTokenService(), user.Id, isPro: false);

        var result = await controller.RequestBrowserAccessApproval(
            new IntegrationAccessController.BrowserAccessRequest("https://example.com"),
            CancellationToken.None);

        var problem = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);
        Assert.Equal("Pro plan required", Assert.IsType<ProblemDetails>(problem.Value).Title);
    }

    [Fact]
    public async Task GetApplicationCredentials_RequiresProForBrowserAccessTokens()
    {
        var user = CreateUser("sp_sk_test-account-secret-key");
        await using var dbContext = await CreateDbContextAsync(user, "https://example.com");
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var controller = CreateController(
            dbContext,
            cache,
            new CapturingJwtTokenService(),
            user.Id,
            isPro: false,
            useBrowserAccessToken: true);

        var result = await controller.GetApplicationCredentials(Guid.NewGuid(), CancellationToken.None);

        var problem = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);
        Assert.Equal("Pro plan required", Assert.IsType<ProblemDetails>(problem.Value).Title);
    }

    [Fact]
    public async Task Verify_AllowsRegularDemoAppLoginForFreeUsers()
    {
        var user = CreateUser("sp_sk_test-account-secret-key");
        await using var dbContext = await CreateDbContextAsync(user, "https://example.com");
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var controller = CreateController(dbContext, cache, new CapturingJwtTokenService(), user.Id, isPro: false);

        var result = await controller.Verify(
            new IntegrationAccessController.AccessVerificationRequest(Guid.NewGuid()),
            CancellationToken.None);

        var response = Assert.IsType<OkObjectResult>(result.Result);
        Assert.True(Assert.IsType<ApplicationAccessVerificationResult>(response.Value).Allowed);
    }

    [Fact]
    public async Task Verify_RequiresProForBrowserAccessTokens()
    {
        var user = CreateUser("sp_sk_test-account-secret-key");
        await using var dbContext = await CreateDbContextAsync(user, "https://example.com");
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var controller = CreateController(
            dbContext,
            cache,
            new CapturingJwtTokenService(),
            user.Id,
            isPro: false,
            useBrowserAccessToken: true);

        var result = await controller.Verify(
            new IntegrationAccessController.AccessVerificationRequest(Guid.NewGuid()),
            CancellationToken.None);

        var problem = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);
        Assert.Equal("Pro plan required", Assert.IsType<ProblemDetails>(problem.Value).Title);
    }

    [Fact]
    public async Task GetVaultCredentials_RequiresProForBrowserAccessTokens()
    {
        var user = CreateUser("sp_sk_test-account-secret-key");
        await using var dbContext = await CreateDbContextAsync(user, "https://example.com");
        var controller = new VaultSitesController(dbContext, null!, new FixedSubscriptionService(isPro: false))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                        new Claim("auth_context", "BrowserAppAccess"),
                        new Claim("auth_context_expires_at", DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds().ToString())
                    ], "Test"))
                }
            }
        };

        var result = await controller.GetCredentials(Guid.NewGuid(), CancellationToken.None);

        var problem = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);
        Assert.Equal("Pro plan required", Assert.IsType<ProblemDetails>(problem.Value).Title);
    }

    private static User CreateUser(string secretKey) => new()
    {
        Id = Guid.NewGuid(),
        Username = $"user-{Guid.NewGuid():N}",
        FullName = "Test User",
        Email = $"user-{Guid.NewGuid():N}@example.com",
        PasswordHash = "unused",
        Role = "User",
        IsActive = true,
        IsEmailVerified = true,
        AccountSecretKeyPrefix = secretKey[..12],
        AccountSecretKeyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secretKey)))
    };

    private static async Task<ApplicationDbContext> CreateDbContextAsync(User user, string origin)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var dbContext = new ApplicationDbContext(options);
        await dbContext.Database.EnsureCreatedAsync();
        dbContext.Users.Add(user);
        dbContext.VaultSites.Add(new VaultSite
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Name = "Example",
            LoginUrl = origin,
            Origin = origin,
            EncryptedPassword = "unused",
            EncryptedTotpSecret = string.Empty,
            VerificationStatus = "Verified"
        });
        await dbContext.SaveChangesAsync();
        return dbContext;
    }

    private static IntegrationAccessController CreateController(
        ApplicationDbContext dbContext,
        IMemoryCache cache,
        IJwtTokenService jwtTokenService,
        Guid userId,
        bool isPro,
        bool useBrowserAccessToken = false)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("device_id", "trusted-device")
        };
        if (useBrowserAccessToken)
        {
            claims.Add(new Claim("auth_context", "BrowserAppAccess"));
            claims.Add(new Claim("auth_context_expires_at", DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds().ToString()));
        }

        var controller = new IntegrationAccessController(
            new AllowingApplicationAccessVerificationService(),
            null!,
            dbContext,
            null!,
            cache,
            jwtTokenService,
            new FixedSubscriptionService(isPro))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"))
                }
            }
        };
        return controller;
    }

    private sealed class FixedSubscriptionService(bool isPro) : ISubscriptionService
    {
        public Task<SubscriptionEntitlementsResponse> GetUserEntitlementsAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(isPro
                ? new SubscriptionEntitlementsResponse("pro-monthly", true, null, null, 90, true)
                : new SubscriptionEntitlementsResponse("free", false, 2, 5, 7, false));

        public IReadOnlyList<SubscriptionPlanResponse> GetPlans() => throw new NotImplementedException();
        public Task<UserSubscriptionResponse> GetUserSubscriptionAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlySet<string>> GetEligibleDeviceIdsAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<Guid, UserSubscriptionResponse>> GetUserSubscriptionsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> HasActiveEntitlementAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<CreateCheckoutResponse>> CreateCheckoutAsync(Guid userId, string planCode, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<UserSubscriptionResponse>> ConfirmSubscriptionAsync(Guid userId, string subscriptionId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<bool>> AbandonPendingAsync(Guid userId, string subscriptionId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<UserSubscriptionResponse>> CancelSubscriptionAsync(Guid userId, string? reason, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<bool>> ProcessWebhookAsync(string signatureHeader, string rawBody, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<bool>> CompleteDemoCheckoutAsync(Guid userId, string sessionId, string paymentMethod, string outcome, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Guid? ValidateDemoToken(string sessionId, string? demoToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<SubscriptionHistoryItemResponse>> GetBillingHistoryAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<ResendReceiptResponse>> ResendReceiptAsync(Guid userId, string? subscriptionId = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class AllowingApplicationAccessVerificationService : IApplicationAccessVerificationService
    {
        public Task<ApplicationAccessVerificationResult> VerifyAsync(
            Guid userId,
            string? deviceId,
            Guid applicationId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ApplicationAccessVerificationResult(true, "allowed", applicationId, false, DateTimeOffset.UtcNow));
    }

    private sealed class CapturingJwtTokenService : IJwtTokenService
    {
        public string? AuthContext { get; private set; }
        public string? BrowserOrigin { get; private set; }

        public string CreateAccessToken(
            User user,
            string? deviceId = null,
            string? authContext = null,
            DateTimeOffset? authContextExpiresAt = null,
            string? browserOrigin = null)
        {
            AuthContext = authContext;
            BrowserOrigin = browserOrigin;
            return "test-token";
        }
    }
}
