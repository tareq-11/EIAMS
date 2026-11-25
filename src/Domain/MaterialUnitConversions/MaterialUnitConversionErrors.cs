using SharedKernel;

namespace Domain.MaterialUnitConversions;

public static class MaterialUnitConversionErrors
{
    public static Error NotFound(Guid conversionId) => Error.NotFound(
        "MaterialUnitConversions.NotFound",
        $"The material unit conversion with the Id = '{conversionId}' was not found");

    public static Error MaterialNotFound(Guid materialId) => Error.NotFound(
        "MaterialUnitConversions.MaterialNotFound",
        $"The material with the Id = '{materialId}' was not found");

    public static Error UnitNotFound(Guid unitId) => Error.NotFound(
        "MaterialUnitConversions.UnitNotFound",
        $"The unit of measure with the Id = '{unitId}' was not found");

    public static Error UnitNotActive(Guid unitId) => Error.Problem(
        "MaterialUnitConversions.UnitNotActive",
        $"The unit of measure with the Id = '{unitId}' is inactive.");

    public static readonly Error BaseUnitMismatch = Error.Problem(
        "MaterialUnitConversions.BaseUnitMismatch",
        "The target unit must be the material's base unit");

    public static readonly Error FactorMustBePositive = Error.Problem(
        "MaterialUnitConversions.FactorMustBePositive",
        "Conversion factor must be greater than zero");

    public static readonly Error SameUnit = Error.Problem(
        "MaterialUnitConversions.SameUnit",
        "The source unit must be different from the base unit");

    public static readonly Error UnitTypeMismatch = Error.Problem(
        "MaterialUnitConversions.UnitTypeMismatch",
        "The source and base units must have the same unit type");

    public static readonly Error AlreadyExists = Error.Conflict(
        "MaterialUnitConversions.AlreadyExists",
        "A conversion from this unit already exists for the material");

    public static Error Archived(Guid conversionId) => Error.Conflict(
        "MaterialUnitConversions.Archived",
        $"The material unit conversion '{conversionId}' is archived and cannot be used or changed.",
        new { conversion_id = conversionId });

    public static Error RowVersionMismatch(Guid conversionId, int expectedVersion, int? currentVersion) =>
        Error.Conflict(
            "MaterialUnitConversions.RowVersionMismatch",
            "The material unit conversion changed since it was read. Refresh it and retry.",
            new { conversion_id = conversionId, expected_row_version = expectedVersion, current_row_version = currentVersion });

    public static Error ProvenanceInUse(Guid conversionId) => Error.Conflict(
        "MaterialUnitConversions.ProvenanceInUse",
        $"The material unit conversion with the Id = '{conversionId}' is already part of the provenance of an operational document and can no longer be changed or removed",
        new { conversion_id = conversionId });

    public static readonly Error Forbidden = Error.Forbidden(
        "MaterialUnitConversions.Forbidden",
        "You are not authorized to manage material unit conversions.");
}
