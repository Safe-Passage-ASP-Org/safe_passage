using System.Security.Claims;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.EntityFrameworkCore;
using SafePassage.Api.Contracts.Auth;
using SafePassage.Api.Data;
using SafePassage.Api.Models;
using SafePassage.Api.Services;

namespace SafePassage.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/integrations/access")]
public sealed class IntegrationAccessController(
    IApplicationAccessVerificationService accessVerificationService,
    IAuthFlowService authFlow,
    ApplicationDbContext dbContext,
    ApplicationCredentialProtector credentialProtector,
    IMemoryCache cache,
    IJwtTokenService jwtTokenService,
    ISubscriptionService subscriptionService) : ControllerBase
{
    [HttpGet("{applicationId:guid}/credentials")]
    [ProducesResponseType<ApplicationCredentials>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApplicationCredentials>> GetApplicationCredentials(
        Guid applicationId,
        CancellationToken cancellationToken)
    {
        var userClaim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        var deviceId = User.FindFirstValue("device_id");
        if (!Guid.TryParse(userClaim, out var userId)
            || !string.Equals(User.FindFirstValue("auth_context"), "BrowserAppAccess", StringComparison.Ordinal)
            || !long.TryParse(User.FindFirstValue("auth_context_expires_at"), out var contextExpiry)
            || contextExpiry <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Mobile approval required", detail: "Approve this application sign-in on your trusted mobile device first.");

        if (!await IsProUserAsync(userId, cancellationToken))
            return ProPlanRequired();

        var application = await dbContext.Applications.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == applicationId, cancellationToken);
        if (application is null) return NotFound();
        if (!BrowserAccessTokenScope.AllowsOrigin(User, GetOrigin(application.LaunchUrl)))
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Application access denied", detail: "This authorization is for a different website.");

        var access = await accessVerificationService.VerifyAsync(userId, deviceId, applicationId, cancellationToken);
        if (!access.Allowed)
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Application access denied", detail: "Your account is not currently allowed to access this application.");

        return Ok(new ApplicationCredentials(
            application.AutoFillUsername,
            credentialProtector.Unprotect(application.EncryptedAutoFillPassword)));
    }

    [HttpPost("verify")]
    [ProducesResponseType<ApplicationAccessVerificationResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ApplicationAccessVerificationResult>> Verify(
        [FromBody] AccessVerificationRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ApplicationId == Guid.Empty)
            return BadRequest(new { message = "A valid application ID is required." });

        var scopedOrigin = User.FindFirstValue(BrowserAccessTokenScope.OriginClaimType);
        if (scopedOrigin is not null)
        {
            var launchUrl = await dbContext.Applications.AsNoTracking()
                .Where(candidate => candidate.Id == request.ApplicationId)
                .Select(candidate => candidate.LaunchUrl)
                .SingleOrDefaultAsync(cancellationToken);
            if (launchUrl is null || !BrowserAccessTokenScope.AllowsOrigin(User, GetOrigin(launchUrl)))
                return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Application access denied", detail: "This authorization is for a different website.");
        }

        var userClaim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(userClaim, out var userId))
            return Unauthorized();

        if ((scopedOrigin is not null
                || string.Equals(User.FindFirstValue("auth_context"), "BrowserAppAccess", StringComparison.Ordinal))
            && !await IsProUserAsync(userId, cancellationToken))
            return ProPlanRequired();

        var result = await accessVerificationService.VerifyAsync(
            userId,
            User.FindFirstValue("device_id"),
            request.ApplicationId,
            cancellationToken);

        if (result.Reason == "security_policy_unavailable")
        {
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Access policy unavailable",
                detail: "The application access decision could not be evaluated.");
        }

        return Ok(result);
    }

    [HttpPost("secret-key")]
    [ProducesResponseType<BrowserAccessSecretKeyResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<BrowserAccessSecretKeyResponse>> AuthorizeWithSecretKey(
        [FromBody] BrowserAccessSecretKeyRequest request,
        CancellationToken cancellationToken)
    {
        var rawUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(rawUserId, out var userId))
            return Unauthorized();

        if (!await IsProUserAsync(userId, cancellationToken))
            return ProPlanRequired();

        if (!TryNormalizeOrigin(request.Origin, out var origin))
            return BadRequest(new { message = "A valid HTTP or HTTPS site origin is required." });

        var user = await dbContext.Users.SingleOrDefaultAsync(
            candidate => candidate.Id == userId && candidate.IsActive && candidate.IsEmailVerified,
            cancellationToken);
        if (user is null)
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Account unavailable", detail: "This account is inactive or its email has not been verified.");
        if (IsAdministrator(user.Role))
            return InvalidSecretKey();

        var attemptKey = $"browser-access-secret-key:{userId}";
        cache.TryGetValue(attemptKey, out int failedAttempts);
        if (failedAttempts >= 5)
            return Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many attempts", detail: "Wait before trying the account secret key again.");

        var secretKey = request.SecretKey?.Trim();
        if (secretKey is null
            || secretKey.Length < 12
            || secretKey.Length > 128
            || !string.Equals(user.AccountSecretKeyPrefix, secretKey[..Math.Min(secretKey.Length, 12)], StringComparison.Ordinal)
            || !AccountSecretKeyVerifier.Matches(user.AccountSecretKeyHash, secretKey))
        {
            cache.Set(attemptKey, failedAttempts + 1, TimeSpan.FromMinutes(15));
            dbContext.ActivityLogs.Add(new ActivityLog
            {
                Id = Guid.NewGuid(), UserId = user.Id, Timestamp = DateTimeOffset.UtcNow,
                Action = "Browser app access with account secret key", Resource = origin,
                Status = ActivityLogStatus.Denied
            });
            await dbContext.SaveChangesAsync(cancellationToken);
            return InvalidSecretKey();
        }

        if (!await IsRegisteredOriginAsync(userId, origin, cancellationToken))
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Website not verified", detail: "This website must be registered and approved in Safe Passage before credentials can be used.");

        cache.Remove(attemptKey);
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
        dbContext.ActivityLogs.Add(new ActivityLog
        {
            Id = Guid.NewGuid(), UserId = user.Id, Timestamp = DateTimeOffset.UtcNow,
            Action = "Browser app access with account secret key", Resource = origin,
            Status = ActivityLogStatus.Success
        });
        await dbContext.SaveChangesAsync(cancellationToken);

        var token = jwtTokenService.CreateAccessToken(
            user,
            User.FindFirstValue("device_id"),
            "BrowserAppAccess",
            expiresAt,
            origin);
        return Ok(new BrowserAccessSecretKeyResponse(token, "Bearer", expiresAt));
    }

    private async Task<bool> IsRegisteredOriginAsync(Guid userId, string origin, CancellationToken cancellationToken)
    {
        var groupIds = dbContext.UserGroups
            .Where(membership => membership.UserId == userId)
            .Select(membership => membership.GroupId);
        var assignedApplicationUrls = await dbContext.Applications.AsNoTracking()
            .Where(application => application.UserAccess.Any(access => access.UserId == userId)
                || application.GroupAccess.Any(access => groupIds.Contains(access.GroupId)))
            .Select(application => application.LaunchUrl)
            .ToListAsync(cancellationToken);
        if (assignedApplicationUrls.Any(url =>
                string.Equals(GetOrigin(url), origin, StringComparison.OrdinalIgnoreCase)))
            return true;

        return await dbContext.VaultSites.AsNoTracking().AnyAsync(site =>
            site.UserId == userId && site.Origin == origin && site.VerificationStatus == "Verified", cancellationToken);
    }

    private static string GetOrigin(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.GetLeftPart(UriPartial.Authority)
            : string.Empty;

    private static bool TryNormalizeOrigin(string? value, out string origin)
    {
        origin = string.Empty;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.AbsolutePath != "/"
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
            return false;
        origin = uri.GetLeftPart(UriPartial.Authority);
        return true;
    }

    private ObjectResult InvalidSecretKey() => Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: "Secret-key authorization failed",
        detail: "The account secret key is invalid or cannot be used for this account.");

    private static bool IsAdministrator(string role) =>
        string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "Administrator", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "Super Admin", StringComparison.OrdinalIgnoreCase);

    [HttpPost("request-approval")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<LoginResponse>> RequestBrowserAccessApproval(
        [FromBody] BrowserAccessRequest request,
        CancellationToken cancellationToken)
    {
        var userClaim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(userClaim, out var userId))
            return Unauthorized();

        if (!await IsProUserAsync(userId, cancellationToken))
            return ProPlanRequired();

        if (!Uri.TryCreate(request.Origin, UriKind.Absolute, out var requestedUri)
            || (requestedUri.Scheme != Uri.UriSchemeHttp && requestedUri.Scheme != Uri.UriSchemeHttps))
        {
            return BadRequest(new { message = "A valid HTTP or HTTPS site origin is required." });
        }

        var origin = requestedUri.GetLeftPart(UriPartial.Authority);
        var groupIds = dbContext.UserGroups.Where(membership => membership.UserId == userId).Select(membership => membership.GroupId);
        var assignedApplicationUrls = await dbContext.Applications.AsNoTracking()
            .Where(application => application.UserAccess.Any(access => access.UserId == userId)
                || application.GroupAccess.Any(access => groupIds.Contains(access.GroupId)))
            .Select(application => application.LaunchUrl)
            .ToListAsync(cancellationToken);
        var assignedApplicationMatches = assignedApplicationUrls.Any(url =>
            Uri.TryCreate(url, UriKind.Absolute, out var appUri)
            && string.Equals(appUri.GetLeftPart(UriPartial.Authority), origin, StringComparison.OrdinalIgnoreCase));
        var verifiedVaultSiteMatches = await dbContext.VaultSites.AsNoTracking().AnyAsync(site =>
            site.UserId == userId && site.Origin == origin && site.VerificationStatus == "Verified", cancellationToken);
        if (!assignedApplicationMatches && !verifiedVaultSiteMatches)
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Website not verified", detail: "This website must be registered and approved in Safe Passage before requesting mobile approval.");

        var cacheKey = $"browser-access:{userId}:{origin}";
        if (cache.TryGetValue(cacheKey, out _))
        {
            return Problem(
                statusCode: StatusCodes.Status429TooManyRequests,
                title: "Approval request already sent",
                detail: "Wait 15 seconds before requesting approval for this site again.");
        }

        var result = await authFlow.RequestBrowserAccessApprovalAsync(
            userId,
            User.FindFirstValue("device_id"),
            origin,
            cancellationToken);
        if (result.Failure != AuthFlowFailure.None)
            return ToProblem(result.Failure);

        cache.Set(cacheKey, true, TimeSpan.FromSeconds(15));
        return Accepted(result.Response);
    }

    private ObjectResult ToProblem(AuthFlowFailure failure)
    {
        var (statusCode, title, detail) = failure switch
        {
            AuthFlowFailure.NoActiveMobileDevice => (StatusCodes.Status409Conflict, "MFA device unavailable", "No active mobile device is registered for this account."),
            AuthFlowFailure.DeviceUnavailable => (StatusCodes.Status409Conflict, "MFA device unavailable", "The registered approval device is no longer active."),
            AuthFlowFailure.DeviceSigningKeyNotRegistered => (StatusCodes.Status409Conflict, "Device key enrollment required", "The approval device must be enrolled with a signing key."),
            AuthFlowFailure.NotificationFailed => (StatusCodes.Status503ServiceUnavailable, "MFA notification unavailable", "The approval request could not be delivered. Try again later."),
            AuthFlowFailure.UserUnavailable => (StatusCodes.Status403Forbidden, "Account unavailable", "The account is no longer active."),
            _ => (StatusCodes.Status500InternalServerError, "Authentication error", "The approval request could not be completed.")
        };

        return Problem(statusCode: statusCode, title: title, detail: detail);
    }

    private async Task<bool> IsProUserAsync(Guid userId, CancellationToken cancellationToken) =>
        (await subscriptionService.GetUserEntitlementsAsync(userId, cancellationToken)).IsPro;

    private ObjectResult ProPlanRequired() => Problem(
        statusCode: StatusCodes.Status403Forbidden,
        title: "Pro plan required",
        detail: "Browser-extension website protection is a Pro feature. Upgrade to Pro to continue.");

    public sealed record AccessVerificationRequest(Guid ApplicationId);
    public sealed record ApplicationCredentials(string Username, string Password);
    public sealed record BrowserAccessRequest([Required, StringLength(512, MinimumLength = 1)] string Origin);
    public sealed record BrowserAccessSecretKeyRequest(
        [Required, StringLength(128, MinimumLength = 12)] string SecretKey,
        [Required, StringLength(512, MinimumLength = 1)] string Origin);
    public sealed record BrowserAccessSecretKeyResponse(string AccessToken, string TokenType, DateTimeOffset ExpiresAt);
}
