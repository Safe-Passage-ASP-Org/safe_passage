using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using SafePassage.Api.Contracts.Subscriptions;
using SafePassage.Api.Controllers;
using SafePassage.Api.Data;
using SafePassage.Api.Models;
using SafePassage.Api.Services;
using Xunit;

namespace SafePassage.Api.Tests;

public sealed class OrganizationsControllerTests
{
    [Fact]
    public async Task GetMineReturnsOnlyActiveOrganizationsAndInvitationsForCurrentUser()
    {
        await using var database = await CreateDatabaseAsync();
        var user = NewUser("member");
        var other = NewUser("other");
        var active = NewOrganization("Active");
        var invited = NewOrganization("Invited");
        var unrelated = NewOrganization("Unrelated");
        var archived = NewOrganization("Archived", active: false);
        database.Users.AddRange(user, other);
        database.Organizations.AddRange(active, invited, unrelated, archived);
        database.OrganizationMemberships.AddRange(
            Membership(active, user, OrganizationMembershipRole.Member, OrganizationMembershipStatus.Active),
            Membership(invited, user, OrganizationMembershipRole.Member, OrganizationMembershipStatus.Invited),
            Membership(unrelated, other, OrganizationMembershipRole.Owner, OrganizationMembershipStatus.Active),
            Membership(archived, user, OrganizationMembershipRole.Owner, OrganizationMembershipStatus.Active));
        await database.SaveChangesAsync();

        var controller = CreateController(database, user.Id);
        var response = await controller.GetMine(CancellationToken.None);

        var result = Assert.IsType<OkObjectResult>(response.Result);
        var organizations = Assert.IsType<List<OrganizationsController.OrganizationSummary>>(result.Value);
        Assert.Equal(new[] { active.Id, invited.Id }.OrderBy(id => id), organizations.Select(item => item.Id).OrderBy(id => id));
        Assert.Contains(organizations, item => item.Id == active.Id && item.MembershipStatus == "Active");
        Assert.Contains(organizations, item => item.Id == invited.Id && item.MembershipStatus == "Invited");
        Assert.DoesNotContain(organizations, item => item.Id == unrelated.Id || item.Id == archived.Id);
    }

    [Fact]
    public async Task GetByIdHidesAnotherOrganizationsDetailsFromNonMembers()
    {
        await using var database = await CreateDatabaseAsync();
        var member = NewUser("member");
        var outsider = NewUser("outsider");
        var organization = NewOrganization("Private org");
        database.Users.AddRange(member, outsider);
        database.Organizations.Add(organization);
        database.OrganizationMemberships.Add(Membership(organization, member, OrganizationMembershipRole.Member, OrganizationMembershipStatus.Active));
        await database.SaveChangesAsync();

        var denied = await CreateController(database, outsider.Id).GetById(organization.Id, CancellationToken.None);
        var allowed = await CreateController(database, member.Id).GetById(organization.Id, CancellationToken.None);

        Assert.IsType<NotFoundResult>(denied.Result);
        Assert.Equal(organization.Id, Assert.IsType<OrganizationsController.OrganizationSummary>(
            Assert.IsType<OkObjectResult>(allowed.Result).Value).Id);
    }

