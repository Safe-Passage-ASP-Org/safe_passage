using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using SafePassage.Api.Controllers;
using SafePassage.Api.Data;
using SafePassage.Api.Models;
using Xunit;

namespace SafePassage.Api.Tests;

public sealed class ApplicationsControllerTests
{
    [Fact]
    public async Task GetAll_ExcludesDemoAndSafePassageApplicationsAndKeepsCustomerApplications()
    {
        await using var dbContext = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
        var registeredApplication = new Application { Id = Guid.NewGuid(), Name = "Customer app" };
        dbContext.Applications.AddRange(
            registeredApplication,
            new Application { Id = DbInitializer.FinanceTestApplicationId, Name = "Company Finance Test App" },
            new Application { Id = DbInitializer.TeamWorkspaceDemoApplicationId, Name = "Team Workspace" },
            new Application { Id = DbInitializer.LearningHubDemoApplicationId, Name = "Learning Hub" },
            new Application { Id = DbInitializer.MobileApplicationId, Name = "Safe Passage Mobile" },
            new Application { Id = DbInitializer.AdminApplicationId, Name = "Safe Passage Admin" });
        await dbContext.SaveChangesAsync();

        var controller = new ApplicationsController(dbContext, null!, null!);

        var response = await controller.GetAll(CancellationToken.None);

        var result = Assert.IsType<OkObjectResult>(response.Result);
        var applications = Assert.IsAssignableFrom<IReadOnlyList<ApplicationsController.ApplicationSummary>>(result.Value);
        Assert.Single(applications);
        Assert.Contains(applications, application =>
            application.Id == registeredApplication.Id && !application.IsSafePassageApplication);
        Assert.DoesNotContain(applications, application =>
            application.Id == DbInitializer.FinanceTestApplicationId
            || application.Id == DbInitializer.TeamWorkspaceDemoApplicationId
            || application.Id == DbInitializer.LearningHubDemoApplicationId
            || application.Id == DbInitializer.MobileApplicationId
            || application.Id == DbInitializer.AdminApplicationId);
    }

    [Fact]
    public async Task GetCustomerApplications_ReturnsUserShortcutsAndOrganizationUsage()
    {
        await using var dbContext = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
        var user = new User { Id = Guid.NewGuid(), Username = "customer", FullName = "Customer User" };
        var organization = new Organization { Id = Guid.NewGuid(), Name = "Customer Organization" };
        var shortcut = new UserApplicationShortcut
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Name = "Customer Portal",
            Description = "Customer-owned app",
            LaunchUrl = "https://customer.example.test"
        };
        shortcut.OrganizationAccess.Add(new OrganizationApplicationShortcutAccess
        {
            OrganizationId = organization.Id,
            ShortcutId = shortcut.Id
        });
        dbContext.AddRange(user, organization, shortcut);
        await dbContext.SaveChangesAsync();

        var controller = new ApplicationsController(dbContext, null!, null!);

        var response = await controller.GetCustomerApplications(CancellationToken.None);

        var application = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<ApplicationsController.CustomerApplicationSummary>>(
            Assert.IsType<OkObjectResult>(response.Result).Value));
        Assert.Equal("Customer Portal", application.Name);
        Assert.Equal("customer", application.OwnerUsername);
        Assert.Equal(1, application.OrganizationCount);
    }
}
