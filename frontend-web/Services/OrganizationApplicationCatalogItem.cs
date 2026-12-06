namespace SafePassage.Web.Services;

public sealed record OrganizationApplicationCatalogItem(
    Guid Id,
    string Name,
    string Description,
    string LaunchUrl,
    string Category,
    bool IsAdded);
