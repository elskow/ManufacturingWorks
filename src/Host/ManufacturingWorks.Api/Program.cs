using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Scalar.AspNetCore;
using ManufacturingWorks.Accounting;
using ManufacturingWorks.Api;
using ManufacturingWorks.Api.Demo;
using ManufacturingWorks.Inventory;
using ManufacturingWorks.Manufacturing;
using ManufacturingWorks.MasterData;
using ManufacturingWorks.Platform;
using ManufacturingWorks.Platform.Access;
using ManufacturingWorks.Platform.Control;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.Platform.Integrations;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.Procurement;
using ManufacturingWorks.Quality;
using ManufacturingWorks.Reporting;
using ManufacturingWorks.Sales;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var isDocumentGeneration = Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);

builder.Services
    .AddModules(builder.Configuration)
    .AddJwtAuth(builder.Configuration, builder.Environment, isDocumentGeneration)
    .AddAuthorization()
    .AddApiOpenApi();

if (!builder.Configuration.GetValue("BackgroundWorkers:Enabled", true))
{
    foreach (var descriptor in builder.Services
        .Where(x => x.ServiceType == typeof(IHostedService)
            && x.ImplementationType is { } implementation
            && typeof(BackgroundService).IsAssignableFrom(implementation))
        .ToArray())
    {
        builder.Services.Remove(descriptor);
    }
}

var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("ManufacturingWorks");

if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));
}

builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(30));
builder.Services.Configure<DemoOptions>(builder.Configuration.GetSection("Demo"));
builder.Services.AddSingleton<DemoWorkspaceSeeder>();

if (isDocumentGeneration)
{
    foreach (var descriptor in builder.Services.Where(service => service.ServiceType == typeof(IHostedService)).ToArray())
        builder.Services.Remove(descriptor);
}

var app = builder.Build();

if (!isDocumentGeneration && args.Contains("--migrate-only", StringComparer.Ordinal))
{
    await app.Services.MigrateDatabasesAsync();
    return;
}

app.UseApiPipeline()
    .MapModules();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference(options => options.WithTitle("ManufacturingWorks API"));
}

if (!isDocumentGeneration)
{
    if (app.Environment.IsDevelopment())
        await app.Services.MigrateDatabasesAsync();

    await app.Services.EnsureBootstrapOperatorAsync();
}

await app.StartAsync();

