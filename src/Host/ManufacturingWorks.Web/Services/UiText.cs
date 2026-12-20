using ManufacturingWorks.Web.Resources;
using Microsoft.Extensions.Localization;

namespace ManufacturingWorks.Web.Services;

public static class UiText
{
    public static string T(IStringLocalizer<AppStrings> localizer, string key)
    {
        var value = localizer[key];

        if (value.ResourceNotFound)
        {
            throw new InvalidOperationException($"Missing UI string '{key}' in the en-US resources.");
        }

        return value.Value;
    }
}
