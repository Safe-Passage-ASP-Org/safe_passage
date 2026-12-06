using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;

namespace SafePassage.Web.Services;

public sealed class AdminApiClient(HttpClient http)
{
    public string FacebookSignInUrl => new Uri(http.BaseAddress!, "api/auth/facebook").ToString();
    public string GitHubSignInUrl => new Uri(http.BaseAddress!, "api/auth/github").ToString();
    public string GitLabSignInUrl => new Uri(http.BaseAddress!, "api/auth/gitlab").ToString();
    public string? AccessToken { get; private set; }
    public string? CurrentUsername { get; private set; }
    public string? CurrentEmail { get; private set; }
    public string? CurrentBackupEmail { get; private set; }
    public string? CurrentRole { get; private set; }
    public string? CurrentProfileImageData { get; private set; }
    public event Action? ProfileChanged;
    public bool IsAdministrator =>
        string.Equals(CurrentRole, "Admin", StringComparison.OrdinalIgnoreCase)
        || string.Equals(CurrentRole, "Administrator", StringComparison.OrdinalIgnoreCase)
        || string.Equals(CurrentRole, "Super Admin", StringComparison.OrdinalIgnoreCase);

    public async Task<LoginResult> LoginAsync(string username, string password, string? clientDeviceId = null, CancellationToken cancellationToken = default)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsJsonAsync("api/auth/login", new { username, password, webUserPortal = true, clientDeviceId }, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException("Connecting to the server failed or timed out while waking up. Please wait a few seconds and try again.", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var problem = await ReadProblemSafeAsync(response, cancellationToken);
                throw new InvalidOperationException(problem?.Detail ?? problem?.Title ?? "Sign in failed. Check your credentials and try again.");
            }

            var body = await ReadJsonSafeAsync<LoginResponse>(response, cancellationToken);
            if (body is null)
                throw new InvalidOperationException("The API returned an empty sign-in response.");

            CurrentUsername = username;

            if (!body.MfaRequired && !string.IsNullOrWhiteSpace(body.AccessToken))
                SetToken(body.AccessToken);

            return new(body.MfaRequired, body.SessionToken, body.Message ?? "Sign-in request submitted.");
        }
    }

    public async Task<bool> IsFacebookSignInEnabledAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var settings = await http.GetFromJsonAsync<FacebookSignInSettings>("api/auth/facebook/enabled", cancellationToken);
            return settings?.Enabled == true;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException) { return false; }
    }

    public async Task<bool> IsGitHubSignInEnabledAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var settings = await http.GetFromJsonAsync<FacebookSignInSettings>("api/auth/github/enabled", cancellationToken);
            return settings?.Enabled == true;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException) { return false; }
    }

    public async Task<bool> IsGitLabSignInEnabledAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var settings = await http.GetFromJsonAsync<FacebookSignInSettings>("api/auth/gitlab/enabled", cancellationToken);
            return settings?.Enabled == true;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException) { return false; }
    }

    private static readonly JsonSerializerOptions SafeJsonOptions = new(JsonSerializerDefaults.Web);

    private static async Task<ApiProblem?> ReadProblemSafeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.TrimStart();
        if (trimmed.StartsWith('<'))
            throw new InvalidOperationException($"The server is waking up or temporarily unavailable (HTTP {(int)response.StatusCode}). Please wait a few seconds and try again.");

        try
        {
            return JsonSerializer.Deserialize<ApiProblem>(raw, SafeJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<T?> ReadJsonSafeAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(raw))
            return default;

        var trimmed = raw.TrimStart();
        if (trimmed.StartsWith('<'))
            throw new InvalidOperationException($"The server is waking up or returned an unexpected page (HTTP {(int)response.StatusCode}). Please wait a few seconds and try again.");

        try
        {
            return JsonSerializer.Deserialize<T>(raw, SafeJsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"The server returned an unreadable response (HTTP {(int)response.StatusCode}). Please wait a moment and try again.", ex);
        }
    }

    public async Task<LoginResult> ExchangeFacebookLoginAsync(string ticket, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync($"api/auth/facebook/exchange/{Uri.EscapeDataString(ticket)}", cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await response.Content.ReadFromJsonAsync<ApiProblem>(cancellationToken: cancellationToken);
            throw new InvalidOperationException(problem?.Detail ?? "The Facebook sign-in expired. Please try again.");
        }
        var body = await response.Content.ReadFromJsonAsync<LoginResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty Facebook sign-in response.");
        if (!body.MfaRequired && !string.IsNullOrWhiteSpace(body.AccessToken)) SetToken(body.AccessToken);
        return new(body.MfaRequired, body.SessionToken, body.Message ?? "Signed in with Facebook.");
    }

    public async Task<LoginResult> ExchangeGitHubLoginAsync(string ticket, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync($"api/auth/github/exchange/{Uri.EscapeDataString(ticket)}", cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await response.Content.ReadFromJsonAsync<ApiProblem>(cancellationToken: cancellationToken);
            throw new InvalidOperationException(problem?.Detail ?? "The GitHub sign-in expired. Please try again.");
        }
        var body = await response.Content.ReadFromJsonAsync<LoginResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty GitHub sign-in response.");
        if (!body.MfaRequired && !string.IsNullOrWhiteSpace(body.AccessToken)) SetToken(body.AccessToken);
        return new(body.MfaRequired, body.SessionToken, body.Message ?? "Signed in with GitHub.");
    }

    public async Task<LoginResult> ExchangeGitLabLoginAsync(string ticket, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync($"api/auth/gitlab/exchange/{Uri.EscapeDataString(ticket)}", cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await response.Content.ReadFromJsonAsync<ApiProblem>(cancellationToken: cancellationToken);
            throw new InvalidOperationException(problem?.Detail ?? "The GitLab sign-in expired. Please try again.");
        }
        var body = await response.Content.ReadFromJsonAsync<LoginResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty GitLab sign-in response.");
        if (!body.MfaRequired && !string.IsNullOrWhiteSpace(body.AccessToken)) SetToken(body.AccessToken);
        return new(body.MfaRequired, body.SessionToken, body.Message ?? "Signed in with GitLab.");
    }

    public async Task<bool> CompleteMfaAsync(string sessionToken, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync($"api/auth/mfa/status/{Uri.EscapeDataString(sessionToken)}", cancellationToken);
        var status = await response.Content.ReadFromJsonAsync<MfaStatusResponse>(cancellationToken: cancellationToken);
        if (response.StatusCode == HttpStatusCode.Accepted)
            return false;
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(status?.Status ?? "Could not check MFA status.");
        if (string.Equals(status?.Status, "Approved", StringComparison.OrdinalIgnoreCase)
            && status is not null
            && !string.IsNullOrWhiteSpace(status.AccessToken))
        {
            SetToken(status.AccessToken);
            return true;
        }
        if (string.Equals(status?.Status, "Pending", StringComparison.OrdinalIgnoreCase))
            return false;

        throw new InvalidOperationException($"The MFA request is {status?.Status ?? "unavailable"}. Please sign in again.");
    }

    public async Task<ApplicationAccessDecision> VerifyApplicationAccessAsync(
        Guid applicationId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/integrations/access/verify",
            new { applicationId },
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadProblemSafeAsync(response, cancellationToken);
            throw new InvalidOperationException(
                problem?.Detail ?? problem?.Title ?? "Safe Passage could not verify application access.");
        }

        return await ReadJsonSafeAsync<ApplicationAccessDecision>(response, cancellationToken)
            ?? throw new InvalidOperationException("Safe Passage returned an empty application access decision.");
    }

    public async Task ResendMfaApprovalAsync(string sessionToken, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/auth/mfa/resend",
            new { sessionToken },
            cancellationToken);
        if (response.IsSuccessStatusCode)
            return;

        var problem = await ReadProblemSafeAsync(response, cancellationToken);
        throw new InvalidOperationException(
            problem?.Detail ?? problem?.Title ?? "Could not resend the approval request. Please try again.");
    }

    private sealed record AdminOtpStatusResponse(bool IsAdministrator, bool HasActiveOtp);

    public async Task<(bool IsAdministrator, bool HasActiveOtp)> GetAdminEmailLoginStatusAsync(
        string email,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email))
            return (false, false);

        using var response = await http.PostAsJsonAsync("api/auth/admin-login/otp-status", new { email }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadProblemSafeAsync(response, cancellationToken);
            throw new InvalidOperationException(
                problem?.Detail ?? problem?.Title ?? "Could not check for an active administrator verification code.");
        }

        var body = await ReadJsonSafeAsync<AdminOtpStatusResponse>(response, cancellationToken);
        if (body is null)
            throw new InvalidOperationException("The API returned an invalid administrator verification status.");

        return (body.IsAdministrator, body.HasActiveOtp);
    }

    public async Task RequestAdminEmailOtpAsync(string email, bool forceResend = false, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/admin-login/send-otp", new { email, forceResend }, cancellationToken);
        if (response.IsSuccessStatusCode) return;
        var problem = await ReadProblemSafeAsync(response, cancellationToken);
        throw new InvalidOperationException(problem?.Detail ?? problem?.Title ?? "Could not send an admin verification code.");
    }

    public async Task<LoginResult> VerifyAdminEmailOtpAsync(string email, string code, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/admin-login/verify-otp", new { email, code }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadProblemSafeAsync(response, cancellationToken);
            throw new InvalidOperationException(problem?.Detail ?? problem?.Title ?? "Invalid or expired verification code.");
        }
        var body = await ReadJsonSafeAsync<LoginResponse>(response, cancellationToken);
        if (body is null || body.MfaRequired || string.IsNullOrWhiteSpace(body.AccessToken))
            throw new InvalidOperationException("The API did not return a completed administrator sign-in.");
        SetToken(body.AccessToken);
        return new(false, null, body.Message ?? "Administrator sign-in successful.");
    }

    public async Task SendMfaOtpAsync(string sessionToken, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/mfa/send-otp", new { sessionToken }, cancellationToken);
        if (response.IsSuccessStatusCode) return;
        var problem = await ReadProblemSafeAsync(response, cancellationToken);
        throw new InvalidOperationException(problem?.Detail ?? problem?.Title ?? "Could not send the email OTP.");
    }

    public async Task VerifyMfaOtpAsync(string sessionToken, string code, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/mfa/verify-otp", new { sessionToken, code }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadProblemSafeAsync(response, cancellationToken);
            throw new InvalidOperationException(problem?.Detail ?? problem?.Title ?? "Invalid or expired OTP code.");
        }
        var status = await ReadJsonSafeAsync<MfaStatusResponse>(response, cancellationToken);
        if (status is null || string.IsNullOrWhiteSpace(status.AccessToken))
            throw new InvalidOperationException("The server did not return an access token.");
        SetToken(status.AccessToken);
    }

    public async Task ActivateAccountAsync(string token, string? password = null, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/auth/activate",
            new { token, password },
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task RequestPasswordResetAsync(string email, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/password/reset-request", new { email }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task ResetPasswordAsync(string token, string password, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/password/reset", new { token, password }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task RegisterAccountAsync(AccountRegistrationForm registration, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/register", new
        {
            registration.FullName,
            registration.Username,
            registration.Email,
            registration.PhoneNumber,
            registration.Password
        }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public void SignOut() { SetToken(null); CurrentUsername = null; CurrentEmail = null; CurrentBackupEmail = null; }

    public async Task<List<AdminUser>> GetUsersAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<AdminUser>>("api/admin/users", cancellationToken) ?? [];

    public async Task<AdminUserDetails> GetAdminUserDetailsAsync(Guid id, CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<AdminUserDetails>($"api/admin/users/{id}/details", cancellationToken)
        ?? throw new InvalidOperationException("The user details response was empty.");

    public async Task<List<AdminRole>> GetRolesAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<AdminRole>>("api/admin/roles", cancellationToken) ?? [];

    public async Task<List<AdminGroup>> GetGroupsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<AdminGroup>>("api/admin/groups", cancellationToken) ?? [];

    public async Task<List<OrganizationSummary>> GetOrganizationsAsync(CancellationToken cancellationToken = default) =>
        await GetOrganizationJsonAsync<List<OrganizationSummary>>("api/organizations", cancellationToken) ?? [];

    public async Task<OrganizationSummary> GetOrganizationAsync(Guid organizationId, CancellationToken cancellationToken = default) =>
        await GetOrganizationJsonAsync<OrganizationSummary>($"api/organizations/{organizationId}", cancellationToken)
        ?? throw new InvalidOperationException("The organization response was empty.");

    public async Task<List<OrganizationMember>> GetOrganizationMembersAsync(
        Guid organizationId,
        CancellationToken cancellationToken = default) =>
        await GetOrganizationJsonAsync<List<OrganizationMember>>(
            $"api/organizations/{organizationId}/members", cancellationToken) ?? [];

    public Task<OrganizationUserLookup> LookupOrganizationUserAsync(
        string identifier,
        CancellationToken cancellationToken = default) =>
        LookupOrganizationUserCoreAsync("api/organizations/user-lookup", identifier, cancellationToken);

    public Task<OrganizationUserLookup> LookupOrganizationInviteeAsync(
        Guid organizationId,
        string identifier,
        CancellationToken cancellationToken = default) =>
        LookupOrganizationUserCoreAsync($"api/organizations/{organizationId}/user-lookup", identifier, cancellationToken);

    public async Task<List<OrganizationUserLookup>> SuggestOrganizationUsersAsync(
        string query,
        CancellationToken cancellationToken = default) =>
        await GetOrganizationJsonAsync<List<OrganizationUserLookup>>(
            $"api/organizations/user-suggestions?query={Uri.EscapeDataString(query)}", cancellationToken) ?? [];

    public async Task<List<OrganizationUserLookup>> SuggestOrganizationInviteesAsync(
        Guid organizationId,
        string query,
        CancellationToken cancellationToken = default) =>
        await GetOrganizationJsonAsync<List<OrganizationUserLookup>>(
            $"api/organizations/{organizationId}/user-suggestions?query={Uri.EscapeDataString(query)}", cancellationToken) ?? [];

    private async Task<OrganizationUserLookup> LookupOrganizationUserCoreAsync(
        string path,
        string identifier,
        CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(path, new { identifier }, cancellationToken);
        await EnsureOrganizationSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<OrganizationUserLookup>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The account lookup response was empty.");
    }

    private async Task<T?> GetOrganizationJsonAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(path, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await ReadProblemSafeAsync(response, cancellationToken);
            var validationMessages = problem?.Errors?.Values
                .SelectMany(messages => messages ?? [])
                .Where(message => !string.IsNullOrWhiteSpace(message))
                .ToArray() ?? [];
            throw new InvalidOperationException(problem?.Detail
                ?? problem?.Message
                ?? (validationMessages.Length > 0 ? string.Join(" ", validationMessages) : null)
                ?? problem?.Title
                ?? $"The organization request failed (HTTP {(int)response.StatusCode}).");
        }

        return await ReadJsonSafeAsync<T>(response, cancellationToken);
    }

    private static async Task EnsureOrganizationSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        var problem = await ReadProblemSafeAsync(response, cancellationToken);
        var validationMessages = problem?.Errors?.Values
            .SelectMany(messages => messages ?? [])
            .Where(message => !string.IsNullOrWhiteSpace(message))
            .ToArray() ?? [];
        throw new InvalidOperationException(problem?.Detail
            ?? problem?.Message
            ?? (validationMessages.Length > 0 ? string.Join(" ", validationMessages) : null)
            ?? problem?.Title
            ?? $"The organization request failed (HTTP {(int)response.StatusCode}).");
    }

    public async Task<OrganizationSummary> CreateOrganizationAsync(
        string name,
        string? description,
        Guid ownerUserId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/organizations", new { name, description, ownerUserId }, cancellationToken);
        await EnsureOrganizationSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<OrganizationSummary>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The created organization response was empty.");
    }

    public async Task<OrganizationSummary> CreateSelfServiceOrganizationAsync(
        string name,
        string? description,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/organizations/self", new { name, description }, cancellationToken);
        await EnsureOrganizationSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<OrganizationSummary>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The created organization response was empty.");
    }

    public async Task<List<OrganizationApplicationCatalogItem>> GetOrganizationApplicationCatalogAsync(
        Guid organizationId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(
            $"api/organizations/{organizationId}/applications/catalog", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<OrganizationApplicationCatalogItem>>(
                cancellationToken: cancellationToken)
            ?? [];
    }

    public async Task AddApplicationToOrganizationAsync(
        Guid organizationId,
        Guid applicationId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsync(
            $"api/organizations/{organizationId}/applications/{applicationId}", null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task RemoveApplicationFromOrganizationAsync(
        Guid organizationId,
        Guid applicationId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync(
            $"api/organizations/{organizationId}/applications/{applicationId}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<List<OrganizationShortcutItem>> GetOrganizationShortcutsAsync(
        Guid organizationId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(
            $"api/organizations/{organizationId}/applications/personal-shortcuts", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<OrganizationShortcutItem>>(cancellationToken: cancellationToken) ?? [];
    }

    public async Task AddShortcutToOrganizationAsync(
        Guid organizationId,
        Guid shortcutId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsync(
            $"api/organizations/{organizationId}/applications/personal-shortcuts/{shortcutId}", null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task RemoveShortcutFromOrganizationAsync(
        Guid organizationId,
        Guid shortcutId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync(
            $"api/organizations/{organizationId}/applications/personal-shortcuts/{shortcutId}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<OrganizationSummary> UpdateOrganizationAsync(
        Guid organizationId,
        string name,
        string? description,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsJsonAsync(
            $"api/organizations/{organizationId}", new { name, description }, cancellationToken);
        await EnsureOrganizationSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<OrganizationSummary>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The updated organization response was empty.");
    }

    public async Task InviteOrganizationMemberAsync(
        Guid organizationId,
        Guid userId,
        string role,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            $"api/organizations/{organizationId}/invitations", new { userId, role }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task RespondToOrganizationInvitationAsync(
        Guid organizationId,
        bool accept,
        CancellationToken cancellationToken = default)
    {
        var action = accept ? "accept" : "decline";
        using var response = await http.PostAsync($"api/organizations/{organizationId}/invitations/{action}", null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task ChangeOrganizationMemberRoleAsync(
        Guid organizationId,
        Guid userId,
        string role,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsJsonAsync(
            $"api/organizations/{organizationId}/members/{userId}/role", new { role }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task RemoveOrganizationMemberAsync(
        Guid organizationId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync($"api/organizations/{organizationId}/members/{userId}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task LeaveOrganizationAsync(Guid organizationId, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsync($"api/organizations/{organizationId}/leave", null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeactivateOrganizationAsync(Guid organizationId, CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync($"api/organizations/{organizationId}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task SaveGroupAsync(AdminGroupForm group, Guid? id, CancellationToken cancellationToken = default)
    {
        var payload = new { group.Name, group.Description, group.MemberUserIds };
        using var response = id is null
            ? await http.PostAsJsonAsync("api/admin/groups", payload, cancellationToken)
            : await http.PutAsJsonAsync($"api/admin/groups/{id}", payload, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteGroupAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync($"api/admin/groups/{id}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task SaveUserAsync(AdminUserForm user, Guid? id, CancellationToken cancellationToken = default)
    {
        HttpResponseMessage response;
        if (id is null)
        {
            response = await http.PostAsJsonAsync("api/admin/users", new
            {
                Username = user.Username, user.Email, user.Role, user.Groups
            }, cancellationToken);
        }
        else
        {
            response = await http.PutAsJsonAsync($"api/admin/users/{id}", new
            {
                user.Username, user.Email, user.Role, user.Groups
            }, cancellationToken);
        }

        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task SetUserActiveAsync(Guid id, bool isActive, CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsJsonAsync($"api/admin/users/{id}/status", new { isActive }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task SetTestSubscriptionExpiryAsync(Guid userId, DateTime localPeriodEnd, int utcOffsetMinutes, CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsJsonAsync(
            $"api/admin/users/{userId}/test-subscription-expiry", new { localPeriodEnd, utcOffsetMinutes }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<List<AdminDevice>> GetDevicesAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<AdminDevice>>("api/devices", cancellationToken) ?? [];

    public async Task<List<AdminApplication>> GetApplicationsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<AdminApplication>>("api/admin/applications", cancellationToken) ?? [];

    public async Task<List<AdminCustomerApplication>> GetCustomerApplicationsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<AdminCustomerApplication>>("api/admin/applications/customer", cancellationToken) ?? [];

    public async Task<List<AccessibleApplication>> GetMyApplicationsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<AccessibleApplication>>("api/applications/mine", cancellationToken) ?? [];

    public async Task<List<OrganizationAccessibleApplication>> GetMyOrganizationApplicationsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<OrganizationAccessibleApplication>>("api/applications/mine/organizations", cancellationToken) ?? [];

    public async Task<List<UserApplicationShortcut>> GetMyApplicationShortcutsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<UserApplicationShortcut>>("api/applications/mine/shortcuts", cancellationToken) ?? [];

    public async Task<UserApplicationShortcut> SaveMyApplicationShortcutAsync(
        UserApplicationShortcutForm shortcut,
        Guid? id = null,
        CancellationToken cancellationToken = default)
    {
        using var response = id is null
            ? await http.PostAsJsonAsync("api/applications/mine/shortcuts", shortcut, cancellationToken)
            : await http.PutAsJsonAsync($"api/applications/mine/shortcuts/{id}", shortcut, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<UserApplicationShortcut>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The application shortcut response was empty.");
    }

    public async Task RemoveMyApplicationShortcutAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync($"api/applications/mine/shortcuts/{id}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<List<UserNotification>> GetMyNotificationsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<UserNotification>>("api/notifications", cancellationToken) ?? [];

    public async Task MarkNotificationReadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsync($"api/notifications/{id}/read", content: null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task MarkAllNotificationsReadAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsync("api/notifications/read-all", content: null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<List<NotificationGroup>> GetNotificationGroupsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<NotificationGroup>>("api/notifications/groups", cancellationToken) ?? [];

    public async Task<List<NotificationRecipient>> SearchNotificationRecipientsAsync(
        string search,
        CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<NotificationRecipient>>(
            $"api/notifications/recipients?search={Uri.EscapeDataString(search)}",
            cancellationToken) ?? [];

    public async Task<int> SendPromotionAsync(
        string title,
        string message,
        string? href,
        string audience,
        Guid? groupId,
        Guid? userId,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/notifications/promotions",
            new { title, message, href, audience, groupId, userId },
            cancellationToken);
        if (!response.IsSuccessStatusCode)
            await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<PromotionResult>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty promotion response.");
        return result.Recipients;
    }

    public async Task<List<AdminActivity>> GetAdminActivityAsync(
        DateTimeOffset? from = null,
        int limit = 250,
        CancellationToken cancellationToken = default)
    {
        var query = $"api/admin/activity?limit={Math.Clamp(limit, 1, 2000)}";
        if (from.HasValue)
            query += $"&from={Uri.EscapeDataString(from.Value.ToString("O"))}";
        return await http.GetFromJsonAsync<List<AdminActivity>>(query, cancellationToken) ?? [];
    }

    public async Task<AdminActivitySummary> GetAdminActivitySummaryAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<AdminActivitySummary>("api/admin/activity/summary", cancellationToken)
        ?? new AdminActivitySummary(0, 0, 0, 0);

    public async Task<AdminActivityFilterOptions> GetAdminActivityFilterOptionsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<AdminActivityFilterOptions>("api/admin/activity/filters", cancellationToken)
        ?? throw new InvalidOperationException("The API returned empty activity filter options.");

    public async Task<List<AdminActivity>> GetFilteredAdminActivityAsync(
        AdminActivityFilter filter,
        int limit = 2000,
        CancellationToken cancellationToken = default)
    {
        var query = BuildAdminActivityFilterQuery("api/admin/activity", filter);
        query += $"&limit={Math.Clamp(limit, 1, 2000)}";
        return await http.GetFromJsonAsync<List<AdminActivity>>(query, cancellationToken) ?? [];
    }

    public async Task<AdminActivitySummary> GetFilteredAdminActivitySummaryAsync(
        AdminActivityFilter filter,
        CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<AdminActivitySummary>(
            BuildAdminActivityFilterQuery("api/admin/activity/summary", filter),
            cancellationToken)
        ?? throw new InvalidOperationException("The API returned an empty activity summary.");

    private static string BuildAdminActivityFilterQuery(string path, AdminActivityFilter filter)
    {
        var parameters = new List<string>();
        if (filter.FromDate.HasValue)
            parameters.Add($"fromDate={filter.FromDate.Value:yyyy-MM-dd}");
        if (filter.ToDate.HasValue)
            parameters.Add($"toDate={filter.ToDate.Value:yyyy-MM-dd}");
        if (filter.Year.HasValue)
            parameters.Add($"year={filter.Year.Value}");
        if (filter.Month.HasValue)
            parameters.Add($"month={filter.Month.Value}");
        if (!string.IsNullOrWhiteSpace(filter.Status))
            parameters.Add($"status={Uri.EscapeDataString(filter.Status)}");
        if (!string.IsNullOrWhiteSpace(filter.Action))
            parameters.Add($"action={Uri.EscapeDataString(filter.Action)}");
        if (filter.UserId.HasValue)
            parameters.Add($"userId={filter.UserId.Value}");
        if (filter.GroupId.HasValue)
            parameters.Add($"groupId={filter.GroupId.Value}");
        parameters.Add($"showAdmins={filter.ShowAdmins.ToString().ToLowerInvariant()}");
        parameters.Add($"showUsers={filter.ShowUsers.ToString().ToLowerInvariant()}");
        if (!string.IsNullOrWhiteSpace(filter.Search))
            parameters.Add($"search={Uri.EscapeDataString(filter.Search)}");
        return $"{path}?{string.Join("&", parameters)}";
    }

    public async Task ChangePasswordAsync(string currentPassword, string newPassword, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/change-password", new { currentPassword, newPassword }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<UserProfile> GetProfileAsync(CancellationToken cancellationToken = default)
    {
        var profile = await http.GetFromJsonAsync<UserProfile>("api/profile", cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty profile response.");
        ApplyProfile(profile);
        return profile;
    }

    public async Task<bool> IsCurrentSessionValidAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(AccessToken))
            return false;

        using var response = await http.GetAsync("api/profile", cancellationToken);
        return response.StatusCode != HttpStatusCode.Unauthorized;
    }

    public async Task<UserProfile> UpdateProfileNameAsync(string name, CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsJsonAsync("api/profile", new { name }, cancellationToken);
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, cancellationToken);
        var profile = await response.Content.ReadFromJsonAsync<UserProfile>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty profile response.");
        ApplyProfile(profile);
        return profile;
    }

    public async Task<UserProfile> UpdateProfileImageAsync(string imageData, CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsJsonAsync("api/profile/image", new { imageData }, cancellationToken);
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, cancellationToken);
        var profile = await response.Content.ReadFromJsonAsync<UserProfile>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty profile response.");
        ApplyProfile(profile);
        return profile;
    }

    public async Task<UserProfile> RemoveProfileImageAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync("api/profile/image", cancellationToken);
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, cancellationToken);
        var profile = await response.Content.ReadFromJsonAsync<UserProfile>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty profile response.");
        ApplyProfile(profile);
        return profile;
    }

    public async Task<AccountSecretKeyResult> GenerateAccountSecretKeyAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsync("api/profile/secret-key", null, cancellationToken);
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<AccountSecretKeyResult>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty secret key response.");
    }

    public async Task<AccountSecretKeyViewResult> ViewAccountSecretKeyAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync("api/profile/secret-key", cancellationToken);
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<AccountSecretKeyViewResult>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty secret key response.");
    }

    public async Task<UserProfile> RevokeAccountSecretKeyAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync("api/profile/secret-key", cancellationToken);
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, cancellationToken);
        var profile = await response.Content.ReadFromJsonAsync<UserProfile>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty profile response.");
        ApplyProfile(profile);
        return profile;
    }

    public async Task RequestBackupEmailVerificationAsync(string email, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/profile/backup-email/request", new { email }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<UserProfile> VerifyBackupEmailOtpAsync(string code, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/profile/backup-email/verify-otp", new { code }, cancellationToken);
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, cancellationToken);
        var profile = await response.Content.ReadFromJsonAsync<UserProfile>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty profile response.");
        ApplyProfile(profile);
        return profile;
    }

    public async Task<UserProfile> VerifyBackupEmailLinkAsync(string token, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/profile/backup-email/verify-link", new { token }, cancellationToken);
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, cancellationToken);
        var profile = await response.Content.ReadFromJsonAsync<UserProfile>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty profile response.");
        ApplyProfile(profile);
        return profile;
    }

    private void ApplyProfile(UserProfile profile)
    {
        CurrentUsername = profile.Name;
        CurrentEmail = profile.Email;
        CurrentBackupEmail = profile.BackupEmail;
        CurrentRole = profile.Role;
        CurrentProfileImageData = profile.ProfileImageData;
        ProfileChanged?.Invoke();
    }

    public async Task RequestAdminEmailChangeAsync(string newEmail, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/admin-email-change/request", new { newEmail }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task VerifyAdminEmailChangeOtpAsync(string code, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/admin-email-change/verify-otp", new { code }, cancellationToken);
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<EmailChangeResult>(cancellationToken: cancellationToken);
        if (!string.IsNullOrWhiteSpace(result?.Email)) CurrentEmail = result.Email;
    }

    public async Task VerifyAdminEmailChangeLinkAsync(string token, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/admin-email-change/verify-link", new { token }, cancellationToken);
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<EmailChangeResult>(cancellationToken: cancellationToken);
        if (!string.IsNullOrWhiteSpace(result?.Email)) CurrentEmail = result.Email;
    }

    public async Task<List<AdminPolicy>> GetPoliciesAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<AdminPolicy>>("api/admin/policies", cancellationToken) ?? [];

    public async Task SavePolicyAsync(AdminPolicyForm policy, Guid? id, CancellationToken cancellationToken = default)
    {
        var payload = new { policy.PolicyName, policy.PolicyType, policy.IsEnforced, policy.RulesJson };
        using var response = id is null
            ? await http.PostAsJsonAsync("api/admin/policies", payload, cancellationToken)
            : await http.PutAsJsonAsync($"api/admin/policies/{id}", payload, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<string?> SaveApplicationAsync(AdminApplicationForm application, Guid id, CancellationToken cancellationToken = default)
    {
        var payload = new { application.Name, application.Description, LoginUrl = application.LaunchUrl, application.Category, application.AutoFillUsername, application.AutoFillPassword, application.IsPublished, application.AllowAccessRequests };
        using var response = await http.PutAsJsonAsync($"api/admin/applications/{id}", payload, cancellationToken);
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, cancellationToken);
        var saved = await response.Content.ReadFromJsonAsync<AdminApplication>(cancellationToken: cancellationToken);
        return saved?.ClientSecret;
    }

    public async Task DeleteApplicationAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync($"api/admin/applications/{id}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<List<VaultSiteSummary>> GetVaultSitesAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<VaultSiteSummary>>("api/vault/sites", cancellationToken) ?? [];

    public async Task SaveVaultSiteAsync(VaultSiteForm site, Guid? id, CancellationToken cancellationToken = default)
    {
        var payload = new { site.Name, site.LoginUrl, site.Category, site.Description, site.AutoFillUsername,
            Password = site.Password, TotpSecret = site.TotpSecret, site.ClearTotpSecret };
        using var response = id is null
            ? await http.PostAsJsonAsync("api/vault/sites", payload, cancellationToken)
            : await http.PutAsJsonAsync($"api/vault/sites/{id}", payload, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteVaultSiteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await http.DeleteAsync($"api/vault/sites/{id}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<List<PendingVaultSite>> GetPendingVaultSitesAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<PendingVaultSite>>("api/admin/vault-sites/pending", cancellationToken) ?? [];

    public async Task ReviewVaultSiteAsync(Guid id, bool verified, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsync($"api/admin/vault-sites/{id}/{(verified ? "verify" : "reject")}", null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<string> CreateOidcSessionAsync(string returnUrl, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("connect/session", new { returnUrl }, cancellationToken);
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<OidcSessionResult>(cancellationToken: cancellationToken);
        return result?.CompletionUrl ?? throw new InvalidOperationException("The API did not return an OIDC sign-in continuation.");
    }

    public void ClearToken() { SetToken(null); CurrentUsername = null; CurrentEmail = null; CurrentBackupEmail = null; }

    public async Task SetDeviceTrustedAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsync($"api/devices/{id}/trust", content: null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task RevokeDeviceAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsync($"api/devices/{id}/revoke", content: null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        var problem = await ReadProblemSafeAsync(response, cancellationToken);
        var validationMessages = problem?.Errors?.Values
            .SelectMany(messages => messages ?? [])
            .Where(message => !string.IsNullOrWhiteSpace(message))
            .ToArray() ?? [];
        throw new InvalidOperationException(problem?.Detail
            ?? problem?.Message
            ?? (validationMessages.Length > 0 ? string.Join(" ", validationMessages) : null)
            ?? problem?.Title
            ?? $"The API returned {(int)response.StatusCode}.");
    }

    public async Task<List<SubscriptionPlanDto>> GetSubscriptionPlansAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<SubscriptionPlanDto>>("api/subscriptions/plans", cancellationToken) ?? [];

    public async Task<UserSubscriptionDto> GetMySubscriptionAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<UserSubscriptionDto>("api/subscriptions/me", cancellationToken)
        ?? new UserSubscriptionDto(false, "Free", null, "Free", null, null, null, null, false, null);

    public async Task<SubscriptionEntitlementsDto> GetMySubscriptionEntitlementsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<SubscriptionEntitlementsDto>("api/subscriptions/entitlements", cancellationToken)
        ?? new SubscriptionEntitlementsDto("free", false, 2, 0, 7, false);

    public async Task<CreateCheckoutDto> CreateSubscriptionCheckoutAsync(string planCode, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/subscriptions/checkout", new { planCode }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await response.Content.ReadFromJsonAsync<ApiProblem>(cancellationToken: cancellationToken);
            throw new InvalidOperationException(problem?.Detail ?? problem?.Title ?? $"Checkout failed ({(int)response.StatusCode}).");
        }
        return await response.Content.ReadFromJsonAsync<CreateCheckoutDto>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty checkout response.");
    }

    public async Task<UserSubscriptionDto> ConfirmSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/subscriptions/confirm", new { subscriptionId }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await response.Content.ReadFromJsonAsync<ApiProblem>(cancellationToken: cancellationToken);
            throw new InvalidOperationException(problem?.Detail ?? problem?.Title ?? $"Confirmation failed ({(int)response.StatusCode}).");
        }
        return await response.Content.ReadFromJsonAsync<UserSubscriptionDto>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty confirmation response.");
    }

    public async Task AbandonSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/subscriptions/abandon", new { subscriptionId }, cancellationToken);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
        {
            var problem = await response.Content.ReadFromJsonAsync<ApiProblem>(cancellationToken: cancellationToken);
            throw new InvalidOperationException(problem?.Detail ?? problem?.Title ?? $"Abandon failed ({(int)response.StatusCode}).");
        }
    }

    public async Task<UserSubscriptionDto> CancelSubscriptionAsync(string? reason = null, CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync("api/subscriptions/cancel", new { reason }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await response.Content.ReadFromJsonAsync<ApiProblem>(cancellationToken: cancellationToken);
            throw new InvalidOperationException(problem?.Detail ?? problem?.Title ?? $"Cancellation failed ({(int)response.StatusCode}).");
        }
        return await response.Content.ReadFromJsonAsync<UserSubscriptionDto>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The API returned an empty cancellation response.");
    }

    public async Task CompleteDemoCheckoutAsync(
        string sessionId,
        string paymentMethod,
        string outcome,
        string? demoToken = null,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsJsonAsync(
            "api/subscriptions/demo/complete",
            new { sessionId, paymentMethod, outcome, demoToken },
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await response.Content.ReadFromJsonAsync<ApiProblem>(cancellationToken: cancellationToken);
            throw new InvalidOperationException(problem?.Detail ?? problem?.Title ?? $"Checkout failed ({(int)response.StatusCode}).");
        }
    }

    public async Task<List<SubscriptionHistoryItemDto>> GetSubscriptionHistoryAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<List<SubscriptionHistoryItemDto>>("api/subscriptions/history", cancellationToken) ?? [];

    public async Task<ResendReceiptDto> ResendSubscriptionReceiptAsync(
        string? subscriptionId = null,
        CancellationToken cancellationToken = default)
    {
        var url = string.IsNullOrWhiteSpace(subscriptionId)
            ? "api/subscriptions/receipt/resend"
            : $"api/subscriptions/receipt/resend?subscriptionId={Uri.EscapeDataString(subscriptionId)}";
        using var response = await http.PostAsync(url, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var problem = await response.Content.ReadFromJsonAsync<ApiProblem>(cancellationToken: cancellationToken);
            throw new InvalidOperationException(problem?.Detail ?? problem?.Title ?? $"Resend receipt failed ({(int)response.StatusCode}).");
        }
        return await response.Content.ReadFromJsonAsync<ResendReceiptDto>(cancellationToken: cancellationToken)
            ?? new ResendReceiptDto(true, "Receipt email sent.");
    }

    private void SetToken(string? token)
    {
        AccessToken = token;
        CurrentRole = ReadClaim(token, "role", "roles", ClaimTypes.Role);
        CurrentUsername = ReadClaim(token, "name", "unique_name", ClaimTypes.Name, "sub") ?? CurrentUsername;
        CurrentEmail = ReadClaim(token, "email", ClaimTypes.Email);
        http.DefaultRequestHeaders.Authorization = string.IsNullOrWhiteSpace(token)
            ? null
            : new AuthenticationHeaderValue("Bearer", token);
    }

    public void RestoreToken(string token)
    {
        if (!string.IsNullOrWhiteSpace(token))
            SetToken(token);
    }

    private static string? ReadClaim(string? token, params string[] claimTypes)
    {
        if (string.IsNullOrWhiteSpace(token))
            return null;

        var parts = token.Split('.');
        if (parts.Length < 2)
            return null;

        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');

        try
        {
            using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
            foreach (var claimType in claimTypes)
            {
                if (!document.RootElement.TryGetProperty(claimType, out var element))
                    continue;

                if (element.ValueKind == JsonValueKind.String)
                {
                    var val = element.GetString();
                    if (!string.IsNullOrWhiteSpace(val)) return val;
                }
                if (element.ValueKind == JsonValueKind.Array)
                {
                    string? firstValue = null;
                    foreach (var item in element.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String)
                        {
                            var val = item.GetString();
                            if (string.IsNullOrWhiteSpace(val)) continue;
                            firstValue ??= val;
                            if (claimType is "role" or "roles" or ClaimTypes.Role
                                && (string.Equals(val, "Admin", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(val, "Administrator", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(val, "Super Admin", StringComparison.OrdinalIgnoreCase)))
                                return val;
                        }
                    }
                    if (firstValue is not null) return firstValue;
                }
            }
        }
        catch (FormatException) { }
        catch (JsonException) { }

        return null;
    }

    private sealed record LoginResponse(bool MfaRequired, string? SessionToken, string? AccessToken, string? Message);
    private sealed record EmailChangeResult(string? Email, string? Message);
    private sealed record MfaStatusResponse(string? Status, string? AccessToken);
    private sealed record ApiProblem(
        string? Detail,
        string? Message,
        string? Title,
        Dictionary<string, string[]?>? Errors = null);
    private sealed record OidcSessionResult(string CompletionUrl);
    private sealed record FacebookSignInSettings(bool Enabled);
    private sealed record PromotionResult(int Recipients);
}

public sealed record LoginResult(bool MfaRequired, string? SessionToken, string Message);
public sealed record ApplicationAccessDecision(bool Allowed, string Reason, Guid ApplicationId, bool RequiresTrustedDevice, DateTimeOffset EvaluatedAt);
public sealed record AccountSecretKeyResult(string SecretKey, string Prefix, DateTimeOffset CreatedAt);
public sealed record AccountSecretKeyViewResult(string SecretKey);
public sealed record UserProfile(
    string Name,
    string Username,
    string Email,
    string? BackupEmail,
    string Role,
    string? ProfileImageData = null,
    bool HasAccountSecretKey = false,
    string? AccountSecretKeyPrefix = null,
    DateTimeOffset? AccountSecretKeyCreatedAt = null);
public sealed record AdminUser(Guid Id, string Username, string Email, bool IsActive, bool IsEmailVerified,
    string Role, List<string> Groups, string? FullName = null, string? PhoneNumber = null,
    UserSubscriptionDto? Subscription = null, string? ProfileImageData = null);
public sealed record AdminUserDetails(AdminUser User, string? BackupEmail, List<AdminUserSavedSite> Sites);
public sealed record AdminUserSavedSite(Guid Id, string Name, string LoginUrl, string Category, string Description,
    string VerificationStatus, DateTimeOffset CreatedAt, DateTimeOffset? VerifiedAt, bool HasPassword, bool HasTotpSecret);
public sealed record AdminGroup(Guid Id, string Name, string Description, int MemberCount, List<Guid> MemberUserIds);
public sealed record OrganizationSummary(
    Guid Id,
    string Name,
    string? Description,
    DateTimeOffset CreatedAt,
    bool IsActive,
    int ActiveMemberCount,
    string? MembershipRole,
    string? MembershipStatus);
public sealed record OrganizationMember(
    Guid UserId,
    string Username,
    string? FullName,
    string Role,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? JoinedAt);
public sealed record OrganizationUserLookup(Guid UserId, string Username, string Email, string? FullName);
public sealed record NotificationGroup(Guid Id, string Name, int MemberCount);
public sealed record NotificationRecipient(Guid Id, string Username, string Email, string? FullName);
public sealed class AdminGroupForm
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public List<Guid> MemberUserIds { get; set; } = [];
}
public sealed record DevicePostureInfo(bool? ScreenLockEnabled, bool? IsRootedOrJailbroken, DateTimeOffset? ReportedAt);
public sealed record AdminDevice(Guid Id, string DeviceId, string DeviceName, string DeviceType, string OS,
    DateTimeOffset RegistrationDate, DateTimeOffset? LastActiveDate, string Status, string TrustStatus, Guid UserId,
    bool HasSigningKey = false, bool HasPendingSigningKey = false, DevicePostureInfo? Posture = null);
public sealed record AdminApplication(Guid Id, string Name, string Description, int UserAccessCount, int GroupAccessCount, int OrganizationAccessCount = 0,
    string LaunchUrl = "", string? ClientId = null, string ClientType = "confidential", string RedirectUris = "", string PostLogoutRedirectUris = "", string AllowedScopes = "openid profile email", bool IsPublished = false, bool AllowAccessRequests = false, string Category = "Other", string AutoFillUsername = "", bool HasAutoFillPassword = false, bool IsSafePassageApplication = false, string? ClientSecret = null);
public sealed record AdminCustomerApplication(Guid Id, string Name, string Description, string LaunchUrl, DateTimeOffset CreatedAt, string OwnerUsername, string? OwnerFullName, int OrganizationCount);
public sealed record AccessibleApplication(
    Guid Id,
    string Name,
    string Description,
    string LaunchUrl,
    string Category = "Other",
    string AutoFillUsername = "",
    bool HasAutoFillPassword = false,
    bool UsesSafePassageNativeAuthentication = false);
public sealed record OrganizationAccessibleApplication(
    Guid Id, string Name, string Description, string LaunchUrl, string Category, IReadOnlyList<string> OrganizationNames, bool IsPersonalShortcut = false);
public sealed record OrganizationShortcutItem(Guid Id, string Name, string Description, string LaunchUrl, bool IsAdded);
public sealed record UserApplicationShortcut(Guid Id, string Name, string Description, string LaunchUrl, DateTimeOffset CreatedAt);
public sealed class UserApplicationShortcutForm { public string Name { get; set; } = ""; public string Description { get; set; } = ""; public string LaunchUrl { get; set; } = ""; }
public sealed record VaultSiteSummary(Guid Id, string Name, string LoginUrl, string Origin, string Category, string Description,
    string AutoFillUsername, bool HasPassword, bool HasTotpSecret, string VerificationStatus, DateTimeOffset CreatedAt,
    bool LockedByPlan = false, bool CanGenerateTotpCode = false);
public sealed record PendingVaultSite(Guid Id, string Name, string LoginUrl, string Origin, string Category,
    string Description, string Username, string Email, DateTimeOffset CreatedAt);
public sealed class AdminApplicationForm { public string Name { get; set; } = ""; public string Description { get; set; } = ""; public string LaunchUrl { get; set; } = ""; public string Category { get; set; } = ""; public string AutoFillUsername { get; set; } = ""; public string AutoFillPassword { get; set; } = ""; public bool HasAutoFillPassword { get; set; } public bool IsPublished { get; set; } public bool AllowAccessRequests { get; set; } }
public sealed class VaultSiteForm { public string Name { get; set; } = ""; public string LoginUrl { get; set; } = ""; public string Category { get; set; } = "Other"; public string Description { get; set; } = ""; public string AutoFillUsername { get; set; } = ""; public string Password { get; set; } = ""; public string TotpSecret { get; set; } = ""; public bool ClearTotpSecret { get; set; } public bool HasPassword { get; set; } public bool HasTotpSecret { get; set; } }
public sealed record AdminActivity(Guid Id, DateTimeOffset Timestamp, string Username, string Action, string Resource, string Status, string? DeviceId = null, string? Reason = null, Guid? UserId = null);
public sealed record AdminActivitySummary(
    int TotalCount,
    int MfaLast24h,
    int DeniedCount,
    int DeniedLast24h,
    int SuccessfulLogins = 0,
    int DeniedLogins = 0,
    IReadOnlyList<AdminActivityActionCount>? ActionCounts = null,
    int MfaEvents = 0);
public sealed record AdminActivityActionCount(string Action, int Count);
public sealed record ActivityUserOption(Guid Id, string Username, string? FullName);
public sealed record ActivityGroupOption(Guid Id, string Name);
public sealed record AdminActivityFilterOptions(
    IReadOnlyList<ActivityUserOption> Users,
    IReadOnlyList<ActivityGroupOption> Groups,
    IReadOnlyList<string> Actions,
    IReadOnlyList<int> Years);
public sealed record AdminActivityFilter(
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    int? Year = null,
    int? Month = null,
    string? Status = null,
    string? Action = null,
    Guid? UserId = null,
    Guid? GroupId = null,
    string? Search = null,
    bool ShowAdmins = true,
    bool ShowUsers = true);
public sealed record AdminPolicy(Guid Id, string PolicyName, string PolicyType, bool IsEnforced, string RulesJson);
public sealed class AdminPolicyForm { public string PolicyName { get; set; } = ""; public string PolicyType { get; set; } = "Authentication"; public bool IsEnforced { get; set; } = true; public string RulesJson { get; set; } = "{}"; }
public sealed record AdminRole(string Id, string Name, string Description);

public sealed class AdminUserForm
{
    public string Username { get; set; } = "";
    public string Email { get; set; } = "";
    public string Role { get; set; } = "User";
    public List<string> Groups { get; set; } = [];
}

public sealed class AccountRegistrationForm
{
    public string FullName { get; set; } = "";
    public string Username { get; set; } = "";
    public string Email { get; set; } = "";
    public string PhoneNumber { get; set; } = "";
    public string Password { get; set; } = "";
}

public sealed record SubscriptionPlanDto(
    string PlanCode,
    string Name,
    string Description,
    string PriceDisplay,
    string Interval,
    bool IsConfigured,
    string Mode = "paymongo");

public sealed record SubscriptionHistoryItemDto(
    string SubscriptionId,
    string PlanCode,
    string PlanName,
    string Status,
    string PriceDisplay,
    string PaymentMode,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CurrentPeriodStart,
    DateTimeOffset? CurrentPeriodEnd,
    DateTimeOffset? CancelledAt);

public sealed record ResendReceiptDto(
    bool Sent,
    string Message);

public sealed record UserSubscriptionDto(
    bool HasActiveEntitlement,
    string Status,
    string? PlanCode,
    string? PlanName,
    string? PayPalSubscriptionId,
    DateTimeOffset? CurrentPeriodStart,
    DateTimeOffset? CurrentPeriodEnd,
    DateTimeOffset? CancelledAt,
    bool CancelAtPeriodEnd,
    string? PendingApprovalUrl);
public sealed record SubscriptionEntitlementsDto(
    string PlanCode,
    bool IsPro,
    int? MaxTrustedDevices,
    int? MaxSavedSites,
    int ActivityHistoryDays,
    bool CanGenerateTotpCodes);

public sealed record CreateCheckoutDto(
    string PayPalSubscriptionId,
    string ApprovalUrl,
    string PlanCode,
    bool ReusedPending);
