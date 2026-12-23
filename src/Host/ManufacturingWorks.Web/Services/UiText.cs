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