    [Fact]
    public async Task GetByIdReturnsUnauthorizedWhenValidatedUserClaimIsMissing()
    {
        await using var database = await CreateDatabaseAsync();

        var result = await CreateController(database, null).GetById(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<UnauthorizedResult>(result.Result);
    }

    [Fact]
    public async Task PlatformAdministratorCanViewButCannotMutateOrganizations()
    {
        await using var database = await CreateDatabaseAsync();
        var admin = NewUser("platform-admin", "Admin");
        var member = NewUser("member");
        var organization = NewOrganization("Read only organization");
        var invitation = NewOrganization("Pending invitation");
        database.Users.AddRange(admin, member);
        database.Organizations.AddRange(organization, invitation);
        database.OrganizationMemberships.AddRange(
            Membership(organization, admin, OrganizationMembershipRole.Owner, OrganizationMembershipStatus.Active),
            Membership(organization, member, OrganizationMembershipRole.Member, OrganizationMembershipStatus.Active),
            Membership(invitation, admin, OrganizationMembershipRole.Member, OrganizationMembershipStatus.Invited));
        await database.SaveChangesAsync();

        var controller = CreateController(database, admin.Id, role: "Admin");
        var listed = await controller.GetMine(CancellationToken.None);
        var details = await controller.GetById(organization.Id, CancellationToken.None);
        var members = await controller.GetMembers(organization.Id, CancellationToken.None);
        var create = controller.Create(
            new OrganizationsController.CreateOrganizationRequest("New", null, admin.Id), CancellationToken.None);
        var update = await controller.Update(
            organization.Id, new OrganizationsController.UpdateOrganizationRequest("Changed", null), CancellationToken.None);
        var invite = await controller.InviteMember(
            organization.Id, new OrganizationsController.InviteOrganizationMemberRequest(Guid.NewGuid()), CancellationToken.None);
        var changeRole = await controller.ChangeMemberRole(
            organization.Id,
            member.Id,
            new OrganizationsController.ChangeOrganizationMemberRoleRequest("Manager"),
            CancellationToken.None);
        var removeMember = await controller.RemoveMember(organization.Id, member.Id, CancellationToken.None);
        var acceptInvitation = await controller.AcceptInvitation(invitation.Id, CancellationToken.None);
        var leave = await controller.LeaveOrganization(organization.Id, CancellationToken.None);
        var deactivate = await controller.Deactivate(organization.Id, CancellationToken.None);

        Assert.IsType<OkObjectResult>(listed.Result);
        Assert.IsType<OkObjectResult>(details.Result);
        Assert.IsType<OkObjectResult>(members.Result);
        Assert.IsType<ForbidResult>(create.Result);
        Assert.IsType<ForbidResult>(update.Result);
        Assert.IsType<ForbidResult>(invite);
        Assert.IsType<ForbidResult>(changeRole);
        Assert.IsType<ForbidResult>(removeMember);
        Assert.IsType<ForbidResult>(acceptInvitation);
        Assert.IsType<ForbidResult>(leave);
        Assert.IsType<ForbidResult>(deactivate);
        Assert.Equal("Read only organization", (await database.Organizations.SingleAsync(item => item.Id == organization.Id)).Name);
        Assert.True((await database.Organizations.SingleAsync(item => item.Id == organization.Id)).IsActive);
        Assert.Equal(OrganizationMembershipStatus.Active,
            (await database.OrganizationMemberships.SingleAsync(item => item.UserId == member.Id)).Status);
        Assert.Equal(3, await database.OrganizationMemberships.CountAsync());
    }

    [Fact]
    public async Task FreeUserSeesAnEmptyOrganizationList()
    {
        await using var database = await CreateDatabaseAsync();
        var user = NewUser("free-user");
        database.Users.Add(user);
        await database.SaveChangesAsync();

        var result = await CreateController(database, user.Id, subscriptionIsPro: false)
            .GetMine(CancellationToken.None);

        var organizations = Assert.IsAssignableFrom<IReadOnlyList<OrganizationsController.OrganizationSummary>>(
            Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Empty(organizations);
    }

    [Fact]
    public async Task PlatformAdministratorCanViewOrganizationsButCannotChangeThem()
    {
        await using var database = await CreateDatabaseAsync();
        var admin = NewUser("platform-admin", "Admin");
        var member = NewUser("member");
        var organization = NewOrganization("Read only organization");
        var invitation = NewOrganization("Pending invitation");
        database.Users.AddRange(admin, member);
        database.Organizations.AddRange(organization, invitation);
        database.OrganizationMemberships.AddRange(
            Membership(organization, admin, OrganizationMembershipRole.Owner, OrganizationMembershipStatus.Active),
            Membership(organization, member, OrganizationMembershipRole.Member, OrganizationMembershipStatus.Active),
            Membership(invitation, admin, OrganizationMembershipRole.Member, OrganizationMembershipStatus.Invited));
        await database.SaveChangesAsync();

        var controller = CreateController(database, admin.Id, role: "Admin");
        var listed = await controller.GetMine(CancellationToken.None);
        var details = await controller.GetById(organization.Id, CancellationToken.None);
        var members = await controller.GetMembers(organization.Id, CancellationToken.None);
        var create = controller.Create(
            new OrganizationsController.CreateOrganizationRequest("New", null, admin.Id), CancellationToken.None);
        var update = await controller.Update(
            organization.Id, new OrganizationsController.UpdateOrganizationRequest("Changed", null), CancellationToken.None);
        var invite = await controller.InviteMember(
            organization.Id, new OrganizationsController.InviteOrganizationMemberRequest(Guid.NewGuid()), CancellationToken.None);
        var changeRole = await controller.ChangeMemberRole(
            organization.Id,
            member.Id,
            new OrganizationsController.ChangeOrganizationMemberRoleRequest("Manager"),
            CancellationToken.None);
        var removeMember = await controller.RemoveMember(organization.Id, member.Id, CancellationToken.None);
        var acceptInvitation = await controller.AcceptInvitation(invitation.Id, CancellationToken.None);
        var leave = await controller.LeaveOrganization(organization.Id, CancellationToken.None);
        var deactivate = await controller.Deactivate(organization.Id, CancellationToken.None);

        Assert.IsType<OkObjectResult>(listed.Result);
        Assert.IsType<OkObjectResult>(details.Result);
        Assert.IsType<OkObjectResult>(members.Result);
        Assert.IsType<ForbidResult>(create.Result);
        Assert.IsType<ForbidResult>(update.Result);
        Assert.IsType<ForbidResult>(invite);
        Assert.IsType<ForbidResult>(changeRole);
        Assert.IsType<ForbidResult>(removeMember);
        Assert.IsType<ForbidResult>(acceptInvitation);
        Assert.IsType<ForbidResult>(leave);
        Assert.IsType<ForbidResult>(deactivate);
        Assert.Equal("Read only organization", (await database.Organizations.SingleAsync(item => item.Id == organization.Id)).Name);
        Assert.True((await database.Organizations.SingleAsync(item => item.Id == organization.Id)).IsActive);
        Assert.Equal(OrganizationMembershipStatus.Active,
            (await database.OrganizationMemberships.SingleAsync(item => item.UserId == member.Id)).Status);
        Assert.Equal(3, await database.OrganizationMemberships.CountAsync());
    }

    [Fact]
    public async Task ProOwnerCanFindAndInviteFreeAccountToOrganization()
    {
        await using var database = await CreateDatabaseAsync();
        var owner = NewUser("owner");
        var freeUser = NewUser("free-user");
        var organization = NewOrganization("Pro organization");
        database.Users.AddRange(owner, freeUser);
        database.Organizations.Add(organization);
        database.OrganizationMemberships.Add(Membership(
            organization, owner, OrganizationMembershipRole.Owner, OrganizationMembershipStatus.Active));
        await database.SaveChangesAsync();

        var ownerController = CreateController(database, owner.Id, freeUserId: freeUser.Id);
        var suggestions = await ownerController.SuggestInvitees(
            organization.Id, freeUser.Username, CancellationToken.None);
        var matches = Assert.IsAssignableFrom<IReadOnlyList<OrganizationsController.OrganizationUserLookupResponse>>(
            Assert.IsType<OkObjectResult>(suggestions.Result).Value);
        Assert.Contains(matches, match => match.UserId == freeUser.Id);

        var lookup = await ownerController.LookupInvitee(
            organization.Id,
            new OrganizationsController.LookupOrganizationUserRequest(freeUser.Email),
            CancellationToken.None);
        Assert.Equal(freeUser.Id, Assert.IsType<OrganizationsController.OrganizationUserLookupResponse>(
            Assert.IsType<OkObjectResult>(lookup.Result).Value).UserId);

        var result = await ownerController.InviteMember(
            organization.Id,
            new OrganizationsController.InviteOrganizationMemberRequest(freeUser.Id),
            CancellationToken.None);

        Assert.Equal(StatusCodes.Status202Accepted, Assert.IsType<AcceptedResult>(result).StatusCode);
        var inviteeOrganizations = await CreateController(database, freeUser.Id, subscriptionIsPro: false)
            .GetMine(CancellationToken.None);
        var invitations = Assert.IsAssignableFrom<IReadOnlyList<OrganizationsController.OrganizationSummary>>(
            Assert.IsType<OkObjectResult>(inviteeOrganizations.Result).Value);
        Assert.Contains(invitations, item => item.Id == organization.Id && item.MembershipStatus == "Invited");
    }

    [Fact]
    public async Task PlatformAdminCreateEndpointIsForbidden()
    {
        await using var database = await CreateDatabaseAsync();
        var admin = NewUser("admin", "Admin");
        var owner = NewUser("owner");
        database.Users.AddRange(admin, owner);
        await database.SaveChangesAsync();

        var result = CreateController(database, admin.Id, "Admin").Create(
            new OrganizationsController.CreateOrganizationRequest(" Company ", "  Description  ", owner.Id),
            CancellationToken.None);

        Assert.IsType<ForbidResult>(result.Result);
        Assert.Empty(await database.Organizations.ToListAsync());
    }

    [Fact]
    public async Task Deactivate_RequiresOrganizationOwnerAndRejectsPlatformAdmin()
    {
        await using var database = await CreateDatabaseAsync();
        var admin = NewUser("admin", "Admin");
        var owner = NewUser("owner");
        var member = NewUser("member");
        var organization = NewOrganization("Owner organization");
        database.Users.AddRange(admin, owner, member);
        database.Organizations.Add(organization);
        database.OrganizationMemberships.Add(Membership(
            organization, owner, OrganizationMembershipRole.Owner, OrganizationMembershipStatus.Active));
        database.OrganizationMemberships.Add(Membership(
            organization, member, OrganizationMembershipRole.Member, OrganizationMembershipStatus.Active));
        await database.SaveChangesAsync();

        var adminResult = await CreateController(database, admin.Id, "Admin").Deactivate(
            organization.Id,
            CancellationToken.None);
        var memberResult = await CreateController(database, member.Id).Deactivate(
            organization.Id,
            CancellationToken.None);

        Assert.IsType<ForbidResult>(adminResult);
        Assert.IsType<ForbidResult>(memberResult);
        Assert.True((await database.Organizations.SingleAsync()).IsActive);
    }

    [Fact]
    public async Task InviteRequiresOwnerAndInviteeMustAcceptBeforeViewingOrganization()
    {
        await using var database = await CreateDatabaseAsync();
        var owner = NewUser("owner");
        var invitee = NewUser("invitee");
        var outsider = NewUser("outsider");
        var organization = NewOrganization("Team");
        database.Users.AddRange(owner, invitee, outsider);
        database.Organizations.Add(organization);
        database.OrganizationMemberships.Add(Membership(organization, owner, OrganizationMembershipRole.Owner, OrganizationMembershipStatus.Active));
        await database.SaveChangesAsync();

        var denied = await CreateController(database, outsider.Id).InviteMember(
            organization.Id, new OrganizationsController.InviteOrganizationMemberRequest(invitee.Id), CancellationToken.None);
        var invited = await CreateController(database, owner.Id).InviteMember(
            organization.Id, new OrganizationsController.InviteOrganizationMemberRequest(invitee.Id), CancellationToken.None);
        var pendingDetails = await CreateController(database, invitee.Id).GetById(organization.Id, CancellationToken.None);
        var accepted = await CreateController(database, invitee.Id).AcceptInvitation(organization.Id, CancellationToken.None);
        var visibleAfterAccept = await CreateController(database, invitee.Id).GetById(organization.Id, CancellationToken.None);

        Assert.IsType<ForbidResult>(denied);
        Assert.Equal(StatusCodes.Status202Accepted, Assert.IsType<AcceptedResult>(invited).StatusCode);
        Assert.IsType<NotFoundResult>(pendingDetails.Result);
        Assert.IsType<NoContentResult>(accepted);
        Assert.IsType<OkObjectResult>(visibleAfterAccept.Result);
        var membership = await database.OrganizationMemberships.SingleAsync(item => item.UserId == invitee.Id);
        Assert.Equal(OrganizationMembershipStatus.Active, membership.Status);
        Assert.NotNull(membership.JoinedAt);
    }

    [Fact]
    public async Task AccountLookupIsExactAndRequiresOrganizationInvitePermission()
    {
        await using var database = await CreateDatabaseAsync();
        var owner = NewUser("owner");
        var member = NewUser("member");
        var outsider = NewUser("outsider");
        var target = NewUser("alex");
        target.Email = "alex@example.test";
        var caseVariant = NewUser("Alex");
        caseVariant.Email = "casevariant@example.test";
        var inactive = NewUser("inactive");
        inactive.IsActive = false;
        var organization = NewOrganization("Team");
        database.Users.AddRange(owner, member, outsider, target, caseVariant, inactive);
        database.Organizations.Add(organization);
        database.OrganizationMemberships.AddRange(
            Membership(organization, owner, OrganizationMembershipRole.Owner, OrganizationMembershipStatus.Active),
            Membership(organization, member, OrganizationMembershipRole.Member, OrganizationMembershipStatus.Active));
        await database.SaveChangesAsync();

        var lookupByEmail = await CreateController(database, owner.Id).LookupInvitee(
            organization.Id,
            new OrganizationsController.LookupOrganizationUserRequest(" ALEX@EXAMPLE.TEST "),
            CancellationToken.None);
        var memberDenied = await CreateController(database, member.Id).LookupInvitee(
            organization.Id,
            new OrganizationsController.LookupOrganizationUserRequest("alex"),
            CancellationToken.None);
        var outsiderDenied = await CreateController(database, outsider.Id).LookupInvitee(
            organization.Id,
            new OrganizationsController.LookupOrganizationUserRequest("alex"),
            CancellationToken.None);
        var inactiveNotFound = await CreateController(database, owner.Id).LookupInvitee(
            organization.Id,
            new OrganizationsController.LookupOrganizationUserRequest("inactive"),
            CancellationToken.None);
        var ambiguous = await CreateController(database, owner.Id).LookupInvitee(
            organization.Id,
            new OrganizationsController.LookupOrganizationUserRequest("alex"),
            CancellationToken.None);

        var result = Assert.IsType<OrganizationsController.OrganizationUserLookupResponse>(
            Assert.IsType<OkObjectResult>(lookupByEmail.Result).Value);
        Assert.Equal(target.Id, result.UserId);
        Assert.IsType<ForbidResult>(memberDenied.Result);
        Assert.IsType<ForbidResult>(outsiderDenied.Result);
        Assert.IsType<NotFoundObjectResult>(inactiveNotFound.Result);
        Assert.IsType<ConflictObjectResult>(ambiguous.Result);
    }

    [Fact]
    public async Task InitialOwnerLookupRequiresAdminAndReturnsOnlyActiveExactMatch()
    {
        await using var database = await CreateDatabaseAsync();
        var admin = NewUser("admin", "Admin");
        var user = NewUser("chosen-owner");
        database.Users.AddRange(admin, user);
        await database.SaveChangesAsync();

        var denied = await CreateController(database, user.Id).LookupInitialOwner(
            new OrganizationsController.LookupOrganizationUserRequest(user.Username), CancellationToken.None);
        var lookup = await CreateController(database, admin.Id, "Admin").LookupInitialOwner(
            new OrganizationsController.LookupOrganizationUserRequest("CHOSEN-OWNER"), CancellationToken.None);

        Assert.IsType<ForbidResult>(denied.Result);
        var result = Assert.IsType<OrganizationsController.OrganizationUserLookupResponse>(
            Assert.IsType<OkObjectResult>(lookup.Result).Value);
        Assert.Equal(user.Id, result.UserId);
        Assert.Equal(user.Username, result.Username);
    }

    [Fact]
    public async Task ManagerCanInviteMembersButCannotGrantElevatedRoles()
    {
        await using var database = await CreateDatabaseAsync();
        var manager = NewUser("manager");
        var invitee = NewUser("invitee");
        var organization = NewOrganization("Team");
        database.Users.AddRange(manager, invitee);
        database.Organizations.Add(organization);
        database.OrganizationMemberships.Add(Membership(organization, manager, OrganizationMembershipRole.Manager, OrganizationMembershipStatus.Active));
        await database.SaveChangesAsync();
        var controller = CreateController(database, manager.Id);

        var allowed = await controller.InviteMember(
            organization.Id, new OrganizationsController.InviteOrganizationMemberRequest(invitee.Id), CancellationToken.None);
        var elevated = await controller.InviteMember(
            organization.Id,
            new OrganizationsController.InviteOrganizationMemberRequest(Guid.NewGuid(), "Owner"),
            CancellationToken.None);

        Assert.Equal(StatusCodes.Status202Accepted, Assert.IsType<AcceptedResult>(allowed).StatusCode);
        Assert.IsType<ForbidResult>(elevated);
        Assert.Equal(2, await database.OrganizationMemberships.CountAsync());
    }

    [Fact]
    public async Task MemberCannotUpdateOrganizationOrReadMemberDirectoryAsAnOutsider()
    {
        await using var database = await CreateDatabaseAsync();
        var member = NewUser("member");
        var outsider = NewUser("outsider");
        var organization = NewOrganization("Original");
        database.Users.AddRange(member, outsider);
        database.Organizations.Add(organization);
        database.OrganizationMemberships.Add(Membership(organization, member, OrganizationMembershipRole.Member, OrganizationMembershipStatus.Active));
        await database.SaveChangesAsync();

        var update = await CreateController(database, member.Id).Update(
            organization.Id, new OrganizationsController.UpdateOrganizationRequest("Changed", null), CancellationToken.None);
        var members = await CreateController(database, outsider.Id).GetMembers(organization.Id, CancellationToken.None);

        Assert.IsType<ForbidResult>(update.Result);
        Assert.IsType<NotFoundResult>(members.Result);
        Assert.Equal("Original", (await database.Organizations.SingleAsync()).Name);
    }

    [Fact]
    public async Task LastOwnerCannotLeaveUntilAnotherOwnerIsAssigned()
    {
        await using var database = await CreateDatabaseAsync();
        var owner = NewUser("owner");
        var nextOwner = NewUser("next-owner");
        var organization = NewOrganization("Team");
        database.Users.AddRange(owner, nextOwner);
        database.Organizations.Add(organization);
        database.OrganizationMemberships.Add(Membership(organization, owner, OrganizationMembershipRole.Owner, OrganizationMembershipStatus.Active));
        database.OrganizationMemberships.Add(Membership(organization, nextOwner, OrganizationMembershipRole.Member, OrganizationMembershipStatus.Active));
        await database.SaveChangesAsync();
        var controller = CreateController(database, owner.Id);

        var deniedLeave = await controller.LeaveOrganization(organization.Id, CancellationToken.None);
        var transfer = await controller.ChangeMemberRole(
            organization.Id,
            nextOwner.Id,
            new OrganizationsController.ChangeOrganizationMemberRoleRequest("Owner"),
            CancellationToken.None);
        var allowedLeave = await controller.LeaveOrganization(organization.Id, CancellationToken.None);

        var conflict = Assert.IsType<ConflictObjectResult>(deniedLeave);
        Assert.Equal("The last active owner cannot leave. Transfer ownership first.",
            conflict.Value!.GetType().GetProperty("message")!.GetValue(conflict.Value));
        Assert.IsType<NoContentResult>(transfer);
        Assert.IsType<NoContentResult>(allowedLeave);
        Assert.Equal(OrganizationMembershipStatus.Revoked,
            (await database.OrganizationMemberships.SingleAsync(item => item.UserId == owner.Id)).Status);
        Assert.Equal(OrganizationMembershipRole.Owner,
            (await database.OrganizationMemberships.SingleAsync(item => item.UserId == nextOwner.Id)).Role);
    }

    [Fact]
    public async Task ManagerCannotRemoveOwnerOrManagerButOwnerCanRevokeMember()
    {
        await using var database = await CreateDatabaseAsync();
        var owner = NewUser("owner");
        var manager = NewUser("manager");
        var member = NewUser("member");
        var organization = NewOrganization("Team");
        database.Users.AddRange(owner, manager, member);
        database.Organizations.Add(organization);
        database.OrganizationMemberships.AddRange(
            Membership(organization, owner, OrganizationMembershipRole.Owner, OrganizationMembershipStatus.Active),
            Membership(organization, manager, OrganizationMembershipRole.Manager, OrganizationMembershipStatus.Active),
            Membership(organization, member, OrganizationMembershipRole.Member, OrganizationMembershipStatus.Active));
        await database.SaveChangesAsync();

        var managerController = CreateController(database, manager.Id);
        var cannotRemoveOwner = await managerController.RemoveMember(organization.Id, owner.Id, CancellationToken.None);
        var cannotRemoveManager = await managerController.RemoveMember(organization.Id, manager.Id, CancellationToken.None);
        var ownerResult = await CreateController(database, owner.Id).RemoveMember(organization.Id, member.Id, CancellationToken.None);

        Assert.IsType<ForbidResult>(cannotRemoveOwner);
        Assert.IsType<ForbidResult>(cannotRemoveManager);
        Assert.IsType<NoContentResult>(ownerResult);
        Assert.Equal(OrganizationMembershipStatus.Revoked,
            (await database.OrganizationMemberships.SingleAsync(item => item.UserId == member.Id)).Status);
    }

    [Fact]
    public async Task DeleteArchivesOrganizationAndPreservesMembershipRows()
    {
        await using var database = await CreateDatabaseAsync();
        var owner = NewUser("owner");
        var organization = NewOrganization("Archive me");
        database.Users.Add(owner);
        database.Organizations.Add(organization);
        database.OrganizationMemberships.Add(Membership(organization, owner, OrganizationMembershipRole.Owner, OrganizationMembershipStatus.Active));
        await database.SaveChangesAsync();

        var result = await CreateController(database, owner.Id).Deactivate(organization.Id, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.False((await database.Organizations.SingleAsync()).IsActive);
        Assert.Single(database.OrganizationMemberships);
        Assert.IsType<NotFoundResult>((await CreateController(database, owner.Id).GetById(organization.Id, CancellationToken.None)).Result);
    }

    private static OrganizationsController CreateController(
        ApplicationDbContext database,
        Guid? userId,
        string? role = "User",
        bool subscriptionIsPro = true,
        Guid? freeUserId = null)
    {
        var claims = new List<Claim>();
        if (userId.HasValue)
            claims.Add(new Claim(ClaimTypes.NameIdentifier, userId.Value.ToString()));
        if (role is not null)
            claims.Add(new Claim(ClaimTypes.Role, role));
        return new OrganizationsController(database, new FixedSubscriptionService(subscriptionIsPro, freeUserId))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"))
                }
            }
        };
    }

