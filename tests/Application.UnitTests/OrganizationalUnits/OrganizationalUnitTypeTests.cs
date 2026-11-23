using Domain.OrganizationalUnits;

namespace Application.UnitTests.OrganizationalUnits;

public sealed class OrganizationalUnitTypeTests
{
    [Theory]
    [InlineData("قطاع", OrganizationalUnitType.Sector)]
    [InlineData("مديرية", OrganizationalUnitType.Directorate)]
    [InlineData("إدارة", OrganizationalUnitType.Department)]
    [InlineData("قسم", OrganizationalUnitType.Division)]
    [InlineData("شعبة", OrganizationalUnitType.Section)]
    [InlineData("مكتب", OrganizationalUnitType.Office)]
    public void TryParse_Should_Accept_Every_Approved_Arabic_Value(string arabic, OrganizationalUnitType expected)
    {
        OrganizationalUnitTypes.TryParse(arabic, out OrganizationalUnitType parsed).ShouldBeTrue();

        parsed.ShouldBe(expected);
        OrganizationalUnitTypes.ToArabic(parsed).ShouldBe(arabic);
    }

    [Theory]
    [InlineData("Department")]
    [InlineData("division")]
    [InlineData("ادارة")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("قسم إداري")]
    public void TryParse_Should_Reject_Any_Unapproved_Value_Without_Fallback(string value)
    {
        OrganizationalUnitTypes.TryParse(value, out _).ShouldBeFalse();
    }

    [Fact]
    public void FromArabic_Should_Throw_On_An_Unapproved_Value()
    {
        bool threw = false;

        try
        {
            OrganizationalUnitTypes.FromArabic("Department");
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        threw.ShouldBeTrue();
    }

    [Fact]
    public void The_Catalog_Should_Expose_The_Six_Values_In_Descending_Order()
    {
        OrganizationalUnitTypes.ArabicValues.ShouldBe(new List<string> { "قطاع", "مديرية", "إدارة", "قسم", "شعبة", "مكتب" });
        OrganizationalUnitTypes.Ordered.ShouldBe(new List<OrganizationalUnitType>
        {
            OrganizationalUnitType.Sector,
            OrganizationalUnitType.Directorate,
            OrganizationalUnitType.Department,
            OrganizationalUnitType.Division,
            OrganizationalUnitType.Section,
            OrganizationalUnitType.Office
        });
    }

    [Fact]
    public void Rank_Should_Order_The_Types_From_The_Highest_To_The_Lowest()
    {
        OrganizationalUnitTypes.Rank(OrganizationalUnitType.Sector)
            .ShouldBeLessThan(OrganizationalUnitTypes.Rank(OrganizationalUnitType.Directorate));
        OrganizationalUnitTypes.Rank(OrganizationalUnitType.Office)
            .ShouldBeGreaterThan(OrganizationalUnitTypes.Rank(OrganizationalUnitType.Section));
    }

    [Theory]
    [InlineData(OrganizationalUnitType.Sector, OrganizationalUnitType.Office, true)]
    [InlineData(OrganizationalUnitType.Sector, OrganizationalUnitType.Sector, false)]
    [InlineData(OrganizationalUnitType.Office, OrganizationalUnitType.Sector, false)]
    public void IsHigher_Should_Compare_Ranks_Only(OrganizationalUnitType parent, OrganizationalUnitType child, bool expected)
    {
        OrganizationalUnitTypes.IsHigher(parent, child).ShouldBe(expected);
    }
}
