using System.Globalization;

namespace ManufacturingWorks.Web.Services;

internal static class SheetInputs
{
    internal static string Quantity(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    internal static bool TryQuantity(string? raw, out decimal value) =>
        decimal.TryParse(raw?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out value) && value > 0;

    internal static bool TryDate(string? raw, out DateOnly value) =>
        DateOnly.TryParseExact(raw?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);

    internal static string NewKey(string kind) => $"flow:{kind}:{Guid.NewGuid():N}:1";
}
