using Application.Abstractions.Sorting;
using Application.InventoryBalances.GetById;
using Application.InventoryBalances.GetList;
using FluentValidation.Results;
using SharedKernel;
using SortDirection = Application.Abstractions.Sorting.SortDirection;

namespace Application.UnitTests.InventoryBalances;

public sealed class InventoryBalanceQueryValidatorTests
{
    [Fact]
    public async Task BalanceList_ShouldRejectSortValuesOutsideTheContract()
    {
        var validator = new GetInventoryBalancesQueryValidator();
        var query = new GetInventoryBalancesQuery(
            null,
            null,
            null,
            1,
            20,
            (InventoryBalanceSortField)99,
            (SortDirection)7,
            (LowStockState)99);

        ValidationResult result = await validator.ValidateAsync(query);

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(error => error.PropertyName == nameof(query.SortBy));
        result.Errors.ShouldContain(error => error.PropertyName == nameof(query.SortDirection));
        result.Errors.ShouldContain(error => error.PropertyName == nameof(query.LowStockState));
    }

    [Fact]
    public async Task BalanceList_ShouldAcceptEveryContractedSortValueAndOmission()
    {
        var validator = new GetInventoryBalancesQueryValidator();

        foreach (InventoryBalanceSortField sortBy in Enum.GetValues<InventoryBalanceSortField>())
        {
            foreach (SortDirection sortDirection in Enum.GetValues<SortDirection>())
            {
                foreach (LowStockState? state in new LowStockState?[]
                         {
                             null, LowStockState.Low, LowStockState.Sufficient,
                             LowStockState.NotConfigured, LowStockState.Disabled
                         })
                {
                    ValidationResult result = await validator.ValidateAsync(new GetInventoryBalancesQuery(
                        null, null, null, 1, 20, sortBy, sortDirection, state));

                    result.IsValid.ShouldBeTrue();
                }
            }
        }
    }

    [Theory]
    [InlineData("Ascending", false)]
    [InlineData("Descending", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("ascending", true)]
    [InlineData("asc", true)]
    [InlineData("0", true)]
    [InlineData("Ascending,Descending", true)]
    public void SortDirectionBinding_ShouldAcceptOnlyTheExactMemberName(string? raw, bool malformed)
    {
        var bound = SortValue<SortDirection>.FromQuery(raw);

        bound.IsMalformed.ShouldBe(malformed);
    }

    [Fact]
    public void BalanceContractValues_ShouldBindEveryMemberNameAndRejectEverythingElse()
    {
        foreach (InventoryBalanceSortField field in Enum.GetValues<InventoryBalanceSortField>())
        {
            var bound = SortValue<InventoryBalanceSortField>.FromQuery(field.ToString());

            bound.IsMalformed.ShouldBeFalse();
            bound.Value.ShouldBe(field);
        }

        foreach (LowStockState state in Enum.GetValues<LowStockState>())
        {
            var bound = SortValue<LowStockState>.FromQuery(state.ToString());

            bound.IsMalformed.ShouldBeFalse();
            bound.Value.ShouldBe(state);
        }

        foreach (string malformed in new[] { "warehouseCode", "WAREHOUSEDISPLAYNAME", "asc", "1", "Low,Sufficient" })
        {
            SortValue<InventoryBalanceSortField>.FromQuery(malformed).IsMalformed.ShouldBeTrue();
        }

        SortValue<SortDirection>.FromQuery(null).IsMalformed.ShouldBeFalse();
        SortValue<LowStockState>.FromQuery("low").IsMalformed.ShouldBeTrue();
    }

    [Fact]
    public async Task BalanceList_ShouldStillRejectExistingInputLimits()
    {
        var validator = new GetInventoryBalancesQueryValidator();
        var query = new GetInventoryBalancesQuery(
            Guid.Empty,
            Guid.Empty,
            new string('x', 201),
            0,
            0,
            InventoryBalanceSortField.Quantity,
            SortDirection.Descending,
            LowStockState.Low);

        ValidationResult result = await validator.ValidateAsync(query);

        result.Errors.ShouldContain(error => error.PropertyName == nameof(query.WarehouseId));
        result.Errors.ShouldContain(error => error.PropertyName == nameof(query.MaterialId));
        result.Errors.ShouldContain(error => error.PropertyName == nameof(query.Search));
        result.Errors.ShouldContain(error => error.PropertyName == nameof(query.Page));
        result.Errors.ShouldContain(error => error.PropertyName == nameof(query.PageSize));
    }

    [Fact]
    public async Task BalanceById_ShouldRejectTheEmptyIdentifier()
    {
        var validator = new GetInventoryBalanceByIdQueryValidator();

        ValidationResult result = await validator.ValidateAsync(new GetInventoryBalanceByIdQuery(Guid.Empty));

        result.Errors.ShouldContain(error => error.PropertyName == nameof(GetInventoryBalanceByIdQuery.BalanceId));
    }

    [Fact]
    public async Task BalanceById_ShouldAcceptAKnownIdentifier()
    {
        var validator = new GetInventoryBalanceByIdQueryValidator();

        ValidationResult result = await validator.ValidateAsync(
            new GetInventoryBalanceByIdQuery(Guid.NewGuid()));

        result.IsValid.ShouldBeTrue();
    }
}
