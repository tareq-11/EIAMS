using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Employees.Depart;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.Employees;

/// <summary>
/// Departure is an employee lifecycle transition, not a status-only edit: it also suspends the
/// linked account atomically while keeping the link and the history intact.
/// </summary>
[ApiController]
[Route("employees/{employeeId:guid}/depart")]
[Tags(Tags.Employees)]
public sealed class DepartEmployeeController(
    ICommandHandler<DepartEmployeeCommand> handler) : ControllerBase
{
    [HttpPut]
    [HasPermission(PermissionCodes.Employees.Manage)]
    [ProducesResponseType<ApiResponse<EmptyResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<IResult> Handle(Guid employeeId, CancellationToken cancellationToken)
    {
        Result result = await handler.Handle(new DepartEmployeeCommand(employeeId), cancellationToken);
        return result.ToApiResponse(HttpContext);
    }
}
