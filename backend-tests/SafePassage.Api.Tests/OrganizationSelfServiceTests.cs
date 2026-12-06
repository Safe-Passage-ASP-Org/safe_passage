using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafePassage.Api.Contracts.Subscriptions;
using SafePassage.Api.Controllers;
using SafePassage.Api.Data;
using SafePassage.Api.Models;
using SafePassage.Api.Services;
using Xunit;

namespace SafePassage.Api.Tests;

public sealed class OrganizationSelfServiceTests
{
    [Fact]
    public async Task Create_MakesCallerOwnerAndStartsWithoutApplications()
    {
        await using var dbContext = CreateDbContext();
        var user = new User { Id = Guid.NewGuid(), Username = "owner", Email = "owner@example.com" };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var controller = CreateController(dbContext, CreateSubscriptionService(true), user.Id);
        var response = await controller.Create(
            new SelfServiceOrganizationsController.CreateOrganizationRequest("Acme", "Finance team"),
            CancellationToken.None);

        var result = Assert.IsType<CreatedResult>(response.Result);
        var organization = await dbContext.Organizations
            .Include(candidate => candidate.Memberships)
            .SingleAsync();
        Assert.Equal("Acme", organization.Name);
        Assert.Equal(user.Id, organization.Memberships.Single().UserId);
        Assert.Equal(OrganizationMembershipRole.Owner, organization.Memberships.Single().Role);
        Assert.Equal(OrganizationMembershipStatus.Active, organization.Memberships.Single().Status);
        Assert.Empty(dbContext.ApplicationOrganizationAccesses);
        Assert.NotNull(result.Value);
    }

    [Fact]
    public async Task Create_FreeUserCanCreateOneOrganization()
    {
        await using var dbContext = CreateDbContext();
        var user = new User { Id = Guid.NewGuid(), Username = "free", Email = "free@example.com" };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var controller = CreateController(dbContext, CreateSubscriptionService(false), user.Id);
        var firstResponse = await controller.Create(
            new SelfServiceOrganizationsController.CreateOrganizationRequest("Acme", null),
            CancellationToken.None);
        var secondResponse = await controller.Create(
            new SelfServiceOrganizationsController.CreateOrganizationRequest("Second workspace", null),
            CancellationToken.None);

        Assert.IsType<CreatedResult>(firstResponse.Result);
        Assert.IsType<ConflictObjectResult>(secondResponse.Result);
        Assert.Single(dbContext.Organizations);
    }

