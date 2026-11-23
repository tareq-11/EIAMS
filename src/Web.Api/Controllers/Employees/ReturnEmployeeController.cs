using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.Employees.Return;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.Employees;

/// <summary>
/// Reverses a departure: reactivates the same employee record and the linked account in one
/// transaction, preserving the link and all operational history.
/// </summary>
[ApiController]
[Route("employees/{employeeId:guid}/return")]
[Tags(Tags.Employees)]
public sealed class ReturnEmployeeController(
    ICommandHandler<ReturnEmployeeCommand> handler) : ControllerBase
{
    [HttpPut]
    [HasPermission(PermissionCodes.Employees.Manage)]
    [ProducesResponseType<ApiResponse<EmptyResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<IResult> Handle(Guid employeeId, CancellationToken cancellationToken)
    {
        Result result = await handler.Handle(new ReturnEmployeeCommand(employeeId), cancellationToken);
        return result.ToApiResponse(HttpContext);
    }
}
