using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using System.Net.Mail;
using SafePassage.Api.Services;

namespace SafePassage.Api.Controllers;

[AllowAnonymous]
[ApiController]
[Route("api/auth")]
public sealed class AccountActivationController(
    IAccountActivationService accountActivationService,
    IMemoryCache cache) : ControllerBase
{
    [HttpPost("password/reset-request")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> RequestPasswordReset(
        [FromBody] PasswordResetRequest request,
        CancellationToken cancellationToken)
    {
        const string genericResponse = "If an active account matches that email, a password reset link will be sent.";
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var cacheKey = $"password-reset-request:{ip}";
        var requestCount = cache.GetOrCreate(cacheKey, entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
            return 0;
        });
        cache.Set(cacheKey, requestCount + 1, TimeSpan.FromHours(1));
        if (requestCount >= 10)
            return Accepted(new { message = genericResponse });

        var email = request.Email?.Trim();
        if (string.IsNullOrWhiteSpace(email) || email.Length > 320
            || !MailAddress.TryCreate(email, out var address)
            || !string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Enter a valid email address." });

        await accountActivationService.RequestPasswordResetAsync(email, cancellationToken);
        return Accepted(new { message = genericResponse });
    }

    [HttpPost("password/reset")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status410Gone)]
    public async Task<IActionResult> ResetPassword(
        [FromBody] ResetPasswordRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Token))
            return BadRequest(new { message = "A password reset token is required." });
        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length is < 12 or > 1024)
            return BadRequest(new { message = "Password must be between 12 and 1024 characters." });

        var reset = await accountActivationService.ResetPasswordAsync(request.Token, request.Password, cancellationToken);
        return reset ? NoContent() : Problem(
            statusCode: StatusCodes.Status410Gone,
            title: "Password reset link unavailable",
            detail: "This password reset link is invalid, expired, or has already been used.");
    }

    [HttpPost("activate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status410Gone)]
    public async Task<IActionResult> Activate(
        [FromBody] ActivateAccountRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Token))
            return BadRequest(new { message = "An activation token is required." });
        if (request.Password is not null
            && (string.IsNullOrWhiteSpace(request.Password)
                || request.Password.Length < 12
                || request.Password.Length > 1024))
        {
            return BadRequest(new { message = "Password must be between 12 and 1024 characters." });
        }

        var result = await accountActivationService.ActivateAsync(
            request.Token,
            request.Password,
            cancellationToken);
        return result == AccountActivationResult.Activated
            ? NoContent()
            : result == AccountActivationResult.PasswordRequired
                ? BadRequest(new { message = "Choose a password with at least 12 characters to activate this account." })
                : Problem(
                statusCode: StatusCodes.Status410Gone,
                title: "Activation link unavailable",
                detail: "This activation link is invalid, expired, or has already been used.");
    }

    public sealed record ActivateAccountRequest(string? Token, string? Password = null);
    public sealed record PasswordResetRequest(string? Email);
    public sealed record ResetPasswordRequest(string? Token, string? Password);
}
