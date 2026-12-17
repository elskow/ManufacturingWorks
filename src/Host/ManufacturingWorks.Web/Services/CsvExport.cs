using System.Text;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Services;

public static class CsvExport
{
    public static async Task DownloadAsync(
        IJSRuntime js,
        string namePrefix,
        IReadOnlyList<string> headers,
        IEnumerable<IReadOnlyList<string>> rows)
    {
        var fileName = $"{namePrefix}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";
        await js.InvokeVoidAsync("mwShell.downloadText", fileName, Build(headers, rows), "text/csv;charset=utf-8");
    }
    public static string Build(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows)
    {
        var builder = new StringBuilder();
        builder.Append((char)0xFEFF);
        AppendRow(builder, headers);

        foreach (var row in rows)
        {
            AppendRow(builder, row);
        }

        return builder.ToString();
    }

    private static void AppendRow(StringBuilder builder, IEnumerable<string> values) =>
        builder.AppendLine(string.Join(",", values.Select(Cell)));

    private static string Cell(string value)
    {
        var safe = value ?? string.Empty;

        if (safe.Length > 0 && (safe[0] == '=' || safe[0] == '+' || safe[0] == (char)64))
        {
            safe = "'" + safe;
        }

        var quote = ((char)34).ToString();
        return quote + safe.Replace(quote, quote + quote) + quote;
    }
}
