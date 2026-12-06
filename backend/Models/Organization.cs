using System.ComponentModel.DataAnnotations;

namespace SafePassage.Api.Models;

public sealed class Organization : IValidatableObject
{
    public Guid Id { get; set; }

    [Required]
    [StringLength(120)]
    public string Name { get; set; } = string.Empty;

    [StringLength(1000)]
    public string? Description { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool IsActive { get; set; } = true;

    public ICollection<OrganizationMembership> Memberships { get; set; } = new List<OrganizationMembership>();
    public ICollection<OrganizationApplicationShortcutAccess> ApplicationShortcutAccesses { get; set; } = new List<OrganizationApplicationShortcutAccess>();

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Name))
            yield return new ValidationResult("Organization name is required.", [nameof(Name)]);
    }
}

public enum OrganizationMembershipRole
{
    Owner,
    Manager,
    Member
}

public enum OrganizationMembershipStatus
{
    Invited,
    Active,
    Revoked
}
