using System.Collections;
using System.Globalization;
using System.Resources;
using ManufacturingWorks.Web.Resources;
using Microsoft.Extensions.Localization;

namespace ManufacturingWorks.Web.Services;

public static class UiText
{
    private static readonly ResourceManager Resources = new("ManufacturingWorks.Web.Resources.AppStrings", typeof(AppStrings).Assembly);
    private static readonly Lazy<Dictionary<string, string>> CanonicalKeys = new(BuildCanonicalKeys);

    internal static string? Resolve(string key)
    {
        var culture = CultureInfo.CurrentUICulture;
        var value = Resources.GetString(key, culture);

        if (value is not null)
        {
            return value;
        }

        return CanonicalKeys.Value.TryGetValue(key, out var canonical)
            ? Resources.GetString(canonical, culture)
            : null;
    }

    private static Dictionary<string, string> BuildCanonicalKeys()
    {
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (Resources.GetResourceSet(CultureInfo.InvariantCulture, true, false) is { } resources)
        {
            foreach (DictionaryEntry entry in resources)
            {
                if (entry.Key is string key && !keys.ContainsKey(key))
                {
                    keys[key] = key;
                }
            }
        }

        return keys;
    }

    public static string T(string key)
    {
        var culture = CultureInfo.CurrentUICulture;
        var value = Resolve(key);

        return value ?? throw new InvalidOperationException(
            $"Missing UI string '{key}' for culture '{culture.Name}' in AppStrings resources.");
    }

    public static string T(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, T(key), arguments);

    public static string T(IStringLocalizer<AppStrings> localizer, string key)
    {
        var value = localizer[key];

        if (value.ResourceNotFound)
        {
            throw new InvalidOperationException($"Missing UI string '{key}' in the selected culture resources.");
        }

        return value.Value;
    }

    public static string T(IStringLocalizer<AppStrings> localizer, string key, params object[] arguments)
    {
        var value = localizer[key, arguments];

        if (value.ResourceNotFound)
        {
            throw new InvalidOperationException($"Missing UI string '{key}' in the selected culture resources.");
        }

        return value.Value;
    }

    public static string ProblemTitle(IStringLocalizer<AppStrings> localizer, ApiProblem problem)
    {
        if (problem.Code == "WEB_VALIDATION_FAILED")
        {
            return T(localizer, "ProblemValidationTitle");
        }

        return problem.Status switch
        {
            0 => T(localizer, "ProblemUnreachable"),
            400 => T(localizer, "ProblemBadRequest"),
            401 => T(localizer, "ProblemUnauthorized"),
            403 => T(localizer, "ProblemForbidden"),
            404 => T(localizer, "ProblemNotFound"),
            409 or 412 => T(localizer, "ProblemConflict"),
            413 => T(localizer, "ProblemTooLarge"),
            422 => T(localizer, "ProblemUnprocessable"),
            429 => T(localizer, "ProblemRateLimited"),
            >= 500 => T(localizer, "ProblemServer"),
            _ => T(localizer, "ProblemGeneric"),
        };
    }
}
