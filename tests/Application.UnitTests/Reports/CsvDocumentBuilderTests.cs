using System.Text;
using Application.Reports.Csv;

namespace Application.UnitTests.Reports;

public sealed class CsvDocumentBuilderTests
{
    [Fact]
    public void Build_ShouldEmitBomCrLfEscapeRFCFieldsAndNeutralizeSpreadsheetFormulas()
    {
        IReadOnlyList<string> headers = ["Formula", "Whitespace", "Comma", "QuoteAndNewline", "Negative", "Null"];
        IReadOnlyList<string?> row = ["=1+2", " \t@SUM(A1)", "a,b", "say \"hi\"\nagain", "-12.50", null];

        byte[] bytes = CsvDocumentBuilder.Build(headers, [row]);
        bytes.Take(3).ShouldBe(new byte[] { 0xEF, 0xBB, 0xBF });
        string csv = Encoding.UTF8.GetString(bytes[3..]);

        csv.ShouldContain("\"'=1+2\"");
        csv.ShouldContain("\"' \t@SUM(A1)\"");
        csv.ShouldContain("\"a,b\"");
        csv.ShouldContain("\"say \"\"hi\"\"" + "\nagain\"");
        csv.ShouldContain("\"'-12.50\"");
        csv.ShouldContain(",\"\"\r\n");
        csv.ShouldEndWith("\r\n");
    }

    [Fact]
    public void Build_WithNoRows_ShouldReturnHeaderOnlyAndInvariantFormatting()
    {
        byte[] bytes = CsvDocumentBuilder.Build(["Quantity", "Date"], []);
        bytes.Take(3).ShouldBe(new byte[] { 0xEF, 0xBB, 0xBF });
        string csv = Encoding.UTF8.GetString(bytes[3..]);

        csv.ShouldBe("\"Quantity\",\"Date\"\r\n");
        CsvDocumentBuilder.FormatInvariant(-1234.5m).ShouldBe("-1234.5");
        CsvDocumentBuilder.FormatUtc(new DateTime(2026, 10, 28, 1, 2, 3, DateTimeKind.Utc))
            .ShouldBe("2026-10-28T01:02:03.0000000Z");
        CsvDocumentBuilder.FormatUtc((DateTime?)null).ShouldBeEmpty();
    }
}
