using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Organizations;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Organizations.GetBrand;

internal sealed class GetOrganizationBrandQueryHandler(IApplicationDbContext context)
    : IQueryHandler<GetOrganizationBrandQuery, OrganizationBrandResponse>
{
    public async Task<Result<OrganizationBrandResponse>> Handle(
        GetOrganizationBrandQuery query,
        CancellationToken cancellationToken)
    {
        // v1 seeds exactly ONE organization. The deterministic ordering keeps the
        // choice stable if a second row is ever introduced, but it never invents
        // a name: with no row at all the name is empty and the UI shows no brand.
        Organization? organization = await context.Organizations
            .AsNoTracking()
            .OrderBy(o => o.Name)
            .ThenBy(o => o.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return new OrganizationBrandResponse { Name = organization?.Name ?? string.Empty };
    }
}
