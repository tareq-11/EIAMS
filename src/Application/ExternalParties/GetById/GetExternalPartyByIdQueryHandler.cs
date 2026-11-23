using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.ExternalParties;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.ExternalParties.GetById;

internal sealed class GetExternalPartyByIdQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetExternalPartyByIdQuery, ExternalPartyResponse>
{
    public async Task<Result<ExternalPartyResponse>> Handle(
        GetExternalPartyByIdQuery query,
        CancellationToken cancellationToken)
    {
        // Out-of-scope access is concealed as 404, identical to an unknown id (K-2 / D-RBAC-04).
        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.Organizations.View,
            ScopeType.Enterprise,
            scopeId: null,
            cancellationToken);

        if (!authorized)
        {
            return Result.Failure<ExternalPartyResponse>(
                ExternalPartyErrors.NotFound(query.ExternalPartyId));
        }

        ExternalPartyResponse? party = await context.ExternalParties
            .AsNoTracking()
            .Where(item => item.Id == query.ExternalPartyId)
            .Select(item => new ExternalPartyResponse(
                item.Id,
                item.NameAr,
                item.Code,
                item.ContactInfo,
                item.Notes,
                item.Status.ToString(),
                item.RowVersion,
                item.CreatedAtUtc,
                item.UpdatedAtUtc))
            .SingleOrDefaultAsync(cancellationToken);

        return party is null
            ? Result.Failure<ExternalPartyResponse>(ExternalPartyErrors.NotFound(query.ExternalPartyId))
            : party;
    }
}
