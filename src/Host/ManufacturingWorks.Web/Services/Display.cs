using System.Globalization;

namespace ManufacturingWorks.Web.Services;

public static class Display
{
    public static string Quantity(QuantityValue quantity) =>
        $"{quantity.Amount.ToString("0.######", CultureInfo.InvariantCulture)} {quantity.Uom}";

    public static string Money(MoneyValue money) =>
        $"{money.AmountValue.ToString("0.0000", CultureInfo.InvariantCulture)} {money.Currency}";

    public static string Timestamp(DateTimeOffset? value) =>
        value is null ? "None" : value.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static string Text(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "None" : value;

    public static string Label(string value) =>
        string.Join(' ', value.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));

    public static string BadgeClass(string status) =>
        status is "active" or "available" or "posted" or "received" or "completed" ? "badge-ok"
        : status is "inactive" or "scrap" ? "badge-muted"
        : status is "quality_hold" or "blocked" or "in_transit" ? "badge-warn"
        : "badge-muted";
}
