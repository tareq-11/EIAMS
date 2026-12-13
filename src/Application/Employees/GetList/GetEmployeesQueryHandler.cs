using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Searching;
using Application.Abstractions.Sorting;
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
        // FullName is the only sortable field. EmployeeSortField is bound by MVC's lenient enum
        // binder (it is not claimed by ContractEnumModelBinderProvider), so an ordinal such as
        // ?sortBy=5 would otherwise bind to an undefined value and be silently ignored. Validate
        // the bound value here and reject anything outside the allowlist instead.
        if (query.SortBy is not (null or EmployeeSortField.FullName))
        {
            return Result.Failure<PagedResult<EmployeeResponse>>(
                Error.Problem(
                    "Employees.InvalidSortBy",
                    "sortBy is not a supported employee sort field."));
        }

        OrganizationalUnitPermissionScope permissionScope =
            await scopeAuthorizationService.GetOrganizationalUnitPermissionScopeAsync(
                userContext.UserId,
                PermissionCodes.Employees.View,
                cancellationToken);

        string? normalizedSearch = SqlLikePattern.CreateContains(query.Search, normalizeToUpper: true);

        // Employee has no SiteId: the site is derived through its organizational unit. The
        // correlated EXISTS is translated to SQL and runs before count/pagination, so no rows are
        // loaded into memory. Because the caller's OU permission scope is applied first, a client
        // can only narrow the result — never expand it by naming another site.
        IQueryable<EmployeeResponse> projection = context.Employees
            .Where(employee => permissionScope.HasEnterpriseAccess ||
                               permissionScope.OrganizationalUnitIds.Contains(employee.OrgUnitId))
            .Where(e => query.OrgUnitId == null || e.OrgUnitId == query.OrgUnitId)
            .Where(e => query.SiteId == null || context.OrganizationalUnits.Any(
                unit => unit.Id == e.OrgUnitId && unit.SiteId == query.SiteId.Value))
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
            });

        // Server-owned alphabetical order. sortBy was validated against the FullName-only allowlist
        // above; an omitted sortDirection defaults to Ascending and is applied before pagination.
        IOrderedQueryable<EmployeeResponse> ordered = query.SortDirection == SortDirection.Descending
            ? projection.OrderByDescending(e => e.FullName)
            : projection.OrderBy(e => e.FullName);

        // The stable Id tie-break and the sort itself are part of the SQL query, not a client-side
        // reordering of a page.
        PagedResult<EmployeeResponse> employees = await ordered
            .ThenBy(e => e.Id)
            .ToPagedResultAsync(query.Page, query.PageSize, cancellationToken);

        return employees;
    }
}
