using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;

namespace ManufacturingWorks.Web.Identity;

internal static class AuthEndpoints
{
    internal static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/auth/sign-in", async (
            HttpContext http,
            IAntiforgery antiforgery,
            WebSessionStore sessions,
            IHttpClientFactory clients) =>
        {
            if (!http.Request.HasFormContentType || !await HasValidAntiforgeryAsync(http, antiforgery))
            {
                return Results.BadRequest();
            }

            var form = await http.Request.ReadFormAsync();
            var email = form["email"].ToString().Trim();
            var password = form["password"].ToString();
            var totpCode = form["totpCode"].ToString().Trim();
            var tenantText = form["tenant"].ToString().Trim();
            var scopeText = form["scope"].ToString().Trim();
            var platformScope = string.Equals(scopeText, "platform", StringComparison.OrdinalIgnoreCase)
                || string.Equals(scopeText, "true", StringComparison.OrdinalIgnoreCase);
            var returnUrl = LocalReturnUrl(form["returnUrl"].ToString());

            if (email.Length == 0 || password.Length == 0)
            {
                return Results.Redirect(SignInUrl(
                    "WEB_CREDENTIALS_REQUIRED",
                    "Enter your email address and password.",
                    email,
                    tenantText,
                    returnUrl));
            }

            Guid? tenantId = null;

            if (!platformScope && tenantText.Length > 0)
            {
                if (!Guid.TryParse(tenantText, out var parsedTenant))
                {
                    return Results.Redirect(SignInUrl(
                        "WEB_TENANT_INVALID",
                        "The tenant identifier is not a GUID.",
                        email,
                        tenantText,
                        returnUrl));
                }

                tenantId = parsedTenant;
            }

            using var client = clients.CreateClient("auth");
            using var response = await client.PostAsJsonAsync(
                "sessions",
                new
                {
                    email,
                    password,
                    totpCode = totpCode.Length > 0 ? totpCode : null,
                    tenantId,
                    scope = platformScope ? "platform" : null
                },
                ApiJson.Options);

            if (!response.IsSuccessStatusCode)
            {
                var problem = await ReadProblemAsync(response);
                return Results.Redirect(SignInUrl(problem.Code, problem.Detail, email, tenantText, returnUrl));
            }

            var session = await response.Content.ReadFromJsonAsync<SessionResponse>(ApiJson.Options);

            if (session is null)
            {
                return Results.Redirect(SignInUrl(
                    "WEB_API_RESPONSE_INVALID",
                    "The API answered with a body this workspace cannot read.",
                    email,
                    tenantText,
                    returnUrl));
            }

            var platformSession = string.Equals(session.Scope, "platform", StringComparison.OrdinalIgnoreCase);

            if (session.TenantId is null && !platformSession)
            {
                return Results.Redirect(SignInUrl(
                    "WEB_TENANT_REQUIRED",
                    "This workspace signs in to a tenant. Enter the tenant identifier and try again.",
                    email,
                    tenantText,
                    returnUrl));
            }

            await EstablishSessionAsync(http, sessions, session, email);

            return Results.Redirect(returnUrl ?? (platformSession ? "/platform" : "/"));
        }).AllowAnonymous();

        app.MapGet("/auth/oidc/start", (
            HttpContext http,
            IConfiguration configuration,
            string? tenantId) =>
        {
            var apiBase = (configuration["ApiBaseUrl"] ?? "").TrimEnd('/');
            var target = $"{apiBase}/auth/oidc/login";

            if (Guid.TryParse(tenantId, out var parsedTenant))
            {
                target += $"?tenantId={parsedTenant}";
            }

            return Results.Redirect(target);
        }).AllowAnonymous();

        app.MapGet("/auth/oidc/complete", async (
            HttpContext http,
            WebSessionStore sessions,
            IHttpClientFactory clients,
            string? code) =>
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return Results.Redirect(SignInUrl("OIDC_FAILED", "Single sign-on failed.", "", "", null));
            }

            using var client = clients.CreateClient("auth");
            using var response = await client.PostAsJsonAsync("sessions/exchange", new { code }, ApiJson.Options);

            if (!response.IsSuccessStatusCode)
            {
                var problem = await ReadProblemAsync(response);
                return Results.Redirect(SignInUrl(problem.Code, problem.Detail, "", "", null));
            }

            var exchange = await response.Content.ReadFromJsonAsync<OidcExchangeResponse>(ApiJson.Options);

            if (exchange is null)
            {
                return Results.Redirect(SignInUrl(
                    "WEB_API_RESPONSE_INVALID",
                    "The API answered with a body this workspace cannot read.",
                    "",
                    "",
                    null));
            }

            await EstablishSessionAsync(http, sessions, exchange.Session, exchange.Email);

            var platformSession = string.Equals(exchange.Session.Scope, "platform", StringComparison.OrdinalIgnoreCase);
            return Results.Redirect(platformSession ? "/platform" : "/");
        }).AllowAnonymous();

        app.MapPost("/auth/sign-out", async (
            HttpContext http,
            IAntiforgery antiforgery,
            WebSessionStore sessions,
            IHttpClientFactory clients) =>
        {
            if (!http.Request.HasFormContentType || !await HasValidAntiforgeryAsync(http, antiforgery))
            {
                return Results.BadRequest();
            }

            if (Guid.TryParse(http.User.FindFirst("sid")?.Value, out var sid))
            {
                if (sessions.Find(sid) is { } session)
                {
                    await RevokeApiSessionAsync(clients, session.AccessToken);
                }

                sessions.Remove(sid);
            }

            await http.SignOutAsync("web");
            return Results.Redirect("/sign-in");
        }).RequireAuthorization();

        app.MapPost("/auth/accept-invitation", async (
            HttpContext http,
            IAntiforgery antiforgery,
            IHttpClientFactory clients) =>
        {
            if (!http.Request.HasFormContentType || !await HasValidAntiforgeryAsync(http, antiforgery))
            {
                return Results.BadRequest();
            }

            var form = await http.Request.ReadFormAsync();
            var invitationText = form["invitationId"].ToString().Trim();
            var token = form["token"].ToString().Trim();
            var password = form["password"].ToString();
            var confirm = form["confirm"].ToString();

            if (!Guid.TryParse(invitationText, out var invitationId))
            {
                return Results.Redirect(AcceptInvitationUrl(
                    null,
                    token,
                    "WEB_INVITATION_INVALID",
                    "The invitation link is not valid."));
            }

            if (password != confirm)
            {
                return Results.Redirect(AcceptInvitationUrl(
                    invitationId,
                    token,
                    "WEB_PASSWORD_MISMATCH",
                    "The password confirmation does not match."));
            }

            using var client = clients.CreateClient("auth");
            using var response = await client.PostAsJsonAsync(
                $"user-invitations/{invitationId}/accept",
                new { token, password },
                ApiJson.Options);

            if (!response.IsSuccessStatusCode)
            {
                var problem = await ReadProblemAsync(response);
                return Results.Redirect(AcceptInvitationUrl(invitationId, token, problem.Code, problem.Detail));
            }

            return Results.Redirect("/sign-in?notice=Account+created.+Sign+in+with+your+new+password.");
        }).AllowAnonymous();

        app.MapPost("/auth/password-reset/request", async (
            HttpContext http,
            IAntiforgery antiforgery,
            IHttpClientFactory clients) =>
        {
            if (!http.Request.HasFormContentType || !await HasValidAntiforgeryAsync(http, antiforgery))
            {
                return Results.BadRequest();
            }

            var form = await http.Request.ReadFormAsync();
            var email = form["email"].ToString().Trim();

            if (email.Length == 0)
            {
                return Results.Redirect(SignInUrl(
                    "WEB_EMAIL_REQUIRED",
                    "Enter the email address for your account.",
                    "",
                    "",
                    null,
                    "forgot"));
            }

            using var client = clients.CreateClient("auth");
            using var response = await client.PostAsJsonAsync(
                "auth/password-reset/request",
                new { email },
                ApiJson.Options);

            if (!response.IsSuccessStatusCode)
            {
                var problem = await ReadProblemAsync(response);
                return Results.Redirect(SignInUrl(problem.Code, problem.Detail, email, "", null, "forgot"));
            }

            return Results.Redirect(SignInNoticeUrl(
                "If an active account matches that email, we sent a password reset token. It expires in one hour.",
                email,
                "forgot"));
        }).AllowAnonymous();

        app.MapPost("/auth/password-reset/confirm", async (
            HttpContext http,
            IAntiforgery antiforgery,
            IHttpClientFactory clients) =>
        {
            if (!http.Request.HasFormContentType || !await HasValidAntiforgeryAsync(http, antiforgery))
            {
                return Results.BadRequest();
            }

            var form = await http.Request.ReadFormAsync();
            var email = form["email"].ToString().Trim();
            var token = form["token"].ToString().Trim();
            var newPassword = form["newPassword"].ToString();
            var confirm = form["confirm"].ToString();

            if (email.Length == 0 || token.Length == 0 || newPassword.Length == 0)
            {
                return Results.Redirect(SignInUrl(
                    "WEB_CREDENTIALS_REQUIRED",
                    "Enter your email address, reset token, and new password.",
                    email,
                    "",
                    null,
                    "reset"));
            }

            if (newPassword != confirm)
            {
                return Results.Redirect(SignInUrl(
                    "WEB_PASSWORD_MISMATCH",
                    "The password confirmation does not match.",
                    email,
                    "",
                    null,
                    "reset"));
            }

            using var client = clients.CreateClient("auth");
            using var response = await client.PostAsJsonAsync(
                "auth/password-reset/confirm",
                new { email, token, newPassword },
                ApiJson.Options);

            if (!response.IsSuccessStatusCode)
            {
                var problem = await ReadProblemAsync(response);
                return Results.Redirect(SignInUrl(problem.Code, problem.Detail, email, "", null, "reset"));
            }

            return Results.Redirect(SignInNoticeUrl(
                "Password updated. Sign in with your new password.",
                email));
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

        if (!trimmed.StartsWith('/') || trimmed.StartsWith("//") || trimmed.StartsWith("/\\"))
        {
            return null;
        }

        return Uri.TryCreate(trimmed, UriKind.Relative, out _) ? trimmed : null;
    }

    private static string SignInUrl(
        string code,
        string detail,
        string email,
        string tenant,
        string? returnUrl,
        string? mode = null)
    {
        var parts = new List<string>
    {
        "error=" + Uri.EscapeDataString(code),
        "detail=" + Uri.EscapeDataString(detail)
    };

        if (email.Length > 0)
        {
            parts.Add("email=" + Uri.EscapeDataString(email));
        }

        if (tenant.Length > 0)
        {
            parts.Add("tenant=" + Uri.EscapeDataString(tenant));
        }

        if (returnUrl is not null)
        {
            parts.Add("returnUrl=" + Uri.EscapeDataString(returnUrl));
        }

        if (mode is not null)
        {
            parts.Add("mode=" + Uri.EscapeDataString(mode));
        }

        return "/sign-in?" + string.Join("&", parts);
    }

    private static string SignInNoticeUrl(string notice, string email, string? mode = null)
    {
        var parts = new List<string>
        {
            "notice=" + Uri.EscapeDataString(notice)
        };

        if (email.Length > 0)
        {
            parts.Add("email=" + Uri.EscapeDataString(email));
        }

        if (mode is not null)
        {
            parts.Add("mode=" + Uri.EscapeDataString(mode));
        }

        return "/sign-in?" + string.Join("&", parts);
    }

    private static async Task<bool> HasValidAntiforgeryAsync(HttpContext http, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
    }

    private static string AcceptInvitationUrl(Guid? invitationId, string token, string code, string detail) =>
        "/accept-invitation"
        + $"?invitationId={invitationId?.ToString() ?? ""}"
        + $"&token={Uri.EscapeDataString(token)}"
        + $"&error={Uri.EscapeDataString(code)}"
        + $"&detail={Uri.EscapeDataString(detail)}";

    private static async Task EstablishSessionAsync(
        HttpContext http,
        WebSessionStore sessions,
        SessionResponse session,
        string email)
    {
        var sid = sessions.Create(session, email);

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("sid", sid.ToString()), new Claim("email", email) },
            "web"));

        await http.SignInAsync("web", principal, new AuthenticationProperties
        {
            IsPersistent = true,
            ExpiresUtc = DateTimeOffset.UtcNow.AddDays(7)
        });
    }

    private static async Task<(string Code, string Detail)> ReadProblemAsync(HttpResponseMessage response)
    {
        var fallback = $"HTTP_{(int)response.StatusCode}";

        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = document.RootElement;

            var code = root.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String
                ? codeElement.GetString() ?? fallback
                : fallback;

            var detail = root.TryGetProperty("detail", out var detailElement) && detailElement.ValueKind == JsonValueKind.String
                ? detailElement.GetString() ?? response.ReasonPhrase ?? "The request failed."
                : response.ReasonPhrase ?? "The request failed.";

            return (code, detail);
        }
        catch (JsonException)
        {
            return (fallback, response.ReasonPhrase ?? "The request failed.");
        }
    }

    private static async Task RevokeApiSessionAsync(IHttpClientFactory clients, string accessToken)
    {
        try
        {
            using var client = clients.CreateClient("auth");
            using var request = new HttpRequestMessage(HttpMethod.Delete, "sessions/current");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await client.SendAsync(request);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return;
        }
    }
}