    private sealed class FixedSubscriptionService(bool isPro, Guid? freeUserId = null) : ISubscriptionService
    {
        public Task<SubscriptionEntitlementsResponse> GetUserEntitlementsAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(isPro && userId != freeUserId
                ? new SubscriptionEntitlementsResponse("pro-monthly", true, null, null, 90, true)
                : new SubscriptionEntitlementsResponse("free", false, 2, 5, 7, false));

        public IReadOnlyList<SubscriptionPlanResponse> GetPlans() => throw new NotImplementedException();
        public Task<UserSubscriptionResponse> GetUserSubscriptionAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlySet<string>> GetEligibleDeviceIdsAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<Guid, UserSubscriptionResponse>> GetUserSubscriptionsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> HasActiveEntitlementAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<CreateCheckoutResponse>> CreateCheckoutAsync(Guid userId, string planCode, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<UserSubscriptionResponse>> ConfirmSubscriptionAsync(Guid userId, string subscriptionId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<bool>> AbandonPendingAsync(Guid userId, string subscriptionId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<UserSubscriptionResponse>> CancelSubscriptionAsync(Guid userId, string? reason, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<bool>> ProcessWebhookAsync(string signatureHeader, string rawBody, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<bool>> CompleteDemoCheckoutAsync(Guid userId, string sessionId, string paymentMethod, string outcome, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Guid? ValidateDemoToken(string sessionId, string? demoToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<SubscriptionHistoryItemResponse>> GetBillingHistoryAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SubscriptionResult<ResendReceiptResponse>> ResendReceiptAsync(Guid userId, string? subscriptionId = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private static User NewUser(string username, string role = "User") => new()
    {
        Id = Guid.NewGuid(),
        Username = username,
        Email = $"{username}@example.test",
        Role = role
    };

    private static Organization NewOrganization(string name, bool active = true) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        IsActive = active
    };

    private static OrganizationMembership Membership(
        Organization organization,
        User user,
        OrganizationMembershipRole role,
        OrganizationMembershipStatus status)
    {
        var now = DateTimeOffset.UtcNow;
        return new OrganizationMembership
        {
            OrganizationId = organization.Id,
            UserId = user.Id,
            Role = role,
            Status = status,
            CreatedAt = now,
            JoinedAt = status == OrganizationMembershipStatus.Active ? now : null
        };
    }

    private static async Task<ApplicationDbContext> CreateDatabaseAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .Options;
        var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();
        return database;
    }
}
