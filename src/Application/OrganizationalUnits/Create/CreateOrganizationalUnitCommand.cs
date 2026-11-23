using Application.Abstractions.Messaging;

namespace Application.OrganizationalUnits.Create;

public sealed record CreateOrganizationalUnitCommand(Guid SiteId, Guid? ParentId, string Name, string Code, string UnitType)
    : ICommand<Guid>;
