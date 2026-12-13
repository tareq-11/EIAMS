using Application.Abstractions.Messaging;

namespace Application.Organizations.GetBrand;

/// <summary>
/// Reads the single tenant-wide display brand from the organization record.
/// Anonymous-safe by construction: the only projected field is the name.
/// </summary>
public sealed record GetOrganizationBrandQuery : IQuery<OrganizationBrandResponse>;
