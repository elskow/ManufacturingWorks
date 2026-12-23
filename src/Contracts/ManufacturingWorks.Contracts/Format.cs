using System.Globalization;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Contracts;

public static class Format
{
    public static string QuantityValue(decimal value) =>
        value.ToString("0.000000", CultureInfo.InvariantCulture);

    public static string MoneyValue(decimal value) =>
        value.ToString("0.0000", CultureInfo.InvariantCulture);

    public static QuantityView Quantity(decimal value, string uom) =>
        new(QuantityValue(value), uom);

    public static MoneyView Money(decimal value, string currency) =>
        new(MoneyValue(value), currency);

    public static string Text(string? value, string field, int maxLength, bool required) =>
        Text(value, field, maxLength, required, RejectionCodes.PLATFORM_SETTING_VALUE_INVALID);

    public static DateOnly BusinessDate(string timeZone, DateTimeOffset instant) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime)
            : DateOnly.FromDateTime(instant.UtcDateTime);

    public static DateTimeOffset ShelfLifeExpiry(string timeZone, DateOnly businessDate, int shelfLifeDays)
    {
        var localEnd = DateTime.SpecifyKind(
            businessDate.AddDays(shelfLifeDays).ToDateTime(new TimeOnly(23, 59, 59)),
            DateTimeKind.Unspecified);

        if (TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone))
        {
            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localEnd, zone), TimeSpan.Zero);
        }

        return new DateTimeOffset(DateTime.SpecifyKind(localEnd, DateTimeKind.Utc), TimeSpan.Zero);
    }

    public static string Text(string? value, string field, int maxLength, bool required, string code)
    {
        var text = value?.Trim() ?? "";

        if (required && text.Length == 0)
        {
            throw new Rejection(
                code,
                $"{field} is required.",
                new Dictionary<string, string> { [field] = "Required." });
        }

        if (text.Length > maxLength)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} may not exceed {maxLength} characters.",
                new Dictionary<string, string> { [field] = $"At most {maxLength} characters." });
        }

        return text;
    }

    public static void EnsureIdentifier(Guid value, string field)
    {
        if (value == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} is required.",
                new Dictionary<string, string> { [field] = "Required." });
        }
    }

    public static DateOnly EnsureDate(DateOnly? value, string field)
    {
        if (value is not { } date || date == default)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} is required.",
                new Dictionary<string, string> { [field] = "Required." });
        }

        return date;
    }

    public static string TrimTo(string value, int length) =>
        value.Length <= length ? value : value[..length];
}
