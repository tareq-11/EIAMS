using Application.Abstractions.Messaging;
using Application.Abstractions.Pagination;
using Application.Abstractions.Sorting;
using Domain.Common;

namespace Application.Employees.GetList;

public sealed record GetEmployeesQuery(
    Guid? OrgUnitId,
    Guid? SiteId,
    Status? Status,
    string? Search,
    int Page,
    int PageSize,
    EmployeeSortField? SortBy,
    SortDirection? SortDirection)
    : IQuery<PagedResult<EmployeeResponse>>;
