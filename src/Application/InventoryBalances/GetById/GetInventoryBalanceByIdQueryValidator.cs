using FluentValidation;

namespace Application.InventoryBalances.GetById;

public sealed class GetInventoryBalanceByIdQueryValidator : AbstractValidator<GetInventoryBalanceByIdQuery>
{
    public GetInventoryBalanceByIdQueryValidator()
    {
        RuleFor(query => query.BalanceId).NotEqual(Guid.Empty);
    }
}