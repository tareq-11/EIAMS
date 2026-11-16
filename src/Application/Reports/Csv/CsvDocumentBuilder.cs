using System.Globalization;
using System.Text;

namespace Application.Reports.Csv;

public static class CsvDocumentBuilder
{
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    public static byte[] Build(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string?>> rows)
    {
        var builder = new StringBuilder();
        AppendRow(builder, headers);
        foreach (IReadOnlyList<string?> row in rows)
        {
            AppendRow(builder, row);
        }

        byte[] preamble = Utf8WithBom.GetPreamble();
        byte[] payload = Utf8WithBom.GetBytes(builder.ToString());
        byte[] content = new byte[preamble.Length + payload.Length];
        preamble.CopyTo(content, 0);
        payload.CopyTo(content, preamble.Length);
        return content;
    }

    public static string FormatInvariant(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    public static string FormatInvariant(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string FormatUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);

    public static string FormatUtc(DateTime? value) => value.HasValue ? FormatUtc(value.Value) : string.Empty;

    private static void AppendRow(StringBuilder builder, IReadOnlyList<string?> values)
    {
        for (int index = 0; index < values.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            string value = NeutralizeFormula(values[index] ?? string.Empty);
            builder.Append('"').Append(value.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
        }

        builder.Append("\r\n");
    }

    private static string NeutralizeFormula(string value)
    {
        int index = 0;
        while (index < value.Length && char.IsWhiteSpace(value[index]))
        {
            index++;
        }

        return index < value.Length && value[index] is '=' or '+' or '-' or '@'
            ? $"'{value}"
            : value;
    }
}
