using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using SafePassage.Api.Services;
using Xunit;

namespace SafePassage.Api.Tests;

public sealed class HttpApiActivationEmailSenderTests
{
    [Theory]
    [InlineData("Brevo", "PasswordReset")]
    [InlineData("Brevo", "Activation")]
    [InlineData("Brevo", "AdminEmailChange")]
    [InlineData("Brevo", "BackupEmail")]
    [InlineData("Brevo", "SubscriptionReceipt")]
    [InlineData("Brevo", "SubscriptionReminder")]
    [InlineData("Brevo", "SignInOtp")]
    [InlineData("Brevo", "AdminOtpExpiration")]
    [InlineData("Resend", "PasswordReset")]
    [InlineData("Resend", "Activation")]
    [InlineData("Resend", "AdminEmailChange")]
    [InlineData("Resend", "BackupEmail")]
    [InlineData("Resend", "SubscriptionReceipt")]
    [InlineData("Resend", "SubscriptionReminder")]
    [InlineData("Resend", "SignInOtp")]
    [InlineData("Resend", "AdminOtpExpiration")]
    public async Task UserEmails_IncludeConfiguredLogo(string provider, string emailType)
    {
        var handler = new CapturingHttpMessageHandler();
        using var httpClient = new HttpClient(handler);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Brevo:ApiKey"] = provider == "Brevo" ? "test-api-key" : null,
                ["Brevo:FromAddress"] = "no-reply@example.com",
                ["Resend:ApiKey"] = provider == "Resend" ? "test-api-key" : null,
                ["Frontend:BaseUrl"] = "https://safe-passage.example",
                ["Facebook:FrontendUrl"] = "https://login.example"
            })
            .Build();
        var sender = new HttpApiActivationEmailSender(
            httpClient,
            configuration,
            Options.Create(new SmtpOptions()));

        await SendEmailAsync(sender, emailType);

        Assert.NotNull(handler.RequestBody);
        using var payload = JsonDocument.Parse(handler.RequestBody);
        var htmlProperty = provider == "Brevo" ? "htmlContent" : "html";
        var html = payload.RootElement.GetProperty(htmlProperty).GetString();

        Assert.Contains("src=\"https://safe-passage.example/favicon.png\"", html);
        Assert.DoesNotContain("https://login.example/favicon.png", html);
        if (emailType != "SignInOtp")
            Assert.Contains("<a href=\"https://safe-passage.example/", html);
    }

    private static Task SendEmailAsync(HttpApiActivationEmailSender sender, string emailType) =>
        emailType switch
        {
            "PasswordReset" => sender.SendPasswordResetEmailAsync(
                "new-user@example.com", "New User", "https://safe-passage.example/reset?token=sample", 60, CancellationToken.None),
            "Activation" => sender.SendActivationEmailAsync(
                "new-user@example.com", "New User", "https://safe-passage.example/activate?token=sample", true, CancellationToken.None),
            "AdminEmailChange" => sender.SendAdminEmailChangeVerificationAsync(
                "new-user@example.com", "New User", "https://safe-passage.example/verify?token=sample", "123456", 60, CancellationToken.None),
            "BackupEmail" => sender.SendBackupEmailVerificationAsync(
                "new-user@example.com", "New User", "https://safe-passage.example/backup?token=sample", "123456", 60, CancellationToken.None),
            "SubscriptionReceipt" => sender.SendSubscriptionReceiptAsync(
                new SubscriptionReceiptEmail(
                    "new-user@example.com",
                    "New User",
                    "receipt-123",
                    "Pro",
                    "$9.99",
                    "Card",
                    DateTimeOffset.UtcNow.AddDays(-1),
                    DateTimeOffset.UtcNow.AddDays(29),
                    DateTimeOffset.UtcNow,
                    "https://safe-passage.example/portal"),
                CancellationToken.None),
            "SubscriptionReminder" => sender.SendSubscriptionExpirationReminderAsync(
                new SubscriptionExpirationReminderEmail(
                    "new-user@example.com",
                    "New User",
                    "Pro",
                    DateTimeOffset.UtcNow.AddDays(7),
                    7,
                    "https://safe-passage.example/portal"),
                CancellationToken.None),
            "SignInOtp" => sender.SendSignInOtpAsync(
                "new-user@example.com", "New User", "123456", 10, false, CancellationToken.None),
            "AdminOtpExpiration" => sender.SendAdminOtpExpirationNoticeAsync(
                "new-user@example.com",
                "New User",
                DateTimeOffset.UtcNow.AddDays(1),
                false,
                "https://safe-passage.example/admin-login",
                CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(emailType))
        };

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
