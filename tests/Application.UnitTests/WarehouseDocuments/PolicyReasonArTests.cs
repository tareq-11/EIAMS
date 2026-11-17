using Application.Abstractions.Policy;
using Shouldly;

namespace Application.UnitTests.WarehouseDocuments;

public sealed class PolicyReasonArTests
{
    [Theory]
    [InlineData("PERMISSION_DENIED")]
    [InlineData("STATE_NOT_ALLOWED")]
    [InlineData("STATE_OR_PERMISSION_NOT_ALLOWED")]
    [InlineData("SIGNED_ORIGINAL_MISSING")]
    [InlineData("INSUFFICIENT_QUANTITY")]
    public void For_ReturnsNonEmptyArabicForEveryMappedCode(string code)
    {
        string arabic = PolicyReasonAr.For(code);

        arabic.ShouldNotBeNullOrWhiteSpace();
        // Every served value must actually be Arabic, never English.
        arabic.Any(char.IsLetter).ShouldBeTrue();
        arabic.Any(char.IsAsciiLetter).ShouldBeFalse();
    }

    [Fact]
    public void For_ReturnsArabicFallbackForAnUnmappedCode()
    {
        string arabic = PolicyReasonAr.For("SOME_CODE_NOBODY_MAPPED_YET");

        arabic.ShouldBe(PolicyReasonAr.Unmapped);
        arabic.ShouldNotBeNullOrWhiteSpace();
        arabic.Any(char.IsAsciiLetter).ShouldBeFalse();
    }

    [Fact]
    public void For_ReturnsArabicFallbackForANullCode()
    {
        PolicyReasonAr.For(null).ShouldBe(PolicyReasonAr.Unmapped);
    }

    [Fact]
    public void For_IsCaseSensitiveSoAMachineCodeCannotSilentlyMissTheCatalogue()
    {
        PolicyReasonAr.For("permission_denied").ShouldBe(PolicyReasonAr.Unmapped);
    }

    [Fact]
    public void Catalogue_DistinctCodesMapToDistinctText()
    {
        PolicyReasonAr.For("PERMISSION_DENIED")
            .ShouldNotBe(PolicyReasonAr.For("STATE_NOT_ALLOWED"));
    }
}