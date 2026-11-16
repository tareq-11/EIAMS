using Application.Abstractions.Sorting;
using Application.Reports.Csv;
using Application.StockMovements.GetList;
using FluentValidation.TestHelper;
using SortDirection = Application.Abstractions.Sorting.SortDirection;

namespace Application.UnitTests.Reports;

public sealed class ExportStockMovementsCsvQueryValidatorTests
{
    [Fact]
    public void Validator_ShouldRejectUndefinedSortValues()
    {
        var validator = new ExportStockMovementsCsvQueryValidator();

        validator.TestValidate(Query(sortBy: (StockMovementSortField)99))
            .ShouldHaveValidationErrorFor(query => query.SortBy);
        validator.TestValidate(Query(sortDirection: (SortDirection)99))
            .ShouldHaveValidationErrorFor(query => query.SortDirection);
    }

    [Theory]
    [InlineData(StockMovementSortField.PostedAt, SortDirection.Ascending)]
    [InlineData(StockMovementSortField.WarehouseDisplayName, SortDirection.Descending)]
    [InlineData(StockMovementSortField.MaterialDisplayName, SortDirection.Ascending)]
    [InlineData(StockMovementSortField.MovementType, SortDirection.Descending)]
    [InlineData(StockMovementSortField.QuantityDelta, SortDirection.Ascending)]
    public void Validator_ShouldAcceptDefinedSortValues(
        StockMovementSortField sortBy,
        SortDirection sortDirection)
    {
        new ExportStockMovementsCsvQueryValidator()
            .TestValidate(Query(sortBy: sortBy, sortDirection: sortDirection))
            .ShouldNotHaveAnyValidationErrors();
    }

    private static ExportStockMovementsCsvQuery Query(
        StockMovementSortField? sortBy = null,
        SortDirection? sortDirection = null) =>
        new(null, null, null, null, null, null, null, sortBy, sortDirection);
}
