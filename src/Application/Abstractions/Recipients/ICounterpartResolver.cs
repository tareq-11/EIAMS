using Application.Abstractions.Pagination;
using Domain.Common;
using Domain.Custodies;
using SharedKernel;
using System.Text.Json.Serialization;

namespace Application.Abstractions.Recipients;

public interface ICounterpartResolver
{
    Task<CounterpartResolution?> ResolveAsync(
        PartyType type,
        Guid id,
        CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<CounterpartReference, CounterpartResolution>> ResolveManyAsync(
        IReadOnlyCollection<CounterpartReference> counterparts,
        CancellationToken cancellationToken);

    Task<Result<CounterpartResolution>> ValidateForWriteAsync(
        Guid userId,
        PartyType type,
        Guid id,
        CustodyKind? custodyKind,
        CancellationToken cancellationToken);

    Task<PagedResult<CounterpartResolution>> SearchActiveAsync(
        Guid userId,
        string? search,
        OperationType operation,
        PartyType? type,
        int page,
        int pageSize,
        CancellationToken cancellationToken);
}

public readonly record struct CounterpartReference(PartyType Type, Guid Id);

public sealed record CounterpartResolution(
    [property: JsonConverter(typeof(JsonStringEnumConverter<PartyType>))] PartyType Type,
    Guid Id,
    string DisplayName,
    string? SecondaryLabelAr,
    [property: JsonConverter(typeof(JsonStringEnumConverter<Status>))] Status Status);

public static class CounterpartErrors
{
    public static readonly Error TypeInvalid = Error.Problem(
        "Counterparts.TypeInvalid", "نوع الجهة المحددة غير صالح.");

    public static Error NotFound(PartyType type, Guid id) => Error.NotFound(
        "Counterparts.NotFound", "لم يتم العثور على الجهة المحددة.",
        new { type = type.ToString(), id });

    public static Error Inactive(PartyType type, Guid id) => Error.Problem(
        "Counterparts.Inactive", "الجهة المحددة غير نشطة.",
        new { type = type.ToString(), id });

    public static readonly Error OutsideScope = Error.Forbidden(
        "Counterparts.OutsideScope", "الجهة المحددة خارج نطاق صلاحيتك.");

    public static readonly Error PersonalRequiresEmployee = Error.Problem(
        "Counterparts.PersonalRequiresEmployee", "العهدة الشخصية تتطلب جهة من نوع موظف.");

    public static readonly Error OperationalRequiresNonEmployee = Error.Problem(
        "Counterparts.OperationalRequiresNonEmployee",
        "العهدة التشغيلية تتطلب جهة من نوع وحدة تنظيمية أو موقع أو جهة خارجية.");
}
