using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Users.UnlinkEmployee;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.Users;

/// <summary>
/// Permanent severance of a User → Employee link. The employee id is taken from the route so
/// the operation cannot accidentally target a different record than the one the administrator
/// reviewed. Guarded by employees.manage at that employee's Site scope in the handler.
/// </summary>
[ApiController]
[Route("admin/users/{userId:guid}/employee/{employeeId:guid}/unlink")]
[Tags(Tags.Users)]
public sealed class UnlinkEmployeeController(
    ICommandHandler<UnlinkUserFromEmployeeCommand> handler) : ControllerBase
{
    [HttpPut]
    [HasPermission(PermissionCodes.Employees.Manage)]
    [ProducesResponseType<ApiResponse<EmptyResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<IResult> Handle(
        Guid userId,
        Guid employeeId,
        CancellationToken cancellationToken)
    {
        Result result = await handler.Handle(
            new UnlinkUserFromEmployeeCommand(userId, employeeId),
            cancellationToken);

        return result.ToApiResponse(HttpContext);
    }
}
