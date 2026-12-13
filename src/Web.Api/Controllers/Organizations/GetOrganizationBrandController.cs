using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Organizations.GetBrand;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.Organizations;

/// <summary>
/// Public, anonymous-safe brand read for the login surface. Exposes ONLY the
/// display name from the organization record (ADR-0004 / RESOLUTION-076): no
/// id, code, status, scope or user data. The protected directory route
/// <c>GET /organizations</c> is unchanged and still requires organization.view.
/// The global per-caller rate limiter still applies to this route.
/// </summary>
[ApiController]
[HasPermission(PermissionCodes.Organizations.View)]
[Route("organization-brand")]
[Tags(Tags.Organizations)]
public sealed class GetOrganizationBrandController(
    IQueryHandler<GetOrganizationBrandQuery, OrganizationBrandResponse> handler)
    : ControllerBase
{
    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType<ApiResponse<OrganizationBrandResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    public async Task<IResult> Handle(CancellationToken cancellationToken)
    {
        Result<OrganizationBrandResponse> result =
            await handler.Handle(new GetOrganizationBrandQuery(), cancellationToken);

        return result.ToApiResponse(HttpContext);
    }
}
