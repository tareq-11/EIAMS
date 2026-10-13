using Application.Abstractions.Sorting;
using SortDirection = Application.Abstractions.Sorting.SortDirection;

namespace Application.UnitTests.Sorting;

public sealed class SortValueTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FromQuery_ShouldTreatAnOmittedValueAsAbsent(string? raw)
    {
        var value = SortValue<SortDirection>.FromQuery(raw);

        value.Value.ShouldBeNull();
        value.IsMalformed.ShouldBeFalse();
    }

    [Theory]
    [InlineData("Ascending", SortDirection.Ascending)]
    [InlineData("Descending", SortDirection.Descending)]
    public void FromQuery_ShouldBindEveryContractMemberName(string raw, SortDirection expected)
    {
        var value = SortValue<SortDirection>.FromQuery(raw);

        value.Value.ShouldBe(expected);
        value.IsMalformed.ShouldBeFalse();
    }

    [Theory]
    [InlineData("ascending")]
    [InlineData("DESCENDING")]
    [InlineData("asc")]
    [InlineData("1")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("Ascending,Descending")]
    [InlineData("posted_at")]
    public void FromQuery_ShouldRejectAnythingOutsideTheExactContractVocabulary(string raw)
    {
        var value = SortValue<SortDirection>.FromQuery(raw);

        value.Value.ShouldBeNull();
        value.IsMalformed.ShouldBeTrue();
    }
}
