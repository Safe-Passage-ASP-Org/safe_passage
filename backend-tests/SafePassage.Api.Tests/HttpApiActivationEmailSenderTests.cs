using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using SafePassage.Api.Services;
using Xunit;

namespace SafePassage.Api.Tests;

public sealed class HttpApiActivationEmailSenderTests
{
    [Fact]
    public async Task SendActivationEmailAsync_UsesConfiguredFrontendLogoUrl()
    {
        var handler = new CapturingHttpMessageHandler();
        using var httpClient = new HttpClient(handler);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Brevo:ApiKey"] = "test-api-key",
                ["Brevo:FromAddress"] = "no-reply@example.com",
                ["Frontend:BaseUrl"] = "https://safe-passage.example",
                ["Facebook:FrontendUrl"] = "https://login.example"
            })
            .Build();
        var sender = new HttpApiActivationEmailSender(
            httpClient,
            configuration,
            Options.Create(new SmtpOptions()));

        await sender.SendActivationEmailAsync(
            "new-user@example.com",
            "New User",
            "https://safe-passage.example/activate?token=sample",
            requiresPasswordSetup: true,
            CancellationToken.None);

        Assert.NotNull(handler.RequestBody);
        using var payload = JsonDocument.Parse(handler.RequestBody);
        var html = payload.RootElement.GetProperty("htmlContent").GetString();

        Assert.Contains("src=\"https://safe-passage.example/favicon.png\"", html);
        Assert.DoesNotContain("https://login.example/favicon.png", html);
    }

    private sealed class CapturingHttpMessageHandler : HttpMessageHandler
    {
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.Created);
        }
    }
}
