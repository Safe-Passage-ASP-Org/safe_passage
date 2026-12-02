using System.Security.Claims;

namespace SafePassage.Api.Services;

public static class BrowserAccessTokenScope
{
    public const string OriginClaimType = "browser_origin";

    public static bool AllowsOrigin(ClaimsPrincipal principal, string origin)
    {
        var scopedOrigin = principal.FindFirstValue(OriginClaimType);
        return scopedOrigin is null
            || string.Equals(scopedOrigin, origin, StringComparison.OrdinalIgnoreCase);
    }
}