if (!isDocumentGeneration && app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Demo:Enabled"))
{
    try
    {
        await app.Services.GetRequiredService<DemoWorkspaceSeeder>().RunAsync(app.Urls);
    }
    catch (Exception exception)
    {
        app.Logger.LogError(exception, "Demo workspace seeding failed; the API stays up.");
    }
}

await app.WaitForShutdownAsync();


file static class ProgramSetup
{

    private static string TenantPartition(HttpContext context)
    {
        var tenantId = context.User.FindFirstValue(SessionClaims.TenantId);
        return !string.IsNullOrWhiteSpace(tenantId)
            ? $"tenant:{tenantId}"
            : $"ip:{context.Connection.RemoteIpAddress}";
    }

    public static IServiceCollection AddTenantRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var permitLimit = configuration.GetValue("RateLimit:PermitLimitPerMinute", 600);

        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    TenantPartition(context),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = permitLimit,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    }));
            options.OnRejected = (context, _) =>
            {
                context.HttpContext.Response.Headers.RetryAfter = TimeSpan.FromMinutes(1).TotalSeconds.ToString("0", CultureInfo.InvariantCulture);
                return ValueTask.CompletedTask;
            };
        });
    }

    public static IServiceCollection AddModules(this IServiceCollection services, IConfiguration configuration) =>
        services
            .AddTenantRateLimiting(configuration)
            .AddPlatform(configuration)
            .AddIdentityModule(configuration)
            .AddTenancyModule(configuration)
            .AddControlModule(configuration)
            .AddMasterDataModule(configuration)
            .AddInventoryModule(configuration)
            .AddProcurementModule(configuration)
            .AddManufacturingModule(configuration)
            .AddAccountingModule(configuration)
            .AddSalesModule(configuration)
            .AddQualityModule(configuration)
            .AddReportingModule(configuration)
            .AddAccessModule(configuration);

    public static IServiceCollection AddJwtAuth(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        bool isDocumentGeneration)
    {
        var auth = configuration.GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions();
        auth.SigningKey = ResolveSigningKey(auth.SigningKey, environment, isDocumentGeneration);

        return services
            .AddSingleton(auth)
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = auth.Issuer,
                    ValidateAudience = true,
                    ValidAudience = auth.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(auth.SigningKey)),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30)
                };
                var events = options.Events ?? new JwtBearerEvents();

                events.OnChallenge = context =>
                {
                    context.HandleResponse();
                    var code = context.HttpContext.Items[SessionValidation.RejectionItemKey] as string
                        ?? RejectionCodes.PLATFORM_SESSION_EXPIRED;
                    var message = code == RejectionCodes.PLATFORM_SESSION_REVOKED
                        ? "The session was revoked."
                        : "The session is missing or expired.";
                    return context.HttpContext.RejectAsync(new Rejection(code, message));
                };

                events.OnForbidden = context => context.HttpContext.RejectAsync(
                    new(RejectionCodes.PLATFORM_PERMISSION_DENIED, "The session lacks the required permission."));

                options.Events = events;
            })
            .Services;
    }


    public static WebApplication UseApiPipeline(this WebApplication app)
    {
        app.Use(async (context, next) =>
            {
                var correlationId = context.Request.Headers.TryGetValue("X-Correlation-Id", out var values)
                    && !string.IsNullOrWhiteSpace(values.FirstOrDefault())
                    ? values.First()!.Trim()
                    : context.TraceIdentifier;
                context.Response.Headers["X-Correlation-Id"] = correlationId;
                context.Items["correlation-id"] = correlationId;

                using (app.Logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
                {
                    await next();
                }
            })
            .UseExceptionHandler(errorApp => errorApp.Run(context => HandleExceptionAsync(context, app.Logger)))
            .UseAuthentication()
            .UsePlatformIntegrationAuthentication()
            .UseAuthorization()
            .UseRateLimiter()
            .Use(async (context, next) =>
            {
                var tenantId = context.User.FindFirstValue(SessionClaims.TenantId);
                context.Items["tenant-id"] = tenantId;

                using (app.Logger.BeginScope(new Dictionary<string, object> { ["TenantId"] = tenantId ?? "anonymous" }))
                {
                    await next();
                }
            })
            .Use((context, next) => HandleRejectionAsync(context, next, app.Logger))
            .UseStatusCodePages(status => HandleStatusCodeAsync(status.HttpContext));

        return app;
    }

    public static void MapModules(this WebApplication app) =>
        app.MapIdentityModule()
            .MapTenancyModule()
            .MapControlModule()
            .MapMasterDataModule()
            .MapInventoryModule()
            .MapProcurementModule()
            .MapManufacturingModule()
            .MapAccountingModule()
            .MapSalesModule()
            .MapQualityModule()
            .MapReportingModule()
            .MapAccessModule()
            .MapHealthEndpoints();


    public static async Task MigrateDatabasesAsync(this IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();

        Type[] contexts =
        [
            typeof(PlatformDbContext),
            typeof(MasterDataDbContext),
            typeof(InventoryDbContext),
            typeof(ProcurementDbContext),
            typeof(ManufacturingDbContext),
            typeof(AccountingDbContext),
            typeof(SalesDbContext),
            typeof(QualityDbContext),
            typeof(ReportingDbContext)
        ];

        foreach (var type in contexts)
            await ((DbContext)scope.ServiceProvider.GetRequiredService(type)).Database.MigrateAsync();
    }


    private static Task RejectAsync(this HttpContext context, Rejection rejection) =>
        RejectionProblem.Create(context, rejection).ExecuteAsync(context);

    private static async Task HandleExceptionAsync(HttpContext context, ILogger logger)
    {
        var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;

        var (rejection, status) = error switch
        {
            Rejection value => (value, RejectionProblem.StatusFor(value.Code)),
            BadHttpRequestException => (
                new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "The request body is not valid JSON."),
                StatusCodes.Status400BadRequest),
            DbUpdateConcurrencyException => (
                new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The record changed since it was read."),
                StatusCodes.Status409Conflict),
            _ => (
                new Rejection(RejectionCodes.PLATFORM_UNEXPECTED, "The request failed."),
                StatusCodes.Status500InternalServerError)
        };

        if (status == StatusCodes.Status500InternalServerError)
        {
            using (logger.BeginScope(new Dictionary<string, object>
            {
                ["CorrelationId"] = context.Items.TryGetValue("correlation-id", out var correlation) ? correlation?.ToString() ?? context.TraceIdentifier : context.TraceIdentifier,
                ["TenantId"] = context.Items.TryGetValue("tenant-id", out var tenant) ? tenant?.ToString() ?? "anonymous" : "anonymous",
            }))
            {
                logger.LogError(
                    error,
                    "Unhandled {Method} {Path} failed with trace {TraceId}.",
                    context.Request.Method,
                    context.Request.Path,
                    context.TraceIdentifier);
            }
        }

        await RejectionProblem.Create(context, rejection, status).ExecuteAsync(context);
    }

    private static async Task HandleRejectionAsync(HttpContext context, RequestDelegate next, ILogger logger)
    {
        try
        {
            await next(context);
        }
        catch (Exception exception) when (
            !context.Response.HasStarted &&
            RejectionProblem.FromRequest(exception) is { } rejection)
        {
            logger.LogInformation(
                "Rejected {Code} for {Method} {Path} with trace {TraceId}.",
                rejection.Code,
                context.Request.Method,
                context.Request.Path,
                context.TraceIdentifier);

            await context.RejectAsync(rejection);
        }
    }

    private static Task HandleStatusCodeAsync(HttpContext context) =>
        !context.Response.HasStarted && StatusRejection(context.Response.StatusCode) is { } rejection
            ? context.RejectAsync(rejection)
            : Task.CompletedTask;

    private static Rejection? StatusRejection(int statusCode) => statusCode switch
    {
        StatusCodes.Status404NotFound => new(RejectionCodes.PLATFORM_ENDPOINT_NOT_FOUND, "No endpoint matches the request."),
        StatusCodes.Status405MethodNotAllowed => new(RejectionCodes.PLATFORM_METHOD_NOT_ALLOWED, "The endpoint does not accept the request method."),
        StatusCodes.Status413PayloadTooLarge => new(RejectionCodes.PLATFORM_ATTACHMENT_TOO_LARGE, "The request body exceeds the allowed size."),
        StatusCodes.Status415UnsupportedMediaType => new(RejectionCodes.PLATFORM_ATTACHMENT_TYPE_NOT_ALLOWED, "The request content type is not accepted."),
        _ => null
    };

    private static string ResolveSigningKey(string configured, IHostEnvironment environment, bool isDocumentGeneration)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        if (!environment.IsDevelopment() && !isDocumentGeneration)
            throw new InvalidOperationException("Auth:SigningKey is required outside Development.");

        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
    }
}