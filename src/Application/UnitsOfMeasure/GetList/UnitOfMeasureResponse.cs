using Domain.Common;

namespace Application.UnitsOfMeasure.GetList;

public sealed class UnitOfMeasureResponse
{
    public Guid Id { get; init; }

    public string Name { get; init; }

    public string Symbol { get; init; }

    public string UnitType { get; init; }

    /// <summary>
    /// The lifecycle state BY NAME, matching every other catalog response.
    ///
    /// Declaring this as the `Status` enum made it the only catalog DTO that
    /// serialised the state as an ordinal. The list is emitted through
    /// `Results.Ok`, which serialises with the minimal-API `JsonOptions` rather
    /// than the MVC options the global `JsonStringEnumConverter` is registered
    /// on, so the property came out as `0` while domains, categories, families
    /// and materials all came out as `"Active"`. A client reading the enum by
    /// name therefore saw no unit as active: every unit failed an
    /// `=== 'Active'` test, which emptied every unit picker and left material
    /// creation and unit conversions unreachable.
    ///
    /// The same trap is documented by `UserSessionResponse`, which carries a
    /// per-property converter for exactly this reason. Typing the property as
    /// `string` and projecting with `ToString()` is what every other catalog
    /// response does, so this matches the surrounding code rather than
    /// introducing a second mechanism.
    /// </summary>
    public string Status { get; init; }
}
