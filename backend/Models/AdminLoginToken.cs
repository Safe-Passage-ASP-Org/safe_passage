namespace SafePassage.Api.Models;

public sealed class AdminLoginToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public string? ProtectedOtpCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset? ExpirationWarningSentAt { get; set; }
    public DateTimeOffset? ExpiredNoticeSentAt { get; set; }
    public int FailedAttempts { get; set; }

    public User User { get; set; } = null!;
}
