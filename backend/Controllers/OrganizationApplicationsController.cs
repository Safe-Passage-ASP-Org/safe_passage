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
[Route("api/organizations/{organizationId:guid}/applications")]
public sealed class OrganizationApplicationsController(
    ApplicationDbContext dbContext,
    ISubscriptionService subscriptionService) : ControllerBase
{
    [HttpGet("catalog")]
    public async Task<ActionResult<IReadOnlyList<OrganizationApplicationCatalogItem>>> GetCatalog(
        Guid organizationId,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        var accessError = await ValidateManagerAccessAsync(organizationId, userId, cancellationToken);
        if (accessError is not null)
            return accessError;

        var applications = await dbContext.Applications.AsNoTracking()
            .Where(application => application.IsPublished)
            .OrderBy(application => application.Name)
            .Select(application => new OrganizationApplicationCatalogItem(
                application.Id,
                application.Name,
                application.Description,
                application.LaunchUrl,
                application.Category,
                dbContext.ApplicationOrganizationAccesses.Any(access =>
                    access.OrganizationId == organizationId && access.ApplicationId == application.Id)))
            .ToListAsync(cancellationToken);

        return Ok(applications);
    }

    [HttpGet("personal-shortcuts")]
    public async Task<ActionResult<IReadOnlyList<OrganizationShortcutItem>>> GetPersonalShortcuts(
        Guid organizationId,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        var accessError = await ValidateManagerAccessAsync(organizationId, userId, cancellationToken);
        if (accessError is not null)
            return accessError;

        var shortcuts = await dbContext.UserApplicationShortcuts.AsNoTracking()
            .Where(shortcut => shortcut.UserId == userId)
            .OrderBy(shortcut => shortcut.Name)
            .Select(shortcut => new OrganizationShortcutItem(
                shortcut.Id,
                shortcut.Name,
                shortcut.Description,
                shortcut.LaunchUrl,
                dbContext.OrganizationApplicationShortcutAccesses.Any(access =>
                    access.OrganizationId == organizationId && access.ShortcutId == shortcut.Id)))
            .ToListAsync(cancellationToken);

        return Ok(shortcuts);
    }

    [HttpPost("personal-shortcuts/{shortcutId:guid}")]
    public async Task<IActionResult> AddPersonalShortcut(
        Guid organizationId,
        Guid shortcutId,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        var accessError = await ValidateManagerAccessAsync(organizationId, userId, cancellationToken);
        if (accessError is not null)
            return accessError;

        var shortcutExists = await dbContext.UserApplicationShortcuts.AnyAsync(
            shortcut => shortcut.Id == shortcutId && shortcut.UserId == userId,
            cancellationToken);
        if (!shortcutExists)
            return NotFound(new { message = "The application is not in your My Applications list." });

        var alreadyAdded = await dbContext.OrganizationApplicationShortcutAccesses.AnyAsync(
            access => access.OrganizationId == organizationId && access.ShortcutId == shortcutId,
            cancellationToken);
        if (alreadyAdded)
            return Conflict(new { message = "This application is already available to the Organization." });

        dbContext.OrganizationApplicationShortcutAccesses.Add(new OrganizationApplicationShortcutAccess
        {
            OrganizationId = organizationId,
            ShortcutId = shortcutId
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        return Ok(new { message = "Application added to the Organization." });
    }

    [HttpDelete("personal-shortcuts/{shortcutId:guid}")]
    public async Task<IActionResult> RemovePersonalShortcut(
        Guid organizationId,
        Guid shortcutId,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        var accessError = await ValidateManagerAccessAsync(
            organizationId, userId, cancellationToken, requireActiveEntitlement: false);
        if (accessError is not null)
            return accessError;

        var access = await dbContext.OrganizationApplicationShortcutAccesses.SingleOrDefaultAsync(
            candidate => candidate.OrganizationId == organizationId && candidate.ShortcutId == shortcutId,
            cancellationToken);
        if (access is null)
            return NotFound(new { message = "This application is not shared with the Organization." });

        dbContext.OrganizationApplicationShortcutAccesses.Remove(access);
        await dbContext.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpPost("{applicationId:guid}")]
    public async Task<IActionResult> AddApplication(
        Guid organizationId,
        Guid applicationId,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        var accessError = await ValidateManagerAccessAsync(organizationId, userId, cancellationToken);
        if (accessError is not null)
            return accessError;

        var application = await dbContext.Applications.SingleOrDefaultAsync(
            candidate => candidate.Id == applicationId && candidate.IsPublished,
            cancellationToken);
        if (application is null)
            return NotFound(new { message = "The application is not available in the catalog." });

        var alreadyAdded = await dbContext.ApplicationOrganizationAccesses.AnyAsync(
            access => access.OrganizationId == organizationId && access.ApplicationId == applicationId,
            cancellationToken);
        if (alreadyAdded)
            return Conflict(new { message = "This application is already connected to the organization." });

        dbContext.ApplicationOrganizationAccesses.Add(new ApplicationOrganizationAccess
        {
            OrganizationId = organizationId,
            ApplicationId = applicationId
        });
        await dbContext.SaveChangesAsync(cancellationToken);

        return Ok(new { message = "Application connected to the organization." });
    }

    [HttpDelete("{applicationId:guid}")]
    public async Task<IActionResult> RemoveApplication(
        Guid organizationId,
        Guid applicationId,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        var accessError = await ValidateManagerAccessAsync(
            organizationId, userId, cancellationToken, requireActiveEntitlement: false);
        if (accessError is not null)
            return accessError;

        var access = await dbContext.ApplicationOrganizationAccesses.SingleOrDefaultAsync(
            candidate => candidate.OrganizationId == organizationId
                && candidate.ApplicationId == applicationId,
            cancellationToken);
        if (access is null)
            return NotFound(new { message = "This application is not connected to the organization." });

        dbContext.ApplicationOrganizationAccesses.Remove(access);
        await dbContext.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private async Task<ActionResult?> ValidateManagerAccessAsync(
        Guid organizationId,
        Guid userId,
        CancellationToken cancellationToken,
        bool requireActiveEntitlement = true)
    {
        var userExists = await dbContext.Users.AnyAsync(
            user => user.Id == userId && user.IsActive,
            cancellationToken);
        if (!userExists)
            return Unauthorized();

        var isPlatformAdmin = User.IsInRole("Admin")
            || User.IsInRole("Administrator")
            || User.IsInRole("Super Admin");
        if (isPlatformAdmin)
            return Forbid();

        if (requireActiveEntitlement
            && !(await subscriptionService.GetUserEntitlementsAsync(userId, cancellationToken)).IsPro)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "Organization access requires an active Pro subscription."
            });
        }

        var organizationExists = await dbContext.Organizations.AnyAsync(
            organization => organization.Id == organizationId && organization.IsActive,
            cancellationToken);
        if (!organizationExists)
            return NotFound();

        var membership = await dbContext.OrganizationMemberships.SingleOrDefaultAsync(
            candidate => candidate.OrganizationId == organizationId
                && candidate.UserId == userId
                && candidate.Status == OrganizationMembershipStatus.Active,
            cancellationToken);
        if (membership is null)
            return NotFound();
        if (membership.Role is not (OrganizationMembershipRole.Owner or OrganizationMembershipRole.Manager))
            return Forbid();

        return null;
    }

    private bool TryGetUserId(out Guid userId)
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(claim, out userId);
    }

    public sealed record OrganizationApplicationCatalogItem(
        Guid Id,
        string Name,
        string Description,
        string LaunchUrl,
        string Category,
        bool IsAdded);

    public sealed record OrganizationShortcutItem(Guid Id, string Name, string Description, string LaunchUrl, bool IsAdded);
}
