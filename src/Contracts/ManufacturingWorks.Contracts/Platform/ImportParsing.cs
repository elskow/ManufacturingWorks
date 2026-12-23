using System.Globalization;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Contracts.Platform;

public static class ImportParsing
{
    public static Guid RequiredGuid(string? value, string field)
    {
        var text = value?.Trim() ?? "";

        if (!Guid.TryParse(text, out var id) || id == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} must be a valid identifier.",
                new Dictionary<string, string> { [field] = "A non-empty identifier." });
        }

        return id;
    }

    public static Guid? OptionalGuid(string? value, string field)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : RequiredGuid(text, field);
    }

    public static string RequiredText(string? value, string field, int maximumLength)
    {
        var text = value?.Trim() ?? "";

        if (text.Length is 0 || text.Length > maximumLength)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} is required and may not exceed {maximumLength} characters.",
                new Dictionary<string, string> { [field] = $"Required, at most {maximumLength} characters." });
        }

        return text;
    }

    public static string? OptionalText(string? value, string field, int maximumLength)
    {
        var text = value?.Trim();

        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > maximumLength)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} may not exceed {maximumLength} characters.",
                new Dictionary<string, string> { [field] = $"At most {maximumLength} characters." });
        }

        return text;
    }

    public static string RequiredCode(string? value, string field, int maximumLength = 32)
    {
        var code = RequiredText(value, field, maximumLength).ToUpperInvariant();

        if (code.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-')))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} uses letters, digits, dot, underscore, or hyphen.",
                new Dictionary<string, string> { [field] = "1 to 32 characters: A-Z, 0-9, dot, underscore, hyphen." });
        }

        return code;
    }

    public static string? OptionalCode(string? value, string field, int maximumLength = 32)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : RequiredCode(text, field, maximumLength);
    }

    public static decimal Decimal(string? value, string field)
    {
        var text = value?.Trim() ?? "";

        if (text.Length == 0
            || !decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} must be a number.",
                new Dictionary<string, string> { [field] = "A decimal number." });
        }

        return number;
    }

    public static int Int(string? value, string field)
    {
        var text = value?.Trim() ?? "";

        if (text.Length == 0
            || !int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} must be a whole number.",
                new Dictionary<string, string> { [field] = "A whole number." });
        }

        return number;
    }

    public static int? OptionalInt(string? value, string field)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : Int(text, field);
    }

    public static DateOnly Date(string? value, string field)
    {
        var text = value?.Trim() ?? "";

        if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} must be a yyyy-MM-dd date.",
                new Dictionary<string, string> { [field] = "yyyy-MM-dd." });
        }

        return date;
    }

    public static DateOnly? OptionalDate(string? value, string field)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : Date(text, field);
    }
}
