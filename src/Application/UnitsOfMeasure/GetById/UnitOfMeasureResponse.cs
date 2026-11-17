using Domain.Common;

namespace Application.UnitsOfMeasure.GetById;

public sealed class UnitOfMeasureResponse
{
    public Guid Id { get; init; }

    public string Name { get; init; }

    public string Symbol { get; init; }

    public string UnitType { get; init; }

    /// <summary>
    /// The lifecycle state BY NAME, matching every other catalog response and
    /// the list projection in <c>Application.UnitsOfMeasure.GetList</c>.
    ///
    /// Typed as the `Status` enum this came out as the ordinal `0`, because the
    /// response is emitted through `Results.Ok` and therefore bypasses the MVC
    /// serializer options the global `JsonStringEnumConverter` is registered
    /// on. See the longer note on the list projection for the full mechanism.
    /// </summary>
    public string Status { get; init; }
}
