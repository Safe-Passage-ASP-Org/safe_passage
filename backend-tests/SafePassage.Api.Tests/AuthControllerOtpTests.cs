using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SafePassage.Api.Controllers;
using SafePassage.Api.Contracts.Auth;
using SafePassage.Api.Services;
using Xunit;

namespace SafePassage.Api.Tests;

public sealed class AuthControllerOtpTests
{
    [Fact]
    public async Task SendAdminLoginOtp_ReturnsServiceUnavailableWhenEmailIsNotConfigured()
    {
        var service = new StubAdminEmailLoginService();
        var controller = CreateController(service, new ConfigurationBuilder().Build());

        var result = await controller.SendAdminLoginOtp(
            new AuthController.AdminLoginEmailRequest("admin@example.com"),
            CancellationToken.None);

        var response = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, response.StatusCode);
        Assert.False(service.RequestCalled);
    }

    [Fact]
    public async Task SendAdminLoginOtp_ReturnsServiceUnavailableWhenDeliveryFails()
    {
        var service = new StubAdminEmailLoginService
        {
            DeliveryFailure = new EmailDeliveryException("SMTP delivery failed.")
        };
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Smtp:Host"] = "smtp.example.com",
                ["Smtp:FromAddress"] = "no-reply@example.com"
            })
            .Build();
        var controller = CreateController(service, configuration);

        var result = await controller.SendAdminLoginOtp(
            new AuthController.AdminLoginEmailRequest("admin@example.com"),
            CancellationToken.None);

        var response = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, response.StatusCode);
        Assert.True(service.RequestCalled);
    }

    private static AuthController CreateController(
        StubAdminEmailLoginService service,
        IConfiguration configuration)
    {
        var controller = new AuthController(
            null!,
            service,
            null!,
            null!,
            new MemoryCache(new MemoryCacheOptions()),
            configuration,
            null!,
            null!,
            NullLogger<AuthController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };
        return controller;
    }

    private sealed class StubAdminEmailLoginService : IAdminEmailLoginService
    {
        public bool RequestCalled { get; private set; }
        public Exception? DeliveryFailure { get; init; }

        public Task<bool> HasActiveOtpAsync(string email, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task RequestOtpAsync(string email, CancellationToken cancellationToken) =>
            RequestOtpAsync(email, forceResend: true, cancellationToken);

        public Task RequestOtpAsync(string email, bool forceResend, CancellationToken cancellationToken)
        {
            RequestCalled = true;
            return DeliveryFailure is null
                ? Task.CompletedTask
                : Task.FromException(DeliveryFailure);
        }

        public Task<AuthFlowResult<LoginResponse>> CompleteOtpAsync(
            string email,
            string code,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
