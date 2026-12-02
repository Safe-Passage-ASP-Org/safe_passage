using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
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
        var controller = CreateController(dbContext, cache, jwtTokenService, user.Id);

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
        var controller = CreateController(dbContext, cache, jwtTokenService, user.Id);

        var result = await controller.AuthorizeWithSecretKey(
            new IntegrationAccessController.BrowserAccessSecretKeyRequest("sp_sk_wrong-account-secret", origin),
            CancellationToken.None);

        var problem = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status401Unauthorized, problem.StatusCode);
        Assert.Null(jwtTokenService.BrowserOrigin);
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
        Guid userId)
    {
        var controller = new IntegrationAccessController(
            null!,
            null!,
            dbContext,
            null!,
            cache,
            jwtTokenService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                        new Claim("device_id", "trusted-device")
                    ], "Test"))
                }
            }
        };
        return controller;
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
