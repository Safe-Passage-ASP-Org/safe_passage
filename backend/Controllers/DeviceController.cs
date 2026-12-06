using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafePassage.Api.Contracts.Devices;
using SafePassage.Api.Data;
using SafePassage.Api.Middleware;
using SafePassage.Api.Models;
using SafePassage.Api.Services;

namespace SafePassage.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/devices")]
public sealed class DeviceController(
    IDeviceManagementService deviceManagement,
    DeviceBootstrapService bootstrapService,
    PendingDeviceRegistrationService pendingDeviceRegistration,
    ApplicationDbContext dbContext) : ControllerBase
{
    /// <summary>Credential-verified first-device setup for accounts without an enrolled MFA device.</summary>
    [AllowAnonymous]
    [HttpPost("bootstrap")]
    public async Task<ActionResult<DeviceBootstrapResponse>> Bootstrap(
        [FromBody] DeviceBootstrapRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await bootstrapService.EnrollAsync(request, cancellationToken);
            return result is null ? Unauthorized() : Ok(result);
        }
        catch (ArgumentException exception)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid device key", detail: exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Device setup unavailable", detail: exception.Message);
        }
    }

    /// <summary>Registers and trusts this authenticated user's device.</summary>
    [Authorize]
    [HttpPost("register")]
    [ProducesResponseType<DeviceResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DeviceResponse>> Register(
        [FromBody] DeviceRegistrationRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        var result = await deviceManagement.RegisterAsync(userId, request, cancellationToken);
        if (result.Failure == DeviceManagementFailure.None)
            return CreatedAtAction(nameof(GetById), new { id = result.Response!.Id }, result.Response);

        return ToProblem(result.Failure);
    }

    /// <summary>Registers and trusts a device after password verification when MFA has not completed.</summary>
    [AllowAnonymous]
    [HttpPost("register-pending")]
    [ProducesResponseType<DeviceResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DeviceResponse>> RegisterPending(
        [FromBody] PendingDeviceRegistrationRequest request,
        CancellationToken cancellationToken)
    {
        var result = await pendingDeviceRegistration.RegisterAsync(request, cancellationToken);
        if (result is null)
            return Problem(statusCode: StatusCodes.Status401Unauthorized,
                title: "Sign-in verification failed",
                detail: "The account credentials are invalid or the account is inactive.");

        if (result.Failure == DeviceManagementFailure.None)
            return CreatedAtAction(nameof(GetById), new { id = result.Response!.Id }, result.Response);

        return ToProblem(result.Failure);
    }

    /// <summary>Sends an email verification code to authorize replacing a lost or mismatched device key.</summary>
    [AllowAnonymous]
    [HttpPost("recover-signing-key")]
    [ProducesResponseType<DeviceRecoveryCodeResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<DeviceRecoveryCodeResponse>> RecoverSigningKey(
        [FromBody] PendingDeviceRegistrationRequest request,
        CancellationToken cancellationToken)
    {
        DeviceManagementResult<DeviceRecoveryCodeResponse>? result;
        try
        {
            result = await pendingDeviceRegistration.RecoverSigningKeyAsync(request, cancellationToken);
        }
        catch (EmailDeliveryException)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Email verification unavailable",
                detail: "The verification email could not be sent. Wait a moment and try again.");
        }
        if (result is null)
            return Problem(statusCode: StatusCodes.Status401Unauthorized,
                title: "Sign-in verification failed",
                detail: "The account credentials are invalid or the account is inactive.");

        if (result.Failure == DeviceManagementFailure.None)
            return Accepted(result.Response);

        return ToProblem(result);
    }

    /// <summary>Confirms a device signing-key recovery with the one-time code sent to the account email.</summary>
    [AllowAnonymous]
    [HttpPost("recover-signing-key/confirm")]
    [ProducesResponseType<DeviceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<DeviceResponse>> ConfirmSigningKeyRecovery(
        [FromBody] ConfirmDeviceRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        var result = await pendingDeviceRegistration.ConfirmSigningKeyRecoveryAsync(request, cancellationToken);
        if (result is null)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Verification failed", detail: "The verification code is invalid or expired.");

        return result.Failure == DeviceManagementFailure.None
            ? Ok(result.Response)
            : ToProblem(result);
    }

    /// <summary>Lists registered devices for the user (or all devices for administrators).</summary>
    [Authorize]
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<DeviceResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DeviceResponse>>> GetAll(CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        var devices = await deviceManagement.GetAllAsync(userId, IsAdministrator(), cancellationToken);
        return Ok(devices);
    }

    /// <summary>Enrolls the first signing public key for this user's active trusted device.</summary>
    [HttpPut("signing-key")]
    [ProducesResponseType<DeviceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DeviceResponse>> EnrollSigningKey(
        [FromBody] DeviceSigningKeyRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        var result = await deviceManagement.EnrollSigningKeyAsync(userId, request, cancellationToken);
        return result.Failure == DeviceManagementFailure.None
            ? Ok(result.Response)
            : ToProblem(result.Failure);
    }

    /// <summary>Registers a push notification token for the mobile device.</summary>
    [HttpPost("push-token")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RegisterPushToken(
        [FromBody] PushTokenRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        if (string.IsNullOrWhiteSpace(request.Token))
            return BadRequest(new { message = "Push token is required." });

        var normalizedToken = request.Token.Trim();
        var normalizedPlatform = string.IsNullOrWhiteSpace(request.Platform) ? null : request.Platform.Trim();

        Device? device = null;
        if (!string.IsNullOrWhiteSpace(request.DeviceId))
        {
            device = await dbContext.Devices
                .FirstOrDefaultAsync(d => d.UserId == userId && d.DeviceId == request.DeviceId.Trim(), cancellationToken);
        }

        device ??= await dbContext.Devices
            .Where(d => d.UserId == userId && d.Status == DeviceStatus.Active)
            .OrderByDescending(d => d.LastActiveDate ?? d.RegistrationDate)
            .FirstOrDefaultAsync(cancellationToken);

        if (device is not null)
        {
            device.PushToken = normalizedToken;
            device.PushPlatform = normalizedPlatform;
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return Ok(new { success = true, persisted = device is not null, message = "Push token registered." });
    }

    /// <summary>Returns one registered device to its owner or an administrator.</summary>
    [Authorize(Roles = "Admin,Administrator,Super Admin")]
    [HttpGet("{id:guid}")]
    [ProducesResponseType<DeviceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<DeviceResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await deviceManagement.GetByIdAsync(id, cancellationToken);
        if (result.Failure == DeviceManagementFailure.None
            && !IsAdministrator()
            && result.Response!.UserId != requesterId)
            return Forbid();

        return result.Failure == DeviceManagementFailure.None
            ? Ok(result.Response)
            : ToProblem(result.Failure);
    }

    /// <summary>Updates reported security posture for an enrolled device.</summary>
    [Authorize]
    [HttpPost("posture")]
    [ProducesResponseType<DeviceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeviceResponse>> UpdatePosture(
        [FromBody] DevicePostureUpdateRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        var result = await deviceManagement.UpdatePostureAsync(userId, request, cancellationToken);
        return result.Failure == DeviceManagementFailure.None
            ? Ok(result.Response)
            : ToProblem(result);
    }

    /// <summary>Approves and trusts a registered device.</summary>
    [Authorize(Roles = "Admin,Administrator,Super Admin")]
    [HttpPut("{id:guid}/trust")]
    [ProducesResponseType<DeviceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeviceResponse>> Trust(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var actorId))
            return Unauthorized();

        var result = await deviceManagement.TrustAsync(id, actorId, cancellationToken);
        return result.Failure == DeviceManagementFailure.None
            ? Ok(result.Response)
            : ToProblem(result);
    }

    /// <summary>Revokes and disables a registered device.</summary>
    [Authorize]
    [HttpPut("{id:guid}/revoke")]
    [ProducesResponseType<DeviceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<DeviceResponse>> Revoke(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var actorId))
            return Unauthorized();

        var device = await deviceManagement.GetByIdAsync(id, cancellationToken);
        if (device.Failure != DeviceManagementFailure.None)
            return ToProblem(device.Failure);
        if (!IsAdministrator() && device.Response!.UserId != actorId)
            return Forbid();

        var result = await deviceManagement.RevokeAsync(id, actorId, cancellationToken);
        return result.Failure == DeviceManagementFailure.None
            ? Ok(result.Response)
            : ToProblem(result.Failure);
    }


    private bool TryGetUserId(out Guid userId)
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(claim, out userId);
    }

    private bool IsAdministrator() =>
        User.IsInRole("Admin") || User.IsInRole("Administrator") || User.IsInRole("Super Admin");

    private ObjectResult ToProblem(DeviceManagementFailure failure, string? detailOverride = null)
    {
        var (statusCode, title, detail) = failure switch
        {
            DeviceManagementFailure.UserUnavailable => (StatusCodes.Status403Forbidden, "Account unavailable", "The account is not active."),
            DeviceManagementFailure.DuplicateDevice => (StatusCodes.Status409Conflict, "Device already registered", "This hardware fingerprint is already registered."),
            DeviceManagementFailure.InvalidSigningKey => (StatusCodes.Status400BadRequest, "Invalid signing key", "The supplied signing key is not a valid P-256 public key."),
            DeviceManagementFailure.SigningKeyAlreadyRegistered => (StatusCodes.Status409Conflict, "Signing key already enrolled", "A different signing key is already bound to this device."),
            DeviceManagementFailure.NotFound => (StatusCodes.Status404NotFound, "Device not found", "The requested device does not exist."),
            DeviceManagementFailure.PostureNonCompliant => (StatusCodes.Status403Forbidden, "Device posture non-compliant", detailOverride ?? "The device does not meet the enforced security posture policy."),
            DeviceManagementFailure.PlanLimitReached => (StatusCodes.Status403Forbidden, "Pro plan required", detailOverride ?? "Upgrade to Pro to add another trusted device."),
            DeviceManagementFailure.EmailUnverified => (StatusCodes.Status403Forbidden, "Email verification required", detailOverride ?? "Verify your account email before device recovery."),
            DeviceManagementFailure.RecoveryCodeInvalid => (StatusCodes.Status400BadRequest, "Invalid verification code", detailOverride ?? "The verification code is invalid or expired."),
            DeviceManagementFailure.RecoveryCodeThrottled => (StatusCodes.Status429TooManyRequests, "Wait before requesting another code", detailOverride ?? "A verification code was sent recently."),
            DeviceManagementFailure.RecoveryCodeRequired => (StatusCodes.Status409Conflict, "Email verification required", detailOverride ?? "Confirm the replacement key using the account email verification code."),
            _ => (StatusCodes.Status500InternalServerError, "Device operation failed", "The device operation could not be completed.")
        };

        return Problem(statusCode: statusCode, title: title, detail: detail);
    }

    private ObjectResult ToProblem<T>(DeviceManagementResult<T> result) =>
        ToProblem(result.Failure, result.Detail);
}

public sealed record PushTokenRequest(string? Token, string? Platform, string? DeviceId = null);
