using System.Globalization;

namespace ManufacturingWorks.Web.Services;

public static class Display
{
    private const char GroupSentinel = '\u0001';
    private const char DecimalSentinel = '\u0002';

    private static readonly Dictionary<string, MoneyFormat> MoneyFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        ["IDR"] = new("Rp", '.', ',', 2),
        ["SGD"] = new("S$", ',', '.', 2),
        ["USD"] = new("$", ',', '.', 2),
        ["EUR"] = new("€", '.', ',', 2),
        ["GBP"] = new("£", ',', '.', 2),
        ["JPY"] = new("¥", ',', '.', 0),
        ["CNY"] = new("CN¥", ',', '.', 2),
        ["AUD"] = new("A$", ',', '.', 2),
    };

    public static string Quantity(QuantityValue quantity) =>
        $"{FormatDecimal(quantity.Amount, "#,##0.######")} {quantity.Uom}";

    public static string Number(decimal amount) => FormatDecimal(amount, "#,##0.###");

    public static string Money(MoneyValue money) => Money(money.AmountValue, money.Currency);

    public static string Money(decimal amount, string currency)
    {
        if (string.IsNullOrWhiteSpace(currency) || !MoneyFormats.TryGetValue(currency, out var format))
        {
            return $"{FormatDecimal(amount, "N2")} {currency}";
        }

        var sign = amount < 0 ? "-" : "";

        return $"{sign}{format.Symbol}{FormatMagnitude(amount, format)}";
    }

    public static string AmountInput(decimal amount, string currency)
    {
        if (string.IsNullOrWhiteSpace(currency) || !MoneyFormats.TryGetValue(currency, out var format))
        {
            return FormatDecimal(amount, "N2");
        }

        var sign = amount < 0 ? "-" : "";

        return $"{sign}{FormatMagnitude(amount, format)}";
    }

    public static bool TryParseAmountInput(string? raw, string? currency, out decimal value)
    {
        value = 0;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var text = raw.Trim();
        var negative = false;

        if (text[0] == '-')
        {
            negative = true;
            text = text[1..].Trim();
        }
        else if (text[0] == '+')
        {
            text = text[1..].Trim();
        }

        if (text.Length == 0)
        {
            return false;
        }

        MoneyFormat? format = null;
        var hasFormat = !string.IsNullOrWhiteSpace(currency) && MoneyFormats.TryGetValue(currency, out format);
        var groupChar = hasFormat ? format!.Group : ',';
        var decimalChar = hasFormat ? format!.Decimal : '.';

        if (text.Any(c => !char.IsDigit(c) && c != groupChar && c != decimalChar && c != '.' && c != ','))
        {
            return false;
        }

        if (!text.Any(char.IsDigit))
        {
            return false;
        }

        var hasGroup = text.Contains(groupChar);
        var hasDecimal = text.Contains(decimalChar);
        string normalized;

        if (hasGroup && hasDecimal)
        {
            if (text.LastIndexOf(decimalChar) < text.LastIndexOf(groupChar))
            {
                (groupChar, decimalChar) = (decimalChar, groupChar);
            }

            normalized = text.Replace(groupChar.ToString(), "").Replace(decimalChar, '.');
        }
        else if (hasGroup)
        {
            if (IsGrouping(text, groupChar))
            {
                normalized = text.Replace(groupChar.ToString(), "");
            }
            else if (groupChar == '.')
            {
                normalized = text;
            }
            else
            {
                normalized = text.Replace(groupChar, '.');
            }
        }
        else if (hasDecimal)
        {
            normalized = text.Replace(decimalChar, '.');
        }
        else
        {
            normalized = text;
        }

        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        value = negative ? -parsed : parsed;
        return true;
    }

    private static string FormatMagnitude(decimal amount, MoneyFormat format) =>
        FormatDecimal(Math.Abs(amount), $"N{format.Decimals}")
            .Replace(',', GroupSentinel)
            .Replace('.', DecimalSentinel)
            .Replace(GroupSentinel, format.Group)
            .Replace(DecimalSentinel, format.Decimal);

    private static bool IsGrouping(string text, char separator)
    {
        var parts = text.Split(separator);

        return parts.Length > 1
            && parts[0].Length is >= 1 and <= 3
            && parts.All(part => part.Length > 0 && part.All(char.IsDigit))
            && parts.Skip(1).All(part => part.Length == 3);
    }

    private static string FormatDecimal(decimal amount, string format) =>
        amount.ToString(format, CultureInfo.InvariantCulture);

    private sealed record MoneyFormat(string Symbol, char Group, char Decimal, int Decimals);

    public static string Timestamp(DateTimeOffset? value) =>
        value is null ? "None" : value.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    public static string DateInZone(DateTimeOffset? value, string? timeZone)
    {
        if (value is null)
        {
            return "None";
        }

        if (!string.IsNullOrWhiteSpace(timeZone)
            && TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone))
        {
            return TimeZoneInfo.ConvertTime(value.Value, zone)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return value.Value.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static string TimestampInZone(DateTimeOffset? value, string? timeZone)
    {
        if (value is null)
        {
            return "None";
        }

        if (!string.IsNullOrWhiteSpace(timeZone)
            && TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone))
        {
            return TimeZoneInfo.ConvertTime(value.Value, zone)
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        return value.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
    }

    public static string TimestampInZoneWithOffset(DateTimeOffset? value, string? timeZone)
    {
        if (value is null)
        {
            return "None";
        }

        if (!string.IsNullOrWhiteSpace(timeZone)
            && TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone))
        {
            var converted = TimeZoneInfo.ConvertTime(value.Value, zone);
            var offset = zone.GetUtcOffset(value.Value);
            var sign = offset < TimeSpan.Zero ? "-" : "+";

            return $"{converted.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC{sign}{offset.Duration():hh\\:mm}";
        }

        return value.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
    }

    public static string Text(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "None" : value;

    public static string Label(string value) =>
        string.Join(' ', value.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));

    public static string ProblemTitle(ApiProblem problem) => problem.Code == "WEB_VALIDATION_FAILED"
        ? "Check these fields"
        : problem.Status switch
    {
        0 => "We can't reach the server right now",
        400 => "Some of the information needs another look",
        401 => "Your session has ended",
        403 => "You don't have access to this",
        404 => "We couldn't find what you asked for",
        409 or 412 => "This can't be saved as it is",
        413 => "That file is too large",
        422 => "Please check the highlighted fields",
        429 => "Too many requests — please wait a moment",
        >= 500 => "Something went wrong on our side",
        _ => "Something didn't work"
    };

    private const string BadgeDot =
        "before:content-[''] before:inline-block before:size-1.5 before:rounded-full before:bg-current before:mr-1";

    public static string BadgeTone(string status) =>
        status switch
        {
            "active" or "available" or "posted" or "received" or "completed"
                or "fully_received" or "delivered" or "invoiced" or "fully_invoiced"
                or "paid" or "settled" or "reconciled" or "matched" or "passed"
                or "counted" or "closed" or "ok" or "accepted" or "consumed" => "ok",
            "confirmed" or "approved" or "issued" or "released" or "reserved"
                or "planned" or "in_progress" or "open" or "authorized" => "info",
            "submitted" or "pending" or "pending_approval" or "partially_reserved"
                or "partially_received" or "partially_delivered" or "partially_invoiced"
                or "partially_paid" or "on_hold" or "quality_hold" or "blocked"
                or "in_transit" or "expired" => "warn",
            "cancelled" or "rejected" or "failed" or "scrap" or "reversed"
                or "voided" or "unmatched" or "overdue" or "suspended" => "danger",
            _ => "muted"
        };

    public static string BadgeClass(string status) => BadgeToneClass(BadgeTone(status));

    public static int StatusRank(string status) =>
        status switch
        {
            "draft" => 0,
            "planned" => 1,
            "submitted" or "pending_approval" => 2,
            "pending" => 3,
            "confirmed" or "approved" => 4,
            "released" or "reserved" or "issued" or "authorized" => 5,
            "open" => 6,
            "in_progress" or "partially_reserved" or "partially_received"
                or "partially_delivered" or "partially_invoiced" or "partially_paid"
                or "in_transit" => 7,
            "received" or "completed" or "delivered" or "invoiced" or "posted"
                or "paid" or "settled" or "matched" or "passed" or "consumed" => 8,
            "closed" => 9,
            "on_hold" or "quality_hold" or "blocked" => 10,
            "cancelled" or "rejected" or "failed" or "reversed" => 11,
            _ => 50
        };

    public static string BadgeToneClass(string tone) => tone switch
    {
        "ok" => $"border-success-line! bg-success-bg! text-success! {BadgeDot}",
        "info" => $"border-accent! bg-accent-soft! text-accent-hover! {BadgeDot}",
        "warn" => $"border-warn-line! bg-warn-bg! text-warn-text! {BadgeDot}",
        "danger" => $"border-danger-line! bg-danger-bg! text-danger-text! {BadgeDot}",
        _ => $"border-line-strong! bg-surface-2! text-muted! {BadgeDot}"
    };

    public static string StatusDotClass(string status) =>
        BadgeTone(status) switch
        {
            "ok" => "bg-success",
            "info" => "bg-accent",
            "warn" => "bg-warn",
            "danger" => "bg-danger",
            _ => "bg-muted"
        };
}
