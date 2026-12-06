using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafePassage.Api.Data;
using SafePassage.Api.Models;
using SafePassage.Api.Services;

namespace SafePassage.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/organizations")]
public sealed class SelfServiceOrganizationsController(
    ApplicationDbContext dbContext,
    ISubscriptionService subscriptionService) : ControllerBase
{
    [HttpPost("self")]
    public async Task<ActionResult<OrganizationSummary>> Create(
        [FromBody] CreateOrganizationRequest request,
        CancellationToken cancellationToken)
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(claim, out var userId))
            return Unauthorized();

        var user = await dbContext.Users.SingleOrDefaultAsync(
            candidate => candidate.Id == userId && candidate.IsActive,
            cancellationToken);
        if (user is null)
            return Unauthorized();
        if (IsPlatformAdminRole(user.Role))
            return Forbid();

        var entitlements = await subscriptionService.GetUserEntitlementsAsync(userId, cancellationToken);
        if (!entitlements.IsPro)
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "Organization access requires an active Pro subscription."
            });

        var name = request.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120)
            return BadRequest(new { message = "Organization name is required and must be 120 characters or fewer." });
        if ((request.Description?.Length ?? 0) > 1000)
            return BadRequest(new { message = "Organization description must be 1000 characters or fewer." });

        var now = DateTimeOffset.UtcNow;
        var organization = new Organization
        {
            Id = Guid.NewGuid(),
            Name = name,
            Description = request.Description?.Trim(),
            CreatedAt = now,
            IsActive = true
        };
        organization.Memberships.Add(new OrganizationMembership
        {
            OrganizationId = organization.Id,
            UserId = userId,
            Role = OrganizationMembershipRole.Owner,
            Status = OrganizationMembershipStatus.Active,
            CreatedAt = now,
            JoinedAt = now
        });

        dbContext.Organizations.Add(organization);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Created(
            $"/api/organizations/{organization.Id}",
            new OrganizationSummary(
                organization.Id,
                organization.Name,
                organization.Description,
                organization.CreatedAt,
                organization.IsActive,
                1,
                OrganizationMembershipRole.Owner.ToString(),
                OrganizationMembershipStatus.Active.ToString()));
    }

    private static bool IsPlatformAdminRole(string? role) =>
        string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "Administrator", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "Super Admin", StringComparison.OrdinalIgnoreCase);

    public sealed record CreateOrganizationRequest(string? Name, string? Description);

    public sealed record OrganizationSummary(
        Guid Id,
        string Name,
        string? Description,
        DateTimeOffset CreatedAt,
        bool IsActive,
        int ActiveMemberCount,
        string? Role,
        string? Status);
}