    [Fact]
    public async Task Create_ProUserCanCreateUpToFiveOrganizations()
    {
        await using var dbContext = CreateDbContext();
        var user = new User { Id = Guid.NewGuid(), Username = "pro", Email = "pro@example.com" };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var controller = CreateController(dbContext, CreateSubscriptionService(true), user.Id);
        for (var index = 1; index <= 5; index++)
        {
            var response = await controller.Create(
                new SelfServiceOrganizationsController.CreateOrganizationRequest($"Workspace {index}", null),
                CancellationToken.None);
            Assert.IsType<CreatedResult>(response.Result);
        }

        var sixthResponse = await controller.Create(
            new SelfServiceOrganizationsController.CreateOrganizationRequest("Workspace 6", null),
            CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(sixthResponse.Result);
        Assert.Equal(5, await dbContext.Organizations.CountAsync());
    }

    [Fact]
    public async Task Create_RejectsPlatformAdministrators()
    {
        await using var dbContext = CreateDbContext();
        var admin = new User
        {
            Id = Guid.NewGuid(),
            Username = "admin",
            Email = "admin@example.com",
            Role = "Admin"
        };
        dbContext.Users.Add(admin);
        await dbContext.SaveChangesAsync();

        var controller = CreateController(dbContext, CreateSubscriptionService(true), admin.Id);
        var response = await controller.Create(
            new SelfServiceOrganizationsController.CreateOrganizationRequest("Acme", null),
            CancellationToken.None);

        Assert.IsType<ForbidResult>(response.Result);
        Assert.Empty(dbContext.Organizations);
    }

    [Fact]
    public async Task AddApplication_RequiresOwnerOrManagerMembership()
    {
        await using var dbContext = CreateDbContext();
        var user = new User { Id = Guid.NewGuid(), Username = "member", Email = "member@example.com" };
        var organization = new Organization { Id = Guid.NewGuid(), Name = "Acme" };
        var application = new Application { Id = Guid.NewGuid(), Name = "Company Finance", IsPublished = true };
        dbContext.AddRange(user, organization, application);
        dbContext.OrganizationMemberships.Add(new OrganizationMembership
        {
            OrganizationId = organization.Id,
            UserId = user.Id,
            Role = OrganizationMembershipRole.Member,
            Status = OrganizationMembershipStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var controller = CreateApplicationsController(dbContext, user.Id);
        var response = await controller.AddApplication(organization.Id, application.Id, CancellationToken.None);

        Assert.IsType<ForbidResult>(response);
        Assert.Empty(dbContext.ApplicationOrganizationAccesses);
    }

    [Fact]
    public async Task AddApplication_ConnectsPublishedAppToOwnerOrganization()
    {
        await using var dbContext = CreateDbContext();
        var user = new User { Id = Guid.NewGuid(), Username = "owner", Email = "owner@example.com" };
        var member = new User { Id = Guid.NewGuid(), Username = "member", Email = "member@example.com" };
        var organization = new Organization { Id = Guid.NewGuid(), Name = "Acme" };
        var application = new Application
        {
            Id = Guid.NewGuid(),
            Name = "Company Finance",
            Description = "Demo finance app",
            IsPublished = true
        };
        dbContext.AddRange(user, member, organization, application);
        dbContext.OrganizationMemberships.Add(new OrganizationMembership
        {
            OrganizationId = organization.Id,
            UserId = user.Id,
            Role = OrganizationMembershipRole.Owner,
            Status = OrganizationMembershipStatus.Active
        });
        dbContext.OrganizationMemberships.Add(new OrganizationMembership
        {
            OrganizationId = organization.Id,
            UserId = member.Id,
            Role = OrganizationMembershipRole.Member,
            Status = OrganizationMembershipStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var controller = CreateApplicationsController(dbContext, user.Id);
        var before = await controller.GetCatalog(organization.Id, CancellationToken.None);
        var beforeItems = Assert.IsAssignableFrom<IReadOnlyList<OrganizationApplicationsController.OrganizationApplicationCatalogItem>>(
            Assert.IsType<OkObjectResult>(before.Result).Value);
        Assert.False(Assert.Single(beforeItems).IsAdded);

        var addResponse = await controller.AddApplication(organization.Id, application.Id, CancellationToken.None);

        Assert.IsType<OkObjectResult>(addResponse);
        Assert.True(await dbContext.ApplicationOrganizationAccesses.AnyAsync(
            access => access.OrganizationId == organization.Id && access.ApplicationId == application.Id));
        var memberController = new UserApplicationsController(dbContext)
        {
            ControllerContext = CreateControllerContext(member.Id)
        };
        var memberApplications = await memberController.GetMine(CancellationToken.None);
        var accessibleApplications = Assert.IsAssignableFrom<IReadOnlyList<UserApplicationsController.AccessibleApplication>>(
            Assert.IsType<OkObjectResult>(memberApplications.Result).Value);
        Assert.Equal(application.Id, Assert.Single(accessibleApplications).Id);

        var organizationApplications = await memberController.GetMyOrganizationApplications(CancellationToken.None);
        var organizationAccessibleApplications = Assert.IsAssignableFrom<IReadOnlyList<UserApplicationsController.OrganizationAccessibleApplication>>(
            Assert.IsType<OkObjectResult>(organizationApplications.Result).Value);
        var assignedApplication = Assert.Single(organizationAccessibleApplications);
        Assert.Equal(application.Id, assignedApplication.Id);
        Assert.Equal(organization.Name, Assert.Single(assignedApplication.OrganizationNames));

        var after = await controller.GetCatalog(organization.Id, CancellationToken.None);
        var afterItems = Assert.IsAssignableFrom<IReadOnlyList<OrganizationApplicationsController.OrganizationApplicationCatalogItem>>(
            Assert.IsType<OkObjectResult>(after.Result).Value);
        Assert.True(Assert.Single(afterItems).IsAdded);
    }

    private static SelfServiceOrganizationsController CreateController(
        ApplicationDbContext dbContext,
        ISubscriptionService subscriptionService,
        Guid userId) =>
        new(dbContext, subscriptionService)
        {
            ControllerContext = CreateControllerContext(userId)
        };

    private static OrganizationApplicationsController CreateApplicationsController(
        ApplicationDbContext dbContext,
        Guid userId) =>
        new(dbContext)
        {
            ControllerContext = CreateControllerContext(userId)
        };

    private static ControllerContext CreateControllerContext(Guid userId) =>
        new()
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, userId.ToString())],
                    "test"))
            }
        };

    private static ISubscriptionService CreateSubscriptionService(bool hasEntitlement)
    {
        var service = DispatchProxy.Create<ISubscriptionService, SubscriptionServiceProxy>();
        ((SubscriptionServiceProxy)(object)service).HasEntitlement = hasEntitlement;
        return service;
    }

    private static ApplicationDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    public class SubscriptionServiceProxy : DispatchProxy
    {
        public bool HasEntitlement { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(ISubscriptionService.GetUserEntitlementsAsync))
                return Task.FromResult(new SubscriptionEntitlementsResponse(
                    HasEntitlement ? "pro-monthly" : "free",
                    HasEntitlement,
                    HasEntitlement ? null : 2,
                    HasEntitlement ? null : 5,
                    HasEntitlement ? 90 : 7,
                    HasEntitlement));

            throw new NotSupportedException($"Unexpected subscription call: {targetMethod?.Name}");
        }
    }
}
