using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafePassage.Api.Contracts.Subscriptions;
using SafePassage.Api.Data;
using SafePassage.Api.Models;
using SafePassage.Api.Services;

namespace SafePassage.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/organizations")]
public sealed class OrganizationsController(
    ApplicationDbContext dbContext,
    ISubscriptionService subscriptionService) : ControllerBase
{
    private const string AdminRoles = "Admin,Administrator,Super Admin";
    private const string ProRequiredDetail = "Organization access and membership management require an active Pro subscription.";

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<OrganizationSummary>>> GetMine(CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();
        if (!await HasOrganizationAccessAsync(userId, cancellationToken))
            return ProRequired();

        var isAdmin = IsPlatformAdmin();
        var organizations = await dbContext.Organizations.AsNoTracking()
            .Where(organization => isAdmin
                || (organization.IsActive && dbContext.OrganizationMemberships.Any(membership =>
                    membership.OrganizationId == organization.Id
                    && membership.UserId == userId
                    && (membership.Status == OrganizationMembershipStatus.Active
                        || membership.Status == OrganizationMembershipStatus.Invited))))
            .OrderBy(organization => organization.Name)
            .Select(organization => new
            {
                organization.Id,
                organization.Name,
                organization.Description,
                organization.CreatedAt,
                organization.IsActive,
                ActiveMemberCount = organization.Memberships.Count(membership =>
                    membership.Status == OrganizationMembershipStatus.Active)
            })
            .ToListAsync(cancellationToken);

        var organizationIds = organizations.Select(organization => organization.Id).ToList();
        var memberships = await dbContext.OrganizationMemberships.AsNoTracking()
            .Where(membership => membership.UserId == userId && organizationIds.Contains(membership.OrganizationId))
            .ToDictionaryAsync(membership => membership.OrganizationId, cancellationToken);

        return Ok(organizations.Select(organization =>
        {
            memberships.TryGetValue(organization.Id, out var membership);
            return new OrganizationSummary(
                organization.Id,
                organization.Name,
                organization.Description,
                organization.CreatedAt,
                organization.IsActive,
                organization.ActiveMemberCount,
                membership?.Role.ToString(),
                membership?.Status.ToString());
        }).ToList());
    }

    [HttpGet("{organizationId:guid}")]
    public async Task<ActionResult<OrganizationSummary>> GetById(Guid organizationId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();
        if (!await HasOrganizationAccessAsync(userId, cancellationToken))
            return ProRequired();

        var organization = await GetOrganizationSummaryAsync(organizationId, userId, cancellationToken);
        return organization is null ? NotFound() : Ok(organization);
    }

    [HttpGet("{organizationId:guid}/members")]
    public async Task<ActionResult<IReadOnlyList<OrganizationMemberResponse>>> GetMembers(
        Guid organizationId,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();
        if (!await HasOrganizationAccessAsync(userId, cancellationToken))
            return ProRequired();

        var organization = await dbContext.Organizations.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == organizationId, cancellationToken);
        if (organization is null || (!organization.IsActive && !IsPlatformAdmin()))
            return NotFound();

        var isAdmin = IsPlatformAdmin();
        var callerMembership = isAdmin
            ? null
            : await FindActiveMembershipAsync(organizationId, userId, cancellationToken);
        if (!isAdmin && callerMembership is null)
            return NotFound();

        var canSeeInvitations = isAdmin
            || callerMembership!.Role is OrganizationMembershipRole.Owner or OrganizationMembershipRole.Manager;
        var memberships = await dbContext.OrganizationMemberships.AsNoTracking()
            .Where(membership => membership.OrganizationId == organizationId
                && (membership.Status == OrganizationMembershipStatus.Active
                    || (canSeeInvitations && membership.Status == OrganizationMembershipStatus.Invited)))
            .OrderBy(membership => membership.User.Username)
            .Select(membership => new OrganizationMemberResponse(
                membership.UserId,
                membership.User.Username,
                membership.User.FullName,
                membership.Role.ToString(),
                membership.Status.ToString(),
                membership.CreatedAt,
                membership.JoinedAt))
            .ToListAsync(cancellationToken);

        return Ok(memberships);
    }

    [HttpPost("user-lookup")]
    [Authorize(Roles = AdminRoles)]
    public async Task<ActionResult<OrganizationUserLookupResponse>> LookupInitialOwner(
        [FromBody] LookupOrganizationUserRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out _))
            return Unauthorized();
        if (!IsPlatformAdmin())
            return Forbid();
        if (!TryNormalizeUserIdentifier(request.Identifier, out var identifier))
            return BadRequest(new { message = "Enter a username or email address." });

        var (user, ambiguous) = await FindUserByIdentifierAsync(identifier, cancellationToken);
        if (ambiguous)
            return Conflict(new { message = "That value matches multiple active accounts. Use a unique email address." });
        if (user is null)
            return NotFound(new { message = "No active account matched that username or email address." });
        if (!await HasOrganizationEntitlementAsync(user.UserId, cancellationToken))
            return ProRequired("The initial owner must have an active Pro subscription.");
        return Ok(user);
    }

    [HttpGet("user-suggestions")]
    [Authorize(Roles = AdminRoles)]
    public async Task<ActionResult<IReadOnlyList<OrganizationUserLookupResponse>>> SuggestInitialOwners(
        [FromQuery] string? query,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out _))
            return Unauthorized();
        if (!IsPlatformAdmin())
            return Forbid();
        if (!TryNormalizeSuggestionQuery(query, out var normalizedQuery))
            return Ok(Array.Empty<OrganizationUserLookupResponse>());

        var suggestions = await FindUserSuggestionsAsync(normalizedQuery, excludePlatformAdmins: false, cancellationToken);
        var eligible = new List<OrganizationUserLookupResponse>(suggestions.Count);
        foreach (var suggestion in suggestions)
        {
            if (await HasOrganizationEntitlementAsync(suggestion.UserId, cancellationToken))
                eligible.Add(suggestion);
            if (eligible.Count == 8) break;
        }
        return Ok(eligible);
    }

    [HttpPost("{organizationId:guid}/user-lookup")]
    public async Task<ActionResult<OrganizationUserLookupResponse>> LookupInvitee(
        Guid organizationId,
        [FromBody] LookupOrganizationUserRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var actorId))
            return Unauthorized();
        if (!await HasOrganizationAccessAsync(actorId, cancellationToken))
            return ProRequired();
        if (!TryNormalizeUserIdentifier(request.Identifier, out var identifier))
            return BadRequest(new { message = "Enter a username or email address." });

        if (await GetActiveOrganizationAsync(organizationId, cancellationToken) is null)
            return NotFound();

        var membership = await FindActiveMembershipAsync(organizationId, actorId, cancellationToken);
        var isAdmin = IsPlatformAdmin();
        if (!isAdmin && membership?.Role is not (OrganizationMembershipRole.Owner or OrganizationMembershipRole.Manager))
            return Forbid();

        var (user, ambiguous) = await FindUserByIdentifierAsync(identifier, cancellationToken, excludePlatformAdmins: true);
        if (ambiguous)
            return Conflict(new { message = "That value matches multiple active accounts. Use a unique email address." });
        if (user is null)
            return NotFound(new { message = "No active account matched that username or email address." });
        if (!await HasOrganizationEntitlementAsync(user.UserId, cancellationToken))
            return ProRequired("Organization members must have an active Pro subscription.");
        return Ok(user);
    }

    [HttpGet("{organizationId:guid}/user-suggestions")]
    public async Task<ActionResult<IReadOnlyList<OrganizationUserLookupResponse>>> SuggestInvitees(
        Guid organizationId,
        [FromQuery] string? query,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var actorId))
            return Unauthorized();
        if (!await HasOrganizationAccessAsync(actorId, cancellationToken))
            return ProRequired();
        if (await GetActiveOrganizationAsync(organizationId, cancellationToken) is null)
            return NotFound();

        var membership = await FindActiveMembershipAsync(organizationId, actorId, cancellationToken);
        if (!IsPlatformAdmin()
            && membership?.Role is not (OrganizationMembershipRole.Owner or OrganizationMembershipRole.Manager))
            return Forbid();
        if (!TryNormalizeSuggestionQuery(query, out var normalizedQuery))
            return Ok(Array.Empty<OrganizationUserLookupResponse>());

        var suggestions = await FindUserSuggestionsAsync(
            normalizedQuery,
            excludePlatformAdmins: true,
            cancellationToken,
            organizationId);
        var eligible = new List<OrganizationUserLookupResponse>(suggestions.Count);
        foreach (var suggestion in suggestions)
        {
            if (await HasOrganizationEntitlementAsync(suggestion.UserId, cancellationToken))
                eligible.Add(suggestion);
            if (eligible.Count == 8) break;
        }
        return Ok(eligible);
    }

    [HttpPost]
    [Authorize(Roles = AdminRoles)]
    public async Task<ActionResult<OrganizationSummary>> Create(
        [FromBody] CreateOrganizationRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var adminId))
            return Unauthorized();
        if (!IsPlatformAdmin())
            return Forbid();
        if (!TryValidateOrganization(request.Name, request.Description, out var validationError))
            return BadRequest(new { message = validationError });
        if (request.OwnerUserId == Guid.Empty)
            return BadRequest(new { message = "Choose an active user to own the organization." });

        var initialOwner = await dbContext.Users.AsNoTracking()
            .SingleOrDefaultAsync(user => user.Id == request.OwnerUserId && user.IsActive, cancellationToken);
        if (initialOwner is null)
            return BadRequest(new { message = "The selected organization owner does not exist or is inactive." });
        if (!await HasOrganizationEntitlementAsync(initialOwner.Id, cancellationToken))
            return ProRequired("The initial owner must have an active Pro subscription.");

        var now = DateTimeOffset.UtcNow;
        var name = request.Name!.Trim();
        var organization = new Organization
        {
            Id = Guid.NewGuid(),
            Name = name,
            Description = NormalizeDescription(request.Description),
            CreatedAt = now,
            IsActive = true
        };
        organization.Memberships.Add(new OrganizationMembership
        {
            OrganizationId = organization.Id,
            UserId = initialOwner.Id,
            Role = OrganizationMembershipRole.Owner,
            Status = OrganizationMembershipStatus.Active,
            CreatedAt = now,
            JoinedAt = now
        });

        dbContext.Organizations.Add(organization);
        dbContext.ActivityLogs.Add(new ActivityLog
        {
            Id = Guid.NewGuid(),
            Timestamp = now,
            UserId = adminId,
            TargetUserId = initialOwner.Id,
            Action = "Organization Owner Assigned",
            Resource = organization.Name,
            Status = ActivityLogStatus.Success
        });
        await dbContext.SaveChangesAsync(cancellationToken);

        var response = new OrganizationSummary(
            organization.Id,
            organization.Name,
            organization.Description,
            organization.CreatedAt,
            organization.IsActive,
            1,
            initialOwner.Id == adminId ? OrganizationMembershipRole.Owner.ToString() : null,
            initialOwner.Id == adminId ? OrganizationMembershipStatus.Active.ToString() : null);
        return CreatedAtAction(nameof(GetById), new { organizationId = organization.Id }, response);
    }

    [HttpPut("{organizationId:guid}")]
    public async Task<ActionResult<OrganizationSummary>> Update(
        Guid organizationId,
        [FromBody] UpdateOrganizationRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();
        if (!await HasOrganizationAccessAsync(userId, cancellationToken))
            return ProRequired();
        if (!TryValidateOrganization(request.Name, request.Description, out var validationError))
            return BadRequest(new { message = validationError });

        var organization = await dbContext.Organizations
            .SingleOrDefaultAsync(candidate => candidate.Id == organizationId && candidate.IsActive, cancellationToken);
        if (organization is null)
            return NotFound();
        if (!await IsAdminOrOwnerAsync(organizationId, userId, cancellationToken))
            return Forbid();

        var nameChanged = !string.Equals(organization.Name, request.Name!.Trim(), StringComparison.Ordinal);
        var description = NormalizeDescription(request.Description);
        var descriptionChanged = !string.Equals(organization.Description, description, StringComparison.Ordinal);
        if (nameChanged || descriptionChanged)
            await NotifyActiveOrganizationMembersAsync(
                organizationId,
                userId,
                "Organization Updated",
                $"{organization.Name} was updated by an organization administrator.",
                cancellationToken,
                excludeUserId: userId);

        organization.Name = request.Name!.Trim();
        organization.Description = description;
        await dbContext.SaveChangesAsync(cancellationToken);

        var activeMemberCount = await dbContext.OrganizationMemberships.CountAsync(membership =>
            membership.OrganizationId == organizationId
            && membership.Status == OrganizationMembershipStatus.Active, cancellationToken);
        var callerMembership = await FindActiveMembershipAsync(organizationId, userId, cancellationToken);
        return Ok(new OrganizationSummary(
            organization.Id,
            organization.Name,
            organization.Description,
            organization.CreatedAt,
            organization.IsActive,
            activeMemberCount,
            callerMembership?.Role.ToString(),
            callerMembership?.Status.ToString()));
    }

    [HttpPost("{organizationId:guid}/invitations")]
    public async Task<IActionResult> InviteMember(
        Guid organizationId,
        [FromBody] InviteOrganizationMemberRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var actorId))
            return Unauthorized();
        if (!await HasOrganizationAccessAsync(actorId, cancellationToken))
            return ProRequired();
        if (!Enum.TryParse<OrganizationMembershipRole>(request.Role, true, out var role))
            return BadRequest(new { message = "Role must be Owner, Manager, or Member." });
        if (request.UserId == Guid.Empty)
            return BadRequest(new { message = "Choose a user to invite." });

        var organization = await GetActiveOrganizationAsync(organizationId, cancellationToken);
        if (organization is null)
            return NotFound();
        var actorMembership = await FindActiveMembershipAsync(organizationId, actorId, cancellationToken);
        var isAdmin = IsPlatformAdmin();
        if (!isAdmin && actorMembership?.Role is not (OrganizationMembershipRole.Owner or OrganizationMembershipRole.Manager))
            return Forbid();
        if (!isAdmin && actorMembership!.Role == OrganizationMembershipRole.Manager
            && role != OrganizationMembershipRole.Member)
            return Forbid();

        var userExists = await dbContext.Users.AnyAsync(user => user.Id == request.UserId && user.IsActive, cancellationToken);
        if (!userExists)
            return NotFound(new { message = "The selected active user could not be found." });
        if (!await HasOrganizationEntitlementAsync(request.UserId, cancellationToken))
            return ProRequired("Organization members must have an active Pro subscription.");

        var membership = await dbContext.OrganizationMemberships
            .SingleOrDefaultAsync(candidate => candidate.OrganizationId == organizationId
                && candidate.UserId == request.UserId, cancellationToken);
        if (membership?.Status is OrganizationMembershipStatus.Active or OrganizationMembershipStatus.Invited)
            return Conflict(new { message = "That user is already a member or has a pending invitation." });

        var now = DateTimeOffset.UtcNow;
        if (membership is null)
        {
            membership = new OrganizationMembership
            {
                OrganizationId = organizationId,
                UserId = request.UserId,
                Role = role,
                Status = OrganizationMembershipStatus.Invited,
                CreatedAt = now
            };
            dbContext.OrganizationMemberships.Add(membership);
        }
        else
        {
            membership.Role = role;
            membership.Status = OrganizationMembershipStatus.Invited;
            membership.CreatedAt = now;
            membership.JoinedAt = null;
        }

        QueueOrganizationNotification(
            actorId,
            request.UserId,
            "Organization Invitation Received",
            $"You were invited to join {organization.Name} as a {role}.");
        await dbContext.SaveChangesAsync(cancellationToken);
        return Accepted(new InvitationResponse(organizationId, request.UserId, role.ToString(), "Invited"));
    }

    [HttpPost("{organizationId:guid}/invitations/accept")]
    public Task<IActionResult> AcceptInvitation(Guid organizationId, CancellationToken cancellationToken) =>
        RespondToInvitationAsync(organizationId, accept: true, cancellationToken);

    [HttpPost("{organizationId:guid}/invitations/decline")]
    public Task<IActionResult> DeclineInvitation(Guid organizationId, CancellationToken cancellationToken) =>
        RespondToInvitationAsync(organizationId, accept: false, cancellationToken);

    [HttpPut("{organizationId:guid}/members/{memberUserId:guid}/role")]
    public async Task<IActionResult> ChangeMemberRole(
        Guid organizationId,
        Guid memberUserId,
        [FromBody] ChangeOrganizationMemberRoleRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var actorId))
            return Unauthorized();
        if (!await HasOrganizationAccessAsync(actorId, cancellationToken))
            return ProRequired();
        if (!Enum.TryParse<OrganizationMembershipRole>(request.Role, true, out var role))
            return BadRequest(new { message = "Role must be Owner, Manager, or Member." });

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        var organization = await GetActiveOrganizationAsync(organizationId, cancellationToken);
        if (organization is null)
            return NotFound();
        if (!await IsAdminOrOwnerAsync(organizationId, actorId, cancellationToken))
            return Forbid();

        var membership = await dbContext.OrganizationMemberships
            .SingleOrDefaultAsync(candidate => candidate.OrganizationId == organizationId
                && candidate.UserId == memberUserId
                && candidate.Status == OrganizationMembershipStatus.Active, cancellationToken);
        if (membership is null)
            return NotFound(new { message = "The active organization member could not be found." });

        if (membership.Role == OrganizationMembershipRole.Owner && role != OrganizationMembershipRole.Owner)
        {
            var activeOwnerCount = await CountActiveOwnersAsync(organizationId, cancellationToken);
            if (activeOwnerCount <= 1)
                return Conflict(new { message = "The organization must have at least one active owner." });
        }

        var previousRole = membership.Role;
        membership.Role = role;
        if (previousRole != role)
        {
            QueueOrganizationNotification(
                actorId,
                memberUserId,
                "Organization Role Updated",
                $"Your role in {organization.Name} was changed from {previousRole} to {role}.");
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return NoContent();
    }

    [HttpDelete("{organizationId:guid}/members/{memberUserId:guid}")]
    public async Task<IActionResult> RemoveMember(
        Guid organizationId,
        Guid memberUserId,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var actorId))
            return Unauthorized();
        if (!await HasOrganizationAccessAsync(actorId, cancellationToken))
            return ProRequired();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        if (await GetActiveOrganizationAsync(organizationId, cancellationToken) is null)
            return NotFound();

        var actorMembership = await FindActiveMembershipAsync(organizationId, actorId, cancellationToken);
        var isAdmin = IsPlatformAdmin();
        if (!isAdmin && actorMembership?.Role is not (OrganizationMembershipRole.Owner or OrganizationMembershipRole.Manager))
            return Forbid();

        var membership = await dbContext.OrganizationMemberships
            .SingleOrDefaultAsync(candidate => candidate.OrganizationId == organizationId
                && candidate.UserId == memberUserId
                && candidate.Status != OrganizationMembershipStatus.Revoked, cancellationToken);
        if (membership is null)
            return NotFound(new { message = "The organization membership could not be found." });
        if (!isAdmin && actorMembership!.Role == OrganizationMembershipRole.Manager
            && membership.Role != OrganizationMembershipRole.Member)
            return Forbid();

        if (membership.Status == OrganizationMembershipStatus.Active
            && membership.Role == OrganizationMembershipRole.Owner
            && await CountActiveOwnersAsync(organizationId, cancellationToken) <= 1)
            return Conflict(new { message = "The last active owner cannot be removed. Transfer ownership first." });

        var organization = await GetActiveOrganizationAsync(organizationId, cancellationToken);
        membership.Status = OrganizationMembershipStatus.Revoked;
        QueueOrganizationNotification(
            actorId,
            memberUserId,
            "Organization Membership Removed",
            $"Your membership in {organization?.Name ?? "the organization"} was removed.");
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return NoContent();
    }

    [HttpPost("{organizationId:guid}/leave")]
    public async Task<IActionResult> LeaveOrganization(Guid organizationId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();
        if (!await HasOrganizationAccessAsync(userId, cancellationToken))
            return ProRequired();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        if (await GetActiveOrganizationAsync(organizationId, cancellationToken) is null)
            return NotFound();

        var membership = await FindActiveMembershipAsync(organizationId, userId, cancellationToken);
        if (membership is null)
            return NotFound(new { message = "You are not an active member of this organization." });
        if (membership.Role == OrganizationMembershipRole.Owner
            && await CountActiveOwnersAsync(organizationId, cancellationToken) <= 1)
            return Conflict(new { message = "The last active owner cannot leave. Transfer ownership first." });

        var organization = await GetActiveOrganizationAsync(organizationId, cancellationToken);
        await NotifyActiveOrganizationMembersAsync(
            organizationId,
            userId,
            "Organization Member Left",
            $"A member left {organization?.Name ?? "the organization"}.",
            cancellationToken,
            excludeUserId: userId);
        membership.Status = OrganizationMembershipStatus.Revoked;
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return NoContent();
    }

    [HttpDelete("{organizationId:guid}")]
    public async Task<IActionResult> Deactivate(Guid organizationId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();
        if (!await HasOrganizationAccessAsync(userId, cancellationToken))
            return ProRequired();
        var organization = await GetActiveOrganizationAsync(organizationId, cancellationToken);
        if (organization is null)
            return NotFound();
        if (!await IsAdminOrOwnerAsync(organizationId, userId, cancellationToken))
            return Forbid();

        await NotifyActiveOrganizationMembersAsync(
            organizationId,
            userId,
            "Organization Deactivated",
            $"{organization.Name} was deactivated. Its members no longer have access to the organization.",
            cancellationToken,
            excludeUserId: userId);
        organization.IsActive = false;
        await dbContext.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private async Task<IActionResult> RespondToInvitationAsync(
        Guid organizationId,
        bool accept,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();
        if (!await HasOrganizationAccessAsync(userId, cancellationToken))
            return ProRequired();
        if (await GetActiveOrganizationAsync(organizationId, cancellationToken) is null)
            return NotFound();

        var membership = await dbContext.OrganizationMemberships
            .SingleOrDefaultAsync(candidate => candidate.OrganizationId == organizationId
                && candidate.UserId == userId
                && candidate.Status == OrganizationMembershipStatus.Invited, cancellationToken);
        if (membership is null)
            return NotFound(new { message = "No pending invitation was found for your account." });

        if (accept)
        {
            var organization = await GetActiveOrganizationAsync(organizationId, cancellationToken);
            var joiningUser = await dbContext.Users.AsNoTracking()
                .Where(user => user.Id == userId)
                .Select(user => user.FullName ?? user.Username)
                .SingleAsync(cancellationToken);
            await NotifyActiveOrganizationMembersAsync(
                organizationId,
                userId,
                "Organization Member Joined",
                $"{joiningUser} joined {organization?.Name ?? "the organization"}.",
                cancellationToken,
                excludeUserId: userId);
        }

        membership.Status = accept
            ? OrganizationMembershipStatus.Active
            : OrganizationMembershipStatus.Revoked;
        membership.JoinedAt = accept ? DateTimeOffset.UtcNow : null;
        await dbContext.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private async Task<OrganizationSummary?> GetOrganizationSummaryAsync(
        Guid organizationId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var organization = await dbContext.Organizations.AsNoTracking()
            .Where(candidate => candidate.Id == organizationId)
            .Select(candidate => new
            {
                candidate.Id,
                candidate.Name,
                candidate.Description,
                candidate.CreatedAt,
                candidate.IsActive,
                ActiveMemberCount = candidate.Memberships.Count(membership =>
                    membership.Status == OrganizationMembershipStatus.Active)
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (organization is null || (!organization.IsActive && !IsPlatformAdmin()))
            return null;

        var membership = await dbContext.OrganizationMemberships.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.OrganizationId == organizationId
                && candidate.UserId == userId, cancellationToken);
        if (!IsPlatformAdmin()
            && (membership?.Status != OrganizationMembershipStatus.Active || !organization.IsActive))
            return null;

        return new OrganizationSummary(
            organization.Id,
            organization.Name,
            organization.Description,
            organization.CreatedAt,
            organization.IsActive,
            organization.ActiveMemberCount,
            membership?.Role.ToString(),
            membership?.Status.ToString());
    }

    private Task<Organization?> GetActiveOrganizationAsync(Guid organizationId, CancellationToken cancellationToken) =>
        dbContext.Organizations.SingleOrDefaultAsync(
            organization => organization.Id == organizationId && organization.IsActive,
            cancellationToken);

    private async Task<(OrganizationUserLookupResponse? User, bool Ambiguous)> FindUserByIdentifierAsync(
        string identifier,
        CancellationToken cancellationToken,
        bool excludePlatformAdmins = false)
    {
        var usernameMatches = await dbContext.Users.AsNoTracking()
            .Where(user => user.IsActive
                && (!excludePlatformAdmins
                    || (user.Role.ToUpper() != "ADMIN"
                        && user.Role.ToUpper() != "ADMINISTRATOR"
                        && user.Role.ToUpper() != "SUPER ADMIN"))
                && user.Username.ToLower() == identifier)
            .Select(user => new OrganizationUserLookupResponse(user.Id, user.Username, user.Email, user.FullName))
            .Take(2)
            .ToListAsync(cancellationToken);
        if (usernameMatches.Count == 1)
            return (usernameMatches[0], false);
        if (usernameMatches.Count > 1)
            return (null, true);

        var emailMatches = await dbContext.Users.AsNoTracking()
            .Where(user => user.IsActive
                && (!excludePlatformAdmins
                    || (user.Role.ToUpper() != "ADMIN"
                        && user.Role.ToUpper() != "ADMINISTRATOR"
                        && user.Role.ToUpper() != "SUPER ADMIN"))
                && user.Email.ToLower() == identifier)
            .Select(user => new OrganizationUserLookupResponse(user.Id, user.Username, user.Email, user.FullName))
            .Take(2)
            .ToListAsync(cancellationToken);
        return emailMatches.Count switch
        {
            1 => (emailMatches[0], false),
            > 1 => (null, true),
            _ => (null, false)
        };
    }

    private async Task<List<OrganizationUserLookupResponse>> FindUserSuggestionsAsync(
        string query,
        bool excludePlatformAdmins,
        CancellationToken cancellationToken,
        Guid? organizationId = null)
    {
        var users = await dbContext.Users.AsNoTracking()
            .Where(user => user.IsActive
                && (!excludePlatformAdmins
                    || (user.Role.ToUpper() != "ADMIN"
                        && user.Role.ToUpper() != "ADMINISTRATOR"
                        && user.Role.ToUpper() != "SUPER ADMIN"))
                && (!organizationId.HasValue || !dbContext.OrganizationMemberships.Any(membership =>
                    membership.OrganizationId == organizationId.Value
                    && membership.UserId == user.Id
                    && (membership.Status == OrganizationMembershipStatus.Active
                        || membership.Status == OrganizationMembershipStatus.Invited)))
                && (user.Username.ToLower().StartsWith(query)
                    || user.Email.ToLower().StartsWith(query)))
            .OrderBy(user => user.Username)
            .Select(user => new OrganizationUserLookupResponse(user.Id, user.Username, user.Email, user.FullName))
            .Take(30)
            .ToListAsync(cancellationToken);

        return users;
    }

    private static bool TryNormalizeSuggestionQuery(string? value, out string query)
    {
        query = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return query.Length is >= 2 and <= 320;
    }

    private static bool TryNormalizeUserIdentifier(string? value, out string identifier)
    {
        identifier = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return identifier.Length is > 0 and <= 320;
    }

    private Task<OrganizationMembership?> FindActiveMembershipAsync(
        Guid organizationId,
        Guid userId,
        CancellationToken cancellationToken) =>
        dbContext.OrganizationMemberships.SingleOrDefaultAsync(membership =>
            membership.OrganizationId == organizationId
            && membership.UserId == userId
            && membership.Status == OrganizationMembershipStatus.Active,
            cancellationToken);

    private async Task<bool> IsAdminOrOwnerAsync(
        Guid organizationId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (IsPlatformAdmin())
            return true;
        var membership = await FindActiveMembershipAsync(organizationId, userId, cancellationToken);
        return membership?.Role == OrganizationMembershipRole.Owner;
    }

    private Task<int> CountActiveOwnersAsync(Guid organizationId, CancellationToken cancellationToken) =>
        dbContext.OrganizationMemberships.CountAsync(membership =>
            membership.OrganizationId == organizationId
            && membership.Role == OrganizationMembershipRole.Owner
            && membership.Status == OrganizationMembershipStatus.Active,
            cancellationToken);

    private void QueueOrganizationNotification(Guid actorUserId, Guid recipientUserId, string action, string message)
    {
        dbContext.ActivityLogs.Add(new ActivityLog
        {
            Id = Guid.NewGuid(),
            Timestamp = DateTimeOffset.UtcNow,
            UserId = actorUserId,
            TargetUserId = recipientUserId,
            Action = action,
            Resource = message,
            Status = ActivityLogStatus.Success
        });
    }

    private async Task NotifyActiveOrganizationMembersAsync(
        Guid organizationId,
        Guid actorUserId,
        string action,
        string message,
        CancellationToken cancellationToken,
        Guid? excludeUserId = null)
    {
        var memberIds = await dbContext.OrganizationMemberships.AsNoTracking()
            .Where(membership => membership.OrganizationId == organizationId
                && membership.Status == OrganizationMembershipStatus.Active
                && (!excludeUserId.HasValue || membership.UserId != excludeUserId.Value))
            .Select(membership => membership.UserId)
            .ToListAsync(cancellationToken);

        foreach (var memberId in memberIds.Distinct())
            QueueOrganizationNotification(actorUserId, memberId, action, message);
    }

    private bool TryGetUserId(out Guid userId)
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(claim, out userId);
    }

    private bool IsPlatformAdmin() =>
        User.IsInRole("Admin") || User.IsInRole("Administrator") || User.IsInRole("Super Admin");

    private async Task<bool> HasOrganizationAccessAsync(Guid userId, CancellationToken cancellationToken) =>
        IsPlatformAdmin() || await HasOrganizationEntitlementAsync(userId, cancellationToken);

    private async Task<bool> HasOrganizationEntitlementAsync(Guid userId, CancellationToken cancellationToken)
    {
        var role = await dbContext.Users.AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => user.Role)
            .SingleOrDefaultAsync(cancellationToken);
        if (IsPlatformAdminRole(role))
            return true;

        var entitlements = await subscriptionService.GetUserEntitlementsAsync(userId, cancellationToken);
        return entitlements.IsPro;
    }

    private ObjectResult ProRequired(string? detail = null) => Problem(
        statusCode: StatusCodes.Status403Forbidden,
        title: "Pro plan required",
        detail: detail ?? ProRequiredDetail);

    private static bool IsPlatformAdminRole(string? role) =>
        string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "Administrator", StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, "Super Admin", StringComparison.OrdinalIgnoreCase);

    private static bool TryValidateOrganization(string? name, string? description, out string error)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            error = "Organization name is required.";
            return false;
        }
        if (name.Trim().Length > 120)
        {
            error = "Organization name must be 120 characters or fewer.";
            return false;
        }
        if (description?.Length > 1000)
        {
            error = "Organization description must be 1,000 characters or fewer.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    public sealed record CreateOrganizationRequest(
        [Required, StringLength(120, MinimumLength = 1)] string? Name,
        [StringLength(1000)] string? Description,
        [Required] Guid OwnerUserId);

    public sealed record UpdateOrganizationRequest(
        [Required, StringLength(120, MinimumLength = 1)] string? Name,
        [StringLength(1000)] string? Description);

    public sealed record InviteOrganizationMemberRequest(
        [Required] Guid UserId,
        [StringLength(32)] string? Role = "Member");

    public sealed record ChangeOrganizationMemberRoleRequest([Required, StringLength(32)] string? Role);
    public sealed record LookupOrganizationUserRequest([Required, StringLength(320)] string? Identifier);
    public sealed record OrganizationUserLookupResponse(Guid UserId, string Username, string Email, string? FullName);
    public sealed record OrganizationSummary(
        Guid Id,
        string Name,
        string? Description,
        DateTimeOffset CreatedAt,
        bool IsActive,
        int ActiveMemberCount,
        string? MembershipRole,
        string? MembershipStatus);
    public sealed record OrganizationMemberResponse(
        Guid UserId,
        string Username,
        string? FullName,
        string Role,
        string Status,
        DateTimeOffset CreatedAt,
        DateTimeOffset? JoinedAt);
    public sealed record InvitationResponse(Guid OrganizationId, Guid UserId, string Role, string Status);
}
