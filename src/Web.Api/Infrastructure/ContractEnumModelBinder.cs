using Application.Abstractions.Sorting;
using Application.InventoryBalances.GetList;
using Application.StockMovements.GetList;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Web.Api.Infrastructure;

/// <summary>
/// Binds one contract sort enum from a query value with the application's own rule instead of
/// MVC's default enum binding. MVC also accepts a lower-case member name and an ordinal, so
/// <c>?sortBy=postedat</c> and <c>?sortBy=0</c> would silently order by a field the caller never
/// named; D-INV-READ-01 requires the exact member name and a 400 for anything else, which is the
/// rule <see cref="SortValue{TEnum}"/> already applies to every other contract value.
/// </summary>
internal sealed class ContractEnumModelBinder<TEnum> : IModelBinder
    where TEnum : struct, Enum
{
    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        string? raw = bindingContext.ValueProvider
            .GetValue(bindingContext.ModelName)
            .FirstOrDefault();

        var bound = SortValue<TEnum>.FromQuery(raw);

        if (bound.IsMalformed)
        {
            bindingContext.ModelState.TryAddModelError(
                bindingContext.ModelName,
                $"{bindingContext.ModelName} is not a supported contract value.");

            return Task.CompletedTask;
        }

        bindingContext.Result = ModelBindingResult.Success(bound.Value);

        return Task.CompletedTask;
    }
}

/// <summary>
/// Claims the contract sort enums for <see cref="ContractEnumModelBinder{TEnum}"/>. Only the
/// nullable enum form is claimed: an omitted value binds to null, and every other enum keeps
/// MVC's own binding.
/// shortcut: a new contract sort enum must be added to this list, or it binds with MVC's
/// lenient rule instead of the strict one.
/// </summary>
internal sealed class ContractEnumModelBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
    {
        Type? enumType = Nullable.GetUnderlyingType(context.Metadata.ModelType);

        if (enumType is null)
        {
            return null;
        }

        if (enumType == typeof(InventoryBalanceSortField))
        {
            return new ContractEnumModelBinder<InventoryBalanceSortField>();
        }

        if (enumType == typeof(StockMovementSortField))
        {
            return new ContractEnumModelBinder<StockMovementSortField>();
        }

        if (enumType == typeof(SortDirection))
        {
            return new ContractEnumModelBinder<SortDirection>();
        }

        return null;
    }
}
