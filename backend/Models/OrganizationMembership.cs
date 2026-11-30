using System.ComponentModel.DataAnnotations;

namespace SafePassage.Api.Models;

public sealed class OrganizationMembership
{
    public Guid OrganizationId { get; set; }
    public Organization Organization { get; set; } = null!;

    public Guid UserId { get; set; }
    public User User { get; set; } = null!;

    [EnumDataType(typeof(OrganizationMembershipRole))]
    public OrganizationMembershipRole Role { get; set; } = OrganizationMembershipRole.Member;

    [EnumDataType(typeof(OrganizationMembershipStatus))]
    public OrganizationMembershipStatus Status { get; set; } = OrganizationMembershipStatus.Invited;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? JoinedAt { get; set; }
}
