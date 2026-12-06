using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;

namespace SafePassage.Api.Services;

public sealed class HttpApiActivationEmailSender(
    HttpClient httpClient,
    IConfiguration configuration,
    IOptions<SmtpOptions> smtpOptions)
    : IActivationEmailSender, ISubscriptionExpirationEmailSender, IAdminOtpExpirationEmailSender
{
    public async Task SendPasswordResetEmailAsync(
        string email, string username, string resetUrl, int lifetimeMinutes,
        CancellationToken cancellationToken)
    {
        const string subject = "Reset your Safe Passage password";
        var body = $"Hello {username},\n\nUse this one-time link to reset your Safe Passage password:\n\n{resetUrl}\n\nThis link expires in {lifetimeMinutes} minutes. If you did not request a password reset, ignore this email.";
        var htmlBody = SmtpEmailSender.FormatBrandedHtmlBody(subject, body, ResolveLogoUrl());
        var brevoApiKey = configuration["Brevo:ApiKey"];
        if (!string.IsNullOrWhiteSpace(brevoApiKey))
        {
            await SendViaBrevoAsync(brevoApiKey, email, username, subject, body, cancellationToken, htmlBody);
            return;
        }
        var resendApiKey = configuration["Resend:ApiKey"];
        if (!string.IsNullOrWhiteSpace(resendApiKey))
        {
            await SendViaResendAsync(resendApiKey, email, subject, body, cancellationToken, htmlBody);
            return;
        }
        await new SmtpEmailSender(smtpOptions, ResolveLogoUrl())
            .SendPasswordResetEmailAsync(email, username, resetUrl, lifetimeMinutes, cancellationToken);
    }

    public async Task SendActivationEmailAsync(
        string email,
        string username,
        string activationUrl,
        bool requiresPasswordSetup,
        CancellationToken cancellationToken)
    {
        var subject = "Finish setting up your Safe Passage account";
        var body = SmtpEmailSender.FormatActivationBody(username, activationUrl, requiresPasswordSetup);
        var htmlBody = SmtpEmailSender.FormatActivationHtmlBody(
            username, activationUrl, requiresPasswordSetup, ResolveLogoUrl());

        var brevoApiKey = configuration["Brevo:ApiKey"];
        if (!string.IsNullOrWhiteSpace(brevoApiKey))
        {
            await SendViaBrevoAsync(brevoApiKey, email, username, subject, body, cancellationToken, htmlBody);
            return;
        }

        var resendApiKey = configuration["Resend:ApiKey"];
        if (!string.IsNullOrWhiteSpace(resendApiKey))
        {
            await SendViaResendAsync(resendApiKey, email, subject, body, cancellationToken, htmlBody);
            return;
        }

        var smtpFallback = new SmtpEmailSender(smtpOptions, ResolveLogoUrl());
        await smtpFallback.SendActivationEmailAsync(
            email, username, activationUrl, requiresPasswordSetup, cancellationToken, ResolveLogoUrl());
    }

    public async Task SendAdminEmailChangeVerificationAsync(
        string email, string username, string verificationUrl, string otpCode, int lifetimeMinutes,
        CancellationToken cancellationToken)
    {
        var subject = "Verify your new Safe Passage admin email";
        var body = $"Hello {username},\n\nUse this one-time link to verify the new email address for your Safe Passage administrator account:\n\n{verificationUrl}\n\nOr enter this 6-digit code in Account Settings:\n\n    {otpCode}\n\nBoth expire in {lifetimeMinutes} minutes. If you did not request this change, ignore this email.";
        var htmlBody = SmtpEmailSender.FormatBrandedHtmlBody(subject, body, ResolveLogoUrl());
        var brevoApiKey = configuration["Brevo:ApiKey"];
        if (!string.IsNullOrWhiteSpace(brevoApiKey))
        {
            await SendViaBrevoAsync(brevoApiKey, email, username, subject, body, cancellationToken, htmlBody);
            return;
        }
        var resendApiKey = configuration["Resend:ApiKey"];
        if (!string.IsNullOrWhiteSpace(resendApiKey))
        {
            await SendViaResendAsync(resendApiKey, email, subject, body, cancellationToken, htmlBody);
            return;
        }
        await new SmtpEmailSender(smtpOptions, ResolveLogoUrl())
            .SendAdminEmailChangeVerificationAsync(email, username, verificationUrl, otpCode, lifetimeMinutes, cancellationToken);
    }

    public async Task SendBackupEmailVerificationAsync(
        string email, string username, string verificationUrl, string otpCode, int lifetimeMinutes,
        CancellationToken cancellationToken)
    {
        const string subject = "Verify your Safe Passage backup email";
        var body = $"Hello {username},\n\nUse this one-time link to verify the backup email address for your Safe Passage account:\n\n{verificationUrl}\n\nOr enter this 6-digit code in Profile Settings:\n\n    {otpCode}\n\nBoth expire in {lifetimeMinutes} minutes. If you did not request this, ignore this email.";
        var htmlBody = SmtpEmailSender.FormatBrandedHtmlBody(subject, body, ResolveLogoUrl());
        var brevoApiKey = configuration["Brevo:ApiKey"];
        if (!string.IsNullOrWhiteSpace(brevoApiKey))
        {
            await SendViaBrevoAsync(brevoApiKey, email, username, subject, body, cancellationToken, htmlBody);
            return;
        }
        var resendApiKey = configuration["Resend:ApiKey"];
        if (!string.IsNullOrWhiteSpace(resendApiKey))
        {
            await SendViaResendAsync(resendApiKey, email, subject, body, cancellationToken, htmlBody);
            return;
        }
        await new SmtpEmailSender(smtpOptions, ResolveLogoUrl())
            .SendBackupEmailVerificationAsync(email, username, verificationUrl, otpCode, lifetimeMinutes, cancellationToken);
    }

    public async Task SendSubscriptionReceiptAsync(
        SubscriptionReceiptEmail receipt,
        CancellationToken cancellationToken)
    {
        var subject = $"Safe Passage Subscription Receipt ({receipt.ReferenceId})";
        var body = SmtpEmailSender.FormatReceiptBody(receipt);
        var htmlBody = SmtpEmailSender.FormatBrandedHtmlBody(subject, body, ResolveLogoUrl());

        var brevoApiKey = configuration["Brevo:ApiKey"];
        if (!string.IsNullOrWhiteSpace(brevoApiKey))
        {
            await SendViaBrevoAsync(brevoApiKey, receipt.RecipientEmail, receipt.Username, subject, body, cancellationToken, htmlBody);
            return;
        }

        var resendApiKey = configuration["Resend:ApiKey"];
        if (!string.IsNullOrWhiteSpace(resendApiKey))
        {
            await SendViaResendAsync(resendApiKey, receipt.RecipientEmail, subject, body, cancellationToken, htmlBody);
            return;
        }

        await new SmtpEmailSender(smtpOptions, ResolveLogoUrl()).SendSubscriptionReceiptAsync(receipt, cancellationToken);
    }

    public async Task SendSubscriptionExpirationReminderAsync(
        SubscriptionExpirationReminderEmail reminder,
        CancellationToken cancellationToken)
    {
        const string subject = "Your Safe Passage subscription period is ending soon";
        var body = SmtpEmailSender.FormatSubscriptionExpirationReminderBody(reminder);
        var htmlBody = SmtpEmailSender.FormatBrandedHtmlBody(subject, body, ResolveLogoUrl());

        var brevoApiKey = configuration["Brevo:ApiKey"];
        if (!string.IsNullOrWhiteSpace(brevoApiKey))
        {
            await SendViaBrevoAsync(brevoApiKey, reminder.RecipientEmail, reminder.Username, subject, body, cancellationToken, htmlBody);
            return;
        }

        var resendApiKey = configuration["Resend:ApiKey"];
        if (!string.IsNullOrWhiteSpace(resendApiKey))
        {
            await SendViaResendAsync(resendApiKey, reminder.RecipientEmail, subject, body, cancellationToken, htmlBody);
            return;
        }

        await new SmtpEmailSender(smtpOptions, ResolveLogoUrl()).SendSubscriptionExpirationReminderAsync(reminder, cancellationToken);
    }

    public async Task SendSignInOtpAsync(
        string email,
        string username,
        string otpCode,
        int lifetimeMinutes,
        bool isAdminLogin,
        CancellationToken cancellationToken)
    {
        var subject = isAdminLogin
            ? "Your Safe Passage administrator verification code"
            : "Your Safe Passage sign-in verification code";
        var body = SmtpEmailSender.FormatOtpBody(username, otpCode, lifetimeMinutes, isAdminLogin);
        var htmlBody = SmtpEmailSender.FormatOtpHtmlBody(username, otpCode, lifetimeMinutes, isAdminLogin, ResolveLogoUrl());

        var brevoApiKey = configuration["Brevo:ApiKey"];
        if (!string.IsNullOrWhiteSpace(brevoApiKey))
        {
            await SendViaBrevoAsync(brevoApiKey, email, username, subject, body, cancellationToken, htmlBody);
            return;
        }

        var resendApiKey = configuration["Resend:ApiKey"];
        if (!string.IsNullOrWhiteSpace(resendApiKey))
        {
            await SendViaResendAsync(resendApiKey, email, subject, body, cancellationToken, htmlBody);
            return;
        }

        await new SmtpEmailSender(smtpOptions, ResolveLogoUrl()).SendSignInOtpAsync(
            email, username, otpCode, lifetimeMinutes, isAdminLogin, cancellationToken);
    }

    public async Task SendDeviceRecoveryVerificationAsync(
        string email,
        string username,
        string deviceName,
        string otpCode,
        int lifetimeMinutes,
        CancellationToken cancellationToken)
    {
        const string subject = "Approve Safe Passage mobile device recovery";
        var body = SmtpEmailSender.FormatDeviceRecoveryVerificationBody(username, deviceName, otpCode, lifetimeMinutes);
        var htmlBody = SmtpEmailSender.FormatBrandedHtmlBody(subject, body, ResolveLogoUrl());

        var brevoApiKey = configuration["Brevo:ApiKey"];
        if (!string.IsNullOrWhiteSpace(brevoApiKey))
        {
            await SendViaBrevoAsync(brevoApiKey, email, username, subject, body, cancellationToken, htmlBody);
            return;
        }

        var resendApiKey = configuration["Resend:ApiKey"];
        if (!string.IsNullOrWhiteSpace(resendApiKey))
        {
            await SendViaResendAsync(resendApiKey, email, subject, body, cancellationToken, htmlBody);
            return;
        }

        await new SmtpEmailSender(smtpOptions, ResolveLogoUrl())
            .SendDeviceRecoveryVerificationAsync(email, username, deviceName, otpCode, lifetimeMinutes, cancellationToken);
    }

    public async Task SendAdminOtpExpirationNoticeAsync(
        string email,
        string username,
        DateTimeOffset expiresAt,
        bool isExpired,
        string adminLoginUrl,
        CancellationToken cancellationToken)
    {
        var subject = isExpired
            ? "Your Safe Passage administrator code has expired"
            : "Your Safe Passage administrator code expires tomorrow";
        var textBody = SmtpEmailSender.FormatAdminOtpExpirationBody(username, expiresAt, isExpired, adminLoginUrl);
        var htmlBody = SmtpEmailSender.FormatAdminOtpExpirationHtmlBody(username, expiresAt, isExpired, adminLoginUrl, ResolveLogoUrl());

        var brevoApiKey = configuration["Brevo:ApiKey"];
        if (!string.IsNullOrWhiteSpace(brevoApiKey))
        {
            await SendViaBrevoAsync(brevoApiKey, email, username, subject, textBody, cancellationToken, htmlBody);
            return;
        }

        var resendApiKey = configuration["Resend:ApiKey"];
        if (!string.IsNullOrWhiteSpace(resendApiKey))
        {
            await SendViaResendAsync(resendApiKey, email, subject, textBody, cancellationToken, htmlBody);
            return;
        }

        await new SmtpEmailSender(smtpOptions, ResolveLogoUrl()).SendAdminOtpExpirationNoticeAsync(
            email, username, expiresAt, isExpired, adminLoginUrl, cancellationToken);
    }

    private string ResolveLogoUrl()
    {
        var explicitLogoUrl = configuration["EmailBranding:LogoUrl"];
        if (!string.IsNullOrWhiteSpace(explicitLogoUrl))
            return explicitLogoUrl.Trim();

        var frontendUrls = new[]
        {
            configuration["Frontend:BaseUrl"],
            configuration["Facebook:FrontendUrl"],
            configuration["GitHub:FrontendUrl"],
            configuration["GitLab:FrontendUrl"]
        };
        foreach (var frontendUrl in frontendUrls)
        {
            if (!string.IsNullOrWhiteSpace(frontendUrl)
                && Uri.TryCreate(frontendUrl.Trim(), UriKind.Absolute, out var uri)
                && !uri.IsLoopback)
                return $"{uri.GetLeftPart(UriPartial.Authority)}/favicon.png";
        }

        return "https://safe-passage-web.onrender.com/favicon.png";
    }

    private async Task SendViaBrevoAsync(
        string apiKey,
        string recipientEmail,
        string recipientName,
        string subject,
        string textContent,
        CancellationToken cancellationToken,
        string? htmlContent = null)
    {
        var fromEmail = configuration["Brevo:FromAddress"] ?? smtpOptions.Value.FromAddress;
        var fromName = configuration["Brevo:FromName"] ?? smtpOptions.Value.FromName ?? "Safe Passage";
        if (string.IsNullOrWhiteSpace(fromEmail))
            throw new EmailDeliveryException("Configure Brevo:FromAddress to send activation emails via Brevo.");

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email");
        request.Headers.Add("api-key", apiKey.Trim());
        request.Content = string.IsNullOrWhiteSpace(htmlContent)
            ? JsonContent.Create(new
            {
                sender = new { email = fromEmail.Trim(), name = fromName.Trim() },
                to = new[] { new { email = recipientEmail, name = recipientName } },
                subject,
                textContent
            })
            : JsonContent.Create(new
            {
                sender = new { email = fromEmail.Trim(), name = fromName.Trim() },
                to = new[] { new { email = recipientEmail, name = recipientName } },
                subject,
                textContent,
                htmlContent
            });

        using var response = await SendEmailRequestAsync(request, cancellationToken, "Brevo");
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new EmailDeliveryException($"Brevo email delivery failed ({(int)response.StatusCode}): {detail}");
        }
    }

    private async Task SendViaResendAsync(
        string apiKey,
        string recipientEmail,
        string subject,
        string text,
        CancellationToken cancellationToken,
        string? html = null)
    {
        var fromEmail = configuration["Resend:FromAddress"] ?? "Safe Passage <onboarding@resend.dev>";

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        request.Content = string.IsNullOrWhiteSpace(html)
            ? JsonContent.Create(new
            {
                from = fromEmail.Trim(),
                to = new[] { recipientEmail },
                subject,
                text
            })
            : JsonContent.Create(new
            {
                from = fromEmail.Trim(),
                to = new[] { recipientEmail },
                subject,
                text,
                html
            });

        using var response = await SendEmailRequestAsync(request, cancellationToken, "Resend");
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new EmailDeliveryException($"Resend email delivery failed ({(int)response.StatusCode}): {detail}");
        }
    }

    private async Task<HttpResponseMessage> SendEmailRequestAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken,
        string provider)
    {
        try
        {
            return await httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new EmailDeliveryException($"{provider} email delivery could not reach the provider.", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EmailDeliveryException($"{provider} email delivery timed out.", exception);
        }
    }
}
