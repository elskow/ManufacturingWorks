using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Platform.Importing;

internal sealed record ParsedImport(string FileName, IReadOnlyList<ImportRow> Rows);

internal static class ImportCsv
{
    private const int MaximumFileName = 255;

    internal static async Task<(string FileName, string Text)> ReadAsync(
        HttpRequest request,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        if (request.HasFormContentType)
        {
            var form = await request.ReadFormAsync(cancellationToken);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault()
                ?? throw InvalidFile("A CSV file is required.", "file");

            if (file.Length > maxBytes)
            {
                throw TooLarge(maxBytes);
            }

            await using var stream = file.OpenReadStream();
            return (
                NormalizeFileName(file.FileName, "import.csv"),
                await ReadTextAsync(stream, maxBytes, cancellationToken));
        }

        var contentType = request.ContentType?.Split(';', 2)[0].Trim().ToLowerInvariant();

        if (contentType is not ("text/csv" or "application/csv" or "text/plain"))
        {
            throw InvalidFile("Send the CSV as text/csv or as multipart/form-data with a file field.", "file");
        }

        return ("import.csv", await ReadTextAsync(request.Body, maxBytes, cancellationToken));
    }

    internal static ParsedImport Parse(
        string text,
        string fileName,
        IBulkImportHandler handler)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw InvalidFile("The CSV file is empty.", "file");
        }

        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        var records = ReadRecords(text);
        var headerRecord = records.FirstOrDefault()
            ?? throw InvalidFile("The CSV file has no header row.", "file");
        var headers = headerRecord.Select(value => value.Trim()).ToList();

        if (headers.Any(string.IsNullOrWhiteSpace))
        {
            throw InvalidFile("Every CSV column needs a header.", "header");
        }

        var duplicateHeader = headers.GroupBy(value => value, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicateHeader is not null)
        {
            throw InvalidFile($"The CSV repeats the column {duplicateHeader.Key}.", duplicateHeader.Key);
        }

        var known = new HashSet<string>(handler.Columns, StringComparer.OrdinalIgnoreCase);
        var unknown = headers.Where(header => !known.Contains(header)).ToArray();

        if (unknown.Length > 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_IMPORT_FILE_INVALID,
                $"Unknown CSV columns: {string.Join(", ", unknown)}.",
                new Dictionary<string, string> { ["header"] = $"Allowed columns: {string.Join(", ", handler.Columns)}." });
        }

        var missing = handler.RequiredColumns
            .Where(required => !headers.Contains(required, StringComparer.OrdinalIgnoreCase))
            .ToArray();

        if (missing.Length > 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_IMPORT_FILE_INVALID,
                $"Missing required CSV columns: {string.Join(", ", missing)}.",
                new Dictionary<string, string> { ["header"] = $"Required columns: {string.Join(", ", handler.RequiredColumns)}." });
        }

        if (records.Count == 1)
        {
            throw InvalidFile("The CSV file has no data rows.", "file");
        }

        var rows = new List<ImportRow>(records.Count - 1);

        for (var index = 1; index < records.Count; index++)
        {
            var record = records[index];

            if (record.Count > headers.Count)
            {
                throw InvalidFile(
                    $"Row {index + 1} has more fields than the header declares.",
                    "row");
            }

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (var column = 0; column < headers.Count; column++)
            {
                values[headers[column]] = column < record.Count ? record[column] : "";
            }

            rows.Add(new ImportRow(index + 1, values));
        }

        return new ParsedImport(NormalizeFileName(fileName, "import.csv"), rows);
    }

    private static List<List<string>> ReadRecords(string text)
    {
        var records = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];

            if (inQuotes)
            {
                if (character == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"')
                    {
                        field.Append('"');
                        index++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(character);
                }

                continue;
            }

            switch (character)
            {
                case '"' when field.Length == 0:
                    inQuotes = true;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                case '\n':
                    if (character == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                    {
                        index++;
                    }

                    row.Add(field.ToString());
                    field.Clear();
                    AddRecord(records, row);
                    row = [];
                    break;
                default:
                    field.Append(character);
                    break;
            }
        }

        if (inQuotes)
        {
            throw InvalidFile("A quoted CSV field is not terminated.", "file");
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            AddRecord(records, row);
        }

        return records;
    }

    private static void AddRecord(List<List<string>> records, List<string> row)
    {
        if (row.Count == 1 && row[0].Length == 0)
        {
            return;
        }

        records.Add(row);
    }

    private static async Task<string> ReadTextAsync(Stream stream, long maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;

        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw TooLarge(maxBytes);
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(buffer.ToArray());
        }
        catch (DecoderFallbackException)
        {
            throw InvalidFile("The import file is not valid UTF-8.", "file");
        }
    }

    private static string NormalizeFileName(string? fileName, string fallback)
    {
        var normalized = Path.GetFileName(fileName?.Trim() ?? "");

        if (normalized.Length == 0)
        {
            normalized = fallback;
        }

        return normalized.Length > MaximumFileName ? normalized[..MaximumFileName] : normalized;
    }

    private static Rejection TooLarge(long maxBytes) =>
        new(
            RejectionCodes.PLATFORM_IMPORT_TOO_LARGE,
            $"The import exceeds the {maxBytes} byte limit.",
            new Dictionary<string, string> { ["file"] = $"At most {maxBytes} bytes." });

    private static Rejection InvalidFile(string message, string field) =>
        new(
            RejectionCodes.PLATFORM_IMPORT_FILE_INVALID,
            message,
            new Dictionary<string, string> { [field] = message });
}
