namespace SafePassage.Api.Models;

public sealed class UserApplicationShortcut
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string LaunchUrl { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public User User { get; set; } = null!;
    public ICollection<OrganizationApplicationShortcutAccess> OrganizationAccess { get; set; } = new List<OrganizationApplicationShortcutAccess>();
}
