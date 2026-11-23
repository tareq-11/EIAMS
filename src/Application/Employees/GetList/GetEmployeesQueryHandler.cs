using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Searching;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Employees.GetList;

internal sealed class GetEmployeesQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : IQueryHandler<GetEmployeesQuery, PagedResult<EmployeeResponse>>
{
    public async Task<Result<PagedResult<EmployeeResponse>>> Handle(
        GetEmployeesQuery query,
        CancellationToken cancellationToken)
    {
        OrganizationalUnitPermissionScope permissionScope =
            await scopeAuthorizationService.GetOrganizationalUnitPermissionScopeAsync(
                userContext.UserId,
                PermissionCodes.Employees.View,
                cancellationToken);

        string? normalizedSearch = SqlLikePattern.CreateContains(query.Search, normalizeToUpper: true);

        PagedResult<EmployeeResponse> employees = await context.Employees
            .Where(employee => permissionScope.HasEnterpriseAccess ||
                               permissionScope.OrganizationalUnitIds.Contains(employee.OrgUnitId))
            .Where(e => query.OrgUnitId == null || e.OrgUnitId == query.OrgUnitId)
            .Where(e => query.Status == null || e.Status == query.Status)
            .Where(e => normalizedSearch == null ||
#pragma warning disable CA1304, CA1311 // Translated by EF Core to the database UPPER function.
                        EF.Functions.Like(e.FullName.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                        EF.Functions.Like(e.EmployeeNumber.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                        e.Email != null &&
                        EF.Functions.Like(e.Email.ToUpper(), normalizedSearch, SqlLikePattern.EscapeCharacter) ||
                        EF.Functions.Like(e.Phone, normalizedSearch, SqlLikePattern.EscapeCharacter)
#pragma warning restore CA1304, CA1311
            )
            .Select(e => new EmployeeResponse
            {
                Id = e.Id,
                OrgUnitId = e.OrgUnitId,
                FullName = e.FullName,
                EmployeeNumber = e.EmployeeNumber,
                JobTitle = e.JobTitle,
                Email = e.Email,
                Phone = e.Phone,
                Status = e.Status.ToString()
            })
            .OrderBy(e => e.FullName)
            .ThenBy(e => e.Id)
            .ToPagedResultAsync(query.Page, query.PageSize, cancellationToken);

        return employees;
    }
}
