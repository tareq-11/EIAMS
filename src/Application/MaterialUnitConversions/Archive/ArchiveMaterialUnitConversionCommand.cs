using Application.Abstractions.Messaging;

namespace Application.MaterialUnitConversions.Archive;

public sealed record ArchiveMaterialUnitConversionCommand(
    Guid MaterialId,
    Guid ConversionId,
    int ExpectedRowVersion) : ICommand;
