namespace Application.Organizations.GetBrand;

/// <summary>
/// Minimal PUBLIC projection (ADR-0004 rule 3): only the display name of the
/// owning organization. No id, code, status, scope or user field is exposed
/// here, so this response can be served to an anonymous login visitor.
/// </summary>
public sealed class OrganizationBrandResponse
{
    public string Name { get; init; }
}
