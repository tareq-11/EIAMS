namespace Application.Abstractions.Sorting;

/// <summary>
/// Outcome of binding one contract enum from a raw query value. A supplied value that is not an
/// exact member name is <see cref="IsMalformed"/> so the transport rejects it with 400 instead of
/// silently substituting the operation default.
/// </summary>
public readonly record struct SortValue<TEnum>(TEnum? Value, bool IsMalformed)
    where TEnum : struct, Enum
{
    public static SortValue<TEnum> FromQuery(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new SortValue<TEnum>(null, false);
        }

        // TryParse also accepts ordinals and comma-separated lists, so a defined value is only a
        // contract value when the raw text is the member name itself.
        return Enum.TryParse(raw, false, out TEnum parsed) &&
            Enum.IsDefined(parsed) &&
            parsed.ToString() == raw
            ? new SortValue<TEnum>(parsed, false)
            : new SortValue<TEnum>(null, true);
    }
}