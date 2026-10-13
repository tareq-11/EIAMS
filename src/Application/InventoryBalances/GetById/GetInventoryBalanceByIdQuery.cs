using Application.Abstractions.Messaging;
using Application.InventoryBalances.GetList;

namespace Application.InventoryBalances.GetById;

public sealed record GetInventoryBalanceByIdQuery(Guid BalanceId) : IQuery<InventoryBalanceResponse>;