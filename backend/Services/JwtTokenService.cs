using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using SafePassage.Api.Models;

namespace SafePassage.Api.Services;

public sealed class JwtTokenService(JwtSettings settings) : IJwtTokenService
{
    public string CreateAccessToken(
        User user,
        string? deviceId = null,
        string? authContext = null,
        DateTimeOffset? authContextExpiresAt = null,
        string? browserOrigin = null)
    {
        var now = DateTime.UtcNow;
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.SigningKey)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: settings.Issuer,
            audience: settings.Audience,
            claims: BuildClaims(user, deviceId, authContext, authContextExpiresAt, browserOrigin),
            notBefore: now,
            expires: now.AddMinutes(settings.AccessTokenMinutes),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static IEnumerable<Claim> BuildClaims(
        User user,
        string? deviceId,
        string? authContext,
        DateTimeOffset? authContextExpiresAt,
        string? browserOrigin)
    {
        var claims = new List<Claim>
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.FullName ?? user.Username),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Role, user.Role),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        if (!string.IsNullOrWhiteSpace(deviceId))
            claims.Add(new Claim("device_id", deviceId));
        if (!string.IsNullOrWhiteSpace(authContext))
            claims.Add(new Claim("auth_context", authContext));
        if (authContextExpiresAt.HasValue)
            claims.Add(new Claim("auth_context_expires_at", authContextExpiresAt.Value.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (!string.IsNullOrWhiteSpace(browserOrigin))
            claims.Add(new Claim(BrowserAccessTokenScope.OriginClaimType, browserOrigin));

        return claims;
    }
}
