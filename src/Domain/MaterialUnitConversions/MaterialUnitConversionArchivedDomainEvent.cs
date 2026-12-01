using SharedKernel;

namespace Domain.MaterialUnitConversions;

public sealed record MaterialUnitConversionArchivedDomainEvent(Guid ConversionId, Guid MaterialId) : IDomainEvent;
