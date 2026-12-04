using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using SafePassage.Api.Data;
using SafePassage.Api.Models;
using Xunit;

namespace SafePassage.Api.Tests;

public sealed class DbInitializerTests
{
    private static readonly Guid LegacyFinanceDemoUserId = Guid.Parse("77777777-7777-7777-7777-777777777777");

    [Fact]
    public async Task InitializeProductionBaseline_RemovesLegacyFinanceUserAndAuthenticationData()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .UseOpenIddict()
            .Options;

        await using var dbContext = new ApplicationDbContext(options);
        await dbContext.Database.EnsureCreatedAsync();

        var user = new User
        {
            Id = LegacyFinanceDemoUserId,
            Username = "demoApp",
            Email = "demoapp@example.invalid",
            PasswordHash = "legacy-hash",
            FullName = "Company Finance Demo"
        };
        var device = new Device
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            DeviceId = "legacy-finance-demo-device",
            DeviceName = "Demo phone",
            DeviceType = "Phone",
            OS = "Android"
        };
        dbContext.Users.Add(user);
        dbContext.Devices.Add(device);
        dbContext.MfaSessions.Add(new MfaSession
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            DeviceId = device.Id,
            SessionToken = "legacy-finance-demo-session",
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
        });
        dbContext.ActivityLogs.Add(new ActivityLog
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Action = "Legacy demo sign-in",
            Resource = "Company Finance",
            Status = ActivityLogStatus.Success
        });
        await dbContext.SaveChangesAsync();

        DbInitializer.InitializeProductionBaseline(dbContext, new PasswordHasher<User>());

        Assert.False(await dbContext.Users.AnyAsync(candidate => candidate.Id == user.Id));
        Assert.False(await dbContext.Devices.AnyAsync(candidate => candidate.UserId == user.Id));
        Assert.False(await dbContext.MfaSessions.AnyAsync(candidate => candidate.UserId == user.Id));
        Assert.Null((await dbContext.ActivityLogs.SingleAsync()).UserId);
    }

    [Fact]
    public async Task InitializeProductionBaseline_PreservesUnrelatedUserWithLegacyDemoUsername()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .UseOpenIddict()
            .Options;

        await using var dbContext = new ApplicationDbContext(options);
        await dbContext.Database.EnsureCreatedAsync();

        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = "demoApp",
            Email = "unrelated@example.com",
            PasswordHash = "unrelated-hash"
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        DbInitializer.InitializeProductionBaseline(dbContext, new PasswordHasher<User>());

        Assert.True(await dbContext.Users.AnyAsync(candidate => candidate.Id == user.Id));
    }
}
