using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafePassage.Api.Data;
using SafePassage.Api.Models;

namespace SafePassage.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/applications")]
public sealed class UserApplicationsController(ApplicationDbContext dbContext) : ControllerBase
{
    [HttpGet("mine")]
    public async Task<ActionResult<IReadOnlyList<AccessibleApplication>>> GetMine(CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId) || !await dbContext.Users.AnyAsync(user => user.Id == userId && user.IsActive, cancellationToken))
            return Unauthorized();

        var applications = await dbContext.Applications
            .AsNoTracking()
            .Where(application => application.OrganizationAccess.Any(access =>
                access.Organization.IsActive
                && access.Organization.Memberships.Any(membership =>
                    membership.UserId == userId
                    && membership.Status == OrganizationMembershipStatus.Active)))
            .OrderBy(application => application.Name)
            .Select(application => new AccessibleApplication(
                application.Id,
                application.Name,
                application.Description,
                application.LaunchUrl,
                application.Category,
                application.AutoFillUsername,
                !string.IsNullOrEmpty(application.EncryptedAutoFillPassword),
                application.Id == DbInitializer.FinanceTestApplicationId))
            .ToListAsync(cancellationToken);

        return Ok(applications);
    }

    [HttpGet("mine/organizations")]
    public async Task<ActionResult<IReadOnlyList<OrganizationAccessibleApplication>>> GetMyOrganizationApplications(
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId) || !await dbContext.Users.AnyAsync(user => user.Id == userId && user.IsActive, cancellationToken))
            return Unauthorized();

        var rows = await (
            from access in dbContext.ApplicationOrganizationAccesses.AsNoTracking()
            join membership in dbContext.OrganizationMemberships.AsNoTracking()
                on access.OrganizationId equals membership.OrganizationId
            where membership.UserId == userId
                && membership.Status == OrganizationMembershipStatus.Active
                && membership.Organization.IsActive
            select new
            {
                access.Application.Id,
                access.Application.Name,
                access.Application.Description,
                access.Application.LaunchUrl,
                access.Application.Category,
                OrganizationName = membership.Organization.Name
            }).ToListAsync(cancellationToken);

        var applications = rows
            .GroupBy(row => new { row.Id, row.Name, row.Description, row.LaunchUrl, row.Category })
            .OrderBy(group => group.Key.Name)
            .Select(group => new OrganizationAccessibleApplication(
                group.Key.Id,
                group.Key.Name,
                group.Key.Description,
                group.Key.LaunchUrl,
                group.Key.Category,
                group.Select(row => row.OrganizationName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).ToList()))
            .ToList();

        var shortcutRows = await (
            from access in dbContext.OrganizationApplicationShortcutAccesses.AsNoTracking()
            join membership in dbContext.OrganizationMemberships.AsNoTracking()
                on access.OrganizationId equals membership.OrganizationId
            where membership.UserId == userId
                && membership.Status == OrganizationMembershipStatus.Active
                && membership.Organization.IsActive
            select new
            {
                access.Shortcut.Id,
                access.Shortcut.Name,
                access.Shortcut.Description,
                access.Shortcut.LaunchUrl,
                OrganizationName = membership.Organization.Name
            }).ToListAsync(cancellationToken);

        var sharedShortcuts = shortcutRows
            .GroupBy(row => new { row.Id, row.Name, row.Description, row.LaunchUrl })
            .OrderBy(group => group.Key.Name)
            .Select(group => new OrganizationAccessibleApplication(
                group.Key.Id,
                group.Key.Name,
                group.Key.Description,
                group.Key.LaunchUrl,
                "Personal shortcut",
                group.Select(row => row.OrganizationName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).ToList(),
                true));

        return Ok(applications.Concat(sharedShortcuts)
            .OrderBy(application => application.Name, StringComparer.OrdinalIgnoreCase)
            .ToList());
    }

    [HttpGet("mine/shortcuts")]
    public async Task<ActionResult<IReadOnlyList<UserApplicationShortcutResponse>>> GetMyShortcuts(CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId) || !await dbContext.Users.AnyAsync(user => user.Id == userId && user.IsActive, cancellationToken))
            return Unauthorized();

        var shortcuts = await dbContext.UserApplicationShortcuts.AsNoTracking()
            .Where(shortcut => shortcut.UserId == userId)
            .OrderBy(shortcut => shortcut.Name)
            .Select(shortcut => new UserApplicationShortcutResponse(
                shortcut.Id, shortcut.Name, shortcut.Description, shortcut.LaunchUrl, shortcut.CreatedAt))
            .ToListAsync(cancellationToken);
        return Ok(shortcuts);
    }

    [HttpPost("mine/shortcuts")]
    public async Task<ActionResult<UserApplicationShortcutResponse>> AddShortcut(
        [FromBody] UserApplicationShortcutRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId) || !await dbContext.Users.AnyAsync(user => user.Id == userId && user.IsActive, cancellationToken))
            return Unauthorized();
        if (!TryValidateShortcut(request, out var name, out var description, out var launchUrl, out var error))
            return BadRequest(new { message = error });
        if (await dbContext.UserApplicationShortcuts.CountAsync(shortcut => shortcut.UserId == userId, cancellationToken) >= 50)
            return Conflict(new { message = "You can save up to 50 personal application shortcuts." });

        var shortcut = new UserApplicationShortcut
        {
            Id = Guid.NewGuid(), UserId = userId, Name = name,
            Description = description, LaunchUrl = launchUrl, CreatedAt = DateTimeOffset.UtcNow
        };
        dbContext.UserApplicationShortcuts.Add(shortcut);
        try { await dbContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException)
        {
            return Conflict(new { message = "A personal application with this name already exists." });
        }
        return Ok(new UserApplicationShortcutResponse(shortcut.Id, shortcut.Name, shortcut.Description, shortcut.LaunchUrl, shortcut.CreatedAt));
    }

    [HttpPut("mine/shortcuts/{id:guid}")]
    public async Task<ActionResult<UserApplicationShortcutResponse>> UpdateShortcut(
        Guid id,
        [FromBody] UserApplicationShortcutRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId) || !await dbContext.Users.AnyAsync(user => user.Id == userId && user.IsActive, cancellationToken))
            return Unauthorized();
        if (!TryValidateShortcut(request, out var name, out var description, out var launchUrl, out var error))
            return BadRequest(new { message = error });

        var shortcut = await dbContext.UserApplicationShortcuts.SingleOrDefaultAsync(
            candidate => candidate.Id == id && candidate.UserId == userId, cancellationToken);
        if (shortcut is null) return NotFound();
        shortcut.Name = name;
        shortcut.Description = description;
        shortcut.LaunchUrl = launchUrl;
        try { await dbContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException)
        {
            return Conflict(new { message = "A personal application with this name already exists." });
        }
        return Ok(new UserApplicationShortcutResponse(shortcut.Id, shortcut.Name, shortcut.Description, shortcut.LaunchUrl, shortcut.CreatedAt));
    }

    [HttpDelete("mine/shortcuts/{id:guid}")]
    public async Task<IActionResult> RemoveShortcut(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId) || !await dbContext.Users.AnyAsync(user => user.Id == userId && user.IsActive, cancellationToken))
            return Unauthorized();
        var shortcut = await dbContext.UserApplicationShortcuts.SingleOrDefaultAsync(
            candidate => candidate.Id == id && candidate.UserId == userId, cancellationToken);
        if (shortcut is null) return NotFound();
        dbContext.UserApplicationShortcuts.Remove(shortcut);
        await dbContext.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private static bool TryValidateShortcut(
        UserApplicationShortcutRequest? request,
        out string name,
        out string description,
        out string launchUrl,
        out string error)
    {
        name = request?.Name?.Trim() ?? string.Empty;
        description = request?.Description?.Trim() ?? string.Empty;
        launchUrl = request?.LaunchUrl?.Trim() ?? string.Empty;
        if (name.Length is 0 or > 120) { error = "Application name is required and must be 120 characters or fewer."; return false; }
        if (description.Length > 500) { error = "Description must be 500 characters or fewer."; return false; }
        if (!Uri.TryCreate(launchUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && !(uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp)))
        { error = "Application URL must use HTTPS. HTTP is allowed only for localhost development."; return false; }
        error = string.Empty;
        return true;
    }

    [HttpGet("catalog")]
    public async Task<ActionResult<IReadOnlyList<CatalogApplication>>> GetCatalog(CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId) || !await dbContext.Users.AnyAsync(user => user.Id == userId && user.IsActive, cancellationToken))
            return Unauthorized();

        var groupIds = dbContext.UserGroups.Where(membership => membership.UserId == userId).Select(membership => membership.GroupId);
        var directAccess = await dbContext.ApplicationUserAccesses.AsNoTracking()
            .Where(access => access.UserId == userId).Select(access => access.ApplicationId).ToListAsync(cancellationToken);
        var groupAccess = await dbContext.ApplicationGroupAccesses.AsNoTracking()
            .Where(access => groupIds.Contains(access.GroupId)).Select(access => access.ApplicationId).ToListAsync(cancellationToken);
        var organizationIds = dbContext.OrganizationMemberships
            .Where(membership => membership.UserId == userId
                && membership.Status == OrganizationMembershipStatus.Active
                && membership.Organization.IsActive)
            .Select(membership => membership.OrganizationId);
        var organizationAccess = await dbContext.ApplicationOrganizationAccesses.AsNoTracking()
            .Where(access => organizationIds.Contains(access.OrganizationId)).Select(access => access.ApplicationId).ToListAsync(cancellationToken);
        var assignedIds = directAccess.Concat(groupAccess).Concat(organizationAccess).ToHashSet();
        var recentRequests = await dbContext.ApplicationAccessRequests.AsNoTracking()
            .Where(request => request.UserId == userId)
            .OrderByDescending(request => request.RequestedAt)
            .Select(request => new { request.ApplicationId, request.Status })
            .ToListAsync(cancellationToken);
        var requestStatus = recentRequests.GroupBy(request => request.ApplicationId)
            .ToDictionary(group => group.Key, group => group.First().Status);

        var applications = await dbContext.Applications.AsNoTracking()
            .Where(application => application.IsPublished)
            .OrderBy(application => application.Name)
            .Select(application => new { application.Id, application.Name, application.Description, application.LaunchUrl, application.AllowAccessRequests })
            .ToListAsync(cancellationToken);

        return Ok(applications.Select(application => new CatalogApplication(
            application.Id,
            application.Name,
            application.Description,
            application.LaunchUrl,
            assignedIds.Contains(application.Id),
            application.AllowAccessRequests,
            requestStatus.GetValueOrDefault(application.Id))));
    }

    [HttpGet("requests/mine")]
    public async Task<ActionResult<IReadOnlyList<MyAccessRequest>>> GetMyRequests(CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId) || !await dbContext.Users.AnyAsync(user => user.Id == userId && user.IsActive, cancellationToken))
            return Unauthorized();

        var requests = await dbContext.ApplicationAccessRequests.AsNoTracking()
            .Where(request => request.UserId == userId)
            .OrderByDescending(request => request.RequestedAt)
            .Select(request => new MyAccessRequest(
                request.Id,
                request.ApplicationId,
                request.Application.Name,
                request.Status,
                request.Reason,
                request.RequestedAt,
                request.ReviewedAt,
                request.DecisionNote))
            .ToListAsync(cancellationToken);
        return Ok(requests);
    }

    [HttpPost("{applicationId:guid}/requests")]
    public IActionResult RequestAccess(Guid applicationId) =>
        StatusCode(StatusCodes.Status410Gone, new
        {
            message = "Individual application requests are no longer supported. Ask an Organization Owner or Manager to connect the application."
        });

    private bool TryGetUserId(out Guid userId)
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(claim, out userId);
    }

    private void AddAudit(Guid userId, string action, string resource, ActivityLogStatus status)
    {
        dbContext.ActivityLogs.Add(new ActivityLog
        {
            Id = Guid.NewGuid(), UserId = userId, Timestamp = DateTimeOffset.UtcNow,
            Action = action, Resource = resource, Status = status
        });
    }

public sealed record AccessibleApplication(
    Guid Id,
    string Name,
    string Description,
    string LaunchUrl,
    string Category,
    string AutoFillUsername,
    bool HasAutoFillPassword,
    bool UsesSafePassageNativeAuthentication = false);
public sealed record OrganizationAccessibleApplication(
    Guid Id, string Name, string Description, string LaunchUrl, string Category, IReadOnlyList<string> OrganizationNames, bool IsPersonalShortcut = false);
public sealed record UserApplicationShortcutRequest(string? Name, string? Description, string? LaunchUrl);
public sealed record UserApplicationShortcutResponse(Guid Id, string Name, string Description, string LaunchUrl, DateTimeOffset CreatedAt);
    public sealed record CatalogApplication(Guid Id, string Name, string Description, string LaunchUrl, bool IsAssigned, bool AllowAccessRequests, string? RequestStatus);
    public sealed record MyAccessRequest(Guid Id, Guid ApplicationId, string ApplicationName, string Status, string Reason, DateTimeOffset RequestedAt, DateTimeOffset? ReviewedAt, string? DecisionNote);
}
