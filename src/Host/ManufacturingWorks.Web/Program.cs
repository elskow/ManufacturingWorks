using AntDesign;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Localization;
using ManufacturingWorks.Web.Components;
using ManufacturingWorks.Web.Identity;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);

builder.Services
    .AddWebUi()
    .AddApiClients(builder.Configuration)
    .AddCookieAuth(builder.Environment)
    .AddAuthorization();

var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("ManufacturingWorks.Web");

if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));
}

var app = builder.Build();

app.UseWebPipeline()
    .MapWebEndpoints();

app.MapGet("/health/live", () => Results.Ok(new { status = "ok", checkedAt = DateTimeOffset.UtcNow }))
    .AllowAnonymous();
app.MapGet("/health/ready", () => Results.Ok(new { status = "ready" }))
    .AllowAnonymous();

app.Run();


file static class ProgramSetup
{
    private const string AuthScheme = "web";


    public static IServiceCollection AddWebUi(this IServiceCollection services) =>
        services
            .AddRazorComponents()
            .AddInteractiveServerComponents()
            .Services
            .AddHttpContextAccessor()
            .AddLocalization()
            .AddAntDesign()
            .AddSingleton<WebSessionStore>()
            .AddScoped<SessionStore>()
            .AddScoped<WorkspaceScope>()
            .AddScoped<FlowChains>()
            .AddScoped<DevProbe>();

    public static IServiceCollection AddApiClients(this IServiceCollection services, IConfiguration configuration)
    {
        var host = configuration["Api:BaseUrl"] ?? "http://127.0.0.1:5099";
        var baseAddress = new Uri($"{host.TrimEnd('/')}/api/v1/");

        void Configure(HttpClient client)
        {
            client.BaseAddress = baseAddress;
            client.Timeout = TimeSpan.FromSeconds(30);
        }

        return services
            .AddHttpClient<ApiClient>(Configure)
            .Services
            .AddHttpClient("auth", Configure)
            .Services;
    }

    public static IServiceCollection AddCookieAuth(this IServiceCollection services, IHostEnvironment environment) =>
        services
            .AddAuthentication(AuthScheme)
            .AddCookie(AuthScheme, options =>
            {
                options.Cookie.Name = "mw_auth";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.SecurePolicy = environment.IsDevelopment()
                    ? CookieSecurePolicy.SameAsRequest
                    : CookieSecurePolicy.Always;
                options.Cookie.IsEssential = true;
                options.ExpireTimeSpan = TimeSpan.FromDays(7);
                options.SlidingExpiration = true;
                options.LoginPath = "/sign-in";
            })
            .Services;


    public static WebApplication UseWebPipeline(this WebApplication app)
    {
        var localizationOptions = new RequestLocalizationOptions()
            .AddSupportedCultures("id-ID", "en-US")
            .AddSupportedUICultures("id-ID", "en-US")
            .SetDefaultCulture("id-ID");
        localizationOptions.RequestCultureProviders.Clear();
        localizationOptions.RequestCultureProviders.Add(new CookieRequestCultureProvider());

        app.UseRequestLocalization(localizationOptions)
            .UseStatusCodePages(async (StatusCodeContext context) =>
            {
                var http = context.HttpContext;

                if (http.Response.StatusCode != StatusCodes.Status404NotFound || Path.HasExtension(http.Request.Path.Value))
                {
                    return;
                }

                var path = http.Request.Path;
                http.Request.Path = "/not-found";

                try
                {
                    await context.Next(http);
                }
                finally
                {
                    http.Request.Path = path;
                }
            })
            .UseRouting()
            .UseStaticFiles()
            .UseAuthentication()
            .UseAuthorization()
            .UseAntiforgery();

app.MapStaticAssets();

        return app;
    }


    public static void MapWebEndpoints(this WebApplication app) =>
        app.MapAuthEndpoints()
            .MapCultureEndpoints()
            .MapDevEndpoints()
            .MapDownloadEndpoints()
            .MapRazorComponents<App>()
            .AddInteractiveServerRenderMode()
            .RequireAuthorization()
            .Add(AllowFrameworkAssets);

    private static void AllowFrameworkAssets(EndpointBuilder endpoint)
    {
        if (endpoint is RouteEndpointBuilder { RoutePattern.RawText: { } path }
            && (path.StartsWith("/_framework", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/_blazor", StringComparison.OrdinalIgnoreCase)))
        {
            endpoint.Metadata.Add(new AllowAnonymousAttribute());
        }
    }
}