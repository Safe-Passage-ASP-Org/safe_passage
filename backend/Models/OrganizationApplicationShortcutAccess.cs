namespace SafePassage.Api.Models;

public sealed class OrganizationApplicationShortcutAccess
{
    public Guid OrganizationId { get; set; }
    public Guid ShortcutId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Organization Organization { get; set; } = null!;
    public UserApplicationShortcut Shortcut { get; set; } = null!;
}
