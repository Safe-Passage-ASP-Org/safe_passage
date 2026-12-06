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
    public async Task GetAll_ExcludesDemoApplicationsAndKeepsRegisteredApplications()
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
        Assert.Equal(3, applications.Count);
        Assert.Contains(applications, application =>
            application.Id == registeredApplication.Id && !application.IsSafePassageApplication);
        Assert.Contains(applications, application =>
            application.Id == DbInitializer.MobileApplicationId && application.IsSafePassageApplication);
        Assert.Contains(applications, application =>
            application.Id == DbInitializer.AdminApplicationId && application.IsSafePassageApplication);
        Assert.DoesNotContain(applications, application =>
            application.Id == DbInitializer.FinanceTestApplicationId
            || application.Id == DbInitializer.TeamWorkspaceDemoApplicationId
            || application.Id == DbInitializer.LearningHubDemoApplicationId);
    }
}
