using Application.Abstractions.Messaging;
using Domain.Common;

namespace Application.InventoryCounts.UpdateFreezePolicy;

public sealed record UpdateFreezePolicyCommand(
    Guid CountId,
    FreezePolicy FreezePolicy,
    string? FreezePolicyReason,
    int ExpectedRowVersion) : ICommand;
