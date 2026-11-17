namespace Application.Abstractions.Sorting;

/// <summary>
/// Contract sort direction shared by the server-owned list reads. Wire values are case-sensitive and
/// an explicitly unknown value is rejected rather than replaced with a default.
/// </summary>
public enum SortDirection
{
    Ascending,
    Descending
}