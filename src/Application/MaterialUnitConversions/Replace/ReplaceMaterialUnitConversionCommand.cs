using Application.Abstractions.Messaging;

namespace Application.MaterialUnitConversions.Replace;

public sealed record ReplaceMaterialUnitConversionCommand(
    Guid MaterialId,
    Guid ConversionId,
    decimal Factor,
    int ExpectedRowVersion) : ICommand<Guid>;
