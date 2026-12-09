using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Web.Components;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;

var builder = WebApplication.CreateBuilder(args);

var apiBaseUrl = new Uri(
    (builder.Configuration["Api:BaseUrl"] ?? "http://127.0.0.1:5099").TrimEnd('/') + "/api/v1/");

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<WebSessionStore>();
builder.Services.AddScoped<SessionStore>();
builder.Services.AddHttpClient<ApiClient>(client =>
{
    client.BaseAddress = apiBaseUrl;
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddHttpClient("auth", client =>
{
    client.BaseAddress = apiBaseUrl;
    client.Timeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddAuthentication("web").AddCookie("web", options =>
{
    options.Cookie.Name = "mw_auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.Cookie.IsEssential = true;
    options.ExpireTimeSpan = TimeSpan.FromDays(7);
    options.SlidingExpiration = true;
    options.LoginPath = "/sign-in";
});
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

var app = builder.Build();

app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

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
    var tenantText = form["tenant"].ToString().Trim();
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

    if (tenantText.Length > 0)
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
        new { email, password, tenantId },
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

    if (session.TenantId is null)
    {
        return Results.Redirect(SignInUrl(
            "WEB_TENANT_REQUIRED",
            "This workspace signs in to a tenant. Enter the tenant identifier and try again.",
            email,
            tenantText,
            returnUrl));
    }

    var sid = sessions.Create(session, email);

    var principal = new ClaimsPrincipal(new ClaimsIdentity(
        new[] { new Claim("sid", sid.ToString()), new Claim("email", email) },
        "web"));

    await http.SignInAsync("web", principal, new AuthenticationProperties
    {
        IsPersistent = true,
        ExpiresUtc = DateTimeOffset.UtcNow.AddDays(7),
    });

    return Results.Redirect(returnUrl ?? "/");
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
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

static string? LocalReturnUrl(string? value)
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

static string SignInUrl(string code, string detail, string email, string tenant, string? returnUrl)
{
    var parts = new List<string>
    {
        "error=" + Uri.EscapeDataString(code),
        "detail=" + Uri.EscapeDataString(detail),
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

    return "/sign-in?" + string.Join("&", parts);
}

static async Task<bool> HasValidAntiforgeryAsync(HttpContext http, IAntiforgery antiforgery)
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

static async Task<(string Code, string Detail)> ReadProblemAsync(HttpResponseMessage response)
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

static async Task RevokeApiSessionAsync(IHttpClientFactory clients, string accessToken)
{
    try
    {
        using var client = clients.CreateClient("auth");
        using var request = new HttpRequestMessage(HttpMethod.Delete, "sessions/current");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request);
    }
    catch (HttpRequestException)
    {
    }
    catch (TaskCanceledException)
    {
    }
}
