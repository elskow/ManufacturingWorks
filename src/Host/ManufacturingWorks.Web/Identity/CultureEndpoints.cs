using Microsoft.AspNetCore.Localization;

namespace ManufacturingWorks.Web.Identity;

internal static class CultureEndpoints
{
    private static readonly string[] SupportedCultures = ["id-ID", "en-US"];

    internal static IEndpointRouteBuilder MapCultureEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/culture/set", (
            HttpContext http,
            string? culture,
            string? returnUrl) =>
        {
            var selected = SupportedCultures
                .FirstOrDefault(candidate => string.Equals(candidate, culture?.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? "id-ID";

            http.Response.Cookies.Append(
                CookieRequestCultureProvider.DefaultCookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(selected)),
                new CookieOptions
                {
                    Expires = DateTimeOffset.UtcNow.AddYears(1),
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = http.Request.IsHttps,
                    Path = "/",
                });

            return Results.Redirect(LocalReturnUrl(returnUrl) ?? "/");
        }).AllowAnonymous();

        return app;
    }

    private static string? LocalReturnUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();

        return trimmed.StartsWith('/') && !trimmed.StartsWith("//") && !trimmed.StartsWith("/\\")
            && Uri.TryCreate(trimmed, UriKind.Relative, out _)
            ? trimmed
            : null;
    }
}
