using System.Globalization;
using System.Text;

namespace ManufacturingWorks.SharedKernel;

public static class CsvFormat
{
    public const string ContentType = "text/csv; charset=utf-8";

    public static string Cell(string? value)
    {
        var safe = value ?? "";

        if (safe.Length > 0 && (safe[0] == '=' || safe[0] == '+' || safe[0] == '@'))
        {
            safe = "'" + safe;
        }

        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    public static string Row(IEnumerable<string?> values) =>
        string.Join(',', values.Select(Cell));

    public static string Build(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string?>> rows)
    {
        var builder = new StringBuilder();
        builder.Append('\uFEFF');
        builder.Append(Row(headers));

        foreach (var row in rows)
        {
            builder.Append('\n');
            builder.Append(Row(row));
        }

        return builder.ToString();
    }

    public static string FileName(string prefix, string extension, DateTimeOffset timestamp) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{prefix}-{timestamp:yyyyMMdd-HHmmss}.{extension}");
}
