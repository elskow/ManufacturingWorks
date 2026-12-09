using System.Security.Cryptography;
using System.Text;
using ManufacturingWorks.Inventory;
using ManufacturingWorks.Accounting;
using ManufacturingWorks.Manufacturing;
using ManufacturingWorks.MasterData;
using ManufacturingWorks.Procurement;
using ManufacturingWorks.Quality;
using ManufacturingWorks.Reporting;
using ManufacturingWorks.Sales;
using ManufacturingWorks.Platform;
using ManufacturingWorks.Platform.Access;
using ManufacturingWorks.Platform.Control;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddPlatform(builder.Configuration);
builder.Services.AddIdentityModule(builder.Configuration);
builder.Services.AddTenancyModule(builder.Configuration);
builder.Services.AddControlModule(builder.Configuration);
builder.Services.AddMasterDataModule(builder.Configuration);
builder.Services.AddInventoryModule(builder.Configuration);
builder.Services.AddProcurementModule(builder.Configuration);
builder.Services.AddManufacturingModule(builder.Configuration);
builder.Services.AddAccountingModule(builder.Configuration);
builder.Services.AddSalesModule(builder.Configuration);
builder.Services.AddQualityModule(builder.Configuration);
builder.Services.AddReportingModule(builder.Configuration);
builder.Services.AddAccessModule(builder.Configuration);

var auth = builder.Configuration.GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions();
auth.SigningKey = ResolveSigningKey(auth.SigningKey, builder.Environment);
builder.Services.AddSingleton(auth);

builder.Services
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
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var rejection = error as Rejection ?? new Rejection("PLATFORM_UNEXPECTED", "The request failed.");
    var status = error is Rejection
        ? RejectionProblem.StatusFor(rejection.Code)
        : StatusCodes.Status500InternalServerError;
    var extensions = new Dictionary<string, object?> { ["code"] = rejection.Code };

    if (rejection.Fields is { Count: > 0 })
    {
        extensions["fields"] = rejection.Fields;
    }

    context.Response.StatusCode = status;
    await Results
        .Problem(
            title: rejection.Code,
            detail: rejection.Message,
            statusCode: status,
            instance: context.Request.Path,
            extensions: extensions)
        .ExecuteAsync(context);
}));

app.UseAuthentication();
app.UseAuthorization();

app.MapIdentityModule();
app.MapTenancyModule();
app.MapControlModule();
app.MapMasterDataModule();
app.MapInventoryModule();
app.MapProcurementModule();
app.MapManufacturingModule();
app.MapAccountingModule();
app.MapSalesModule();
app.MapQualityModule();
app.MapReportingModule();
app.MapAccessModule();

app.MapGet("/health", async (PlatformDbContext database) =>
{
    var reachable = await database.Database.CanConnectAsync();
    return reachable
        ? Results.Ok(new { status = "ok" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
});

if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<MasterDataDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<ProcurementDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<ManufacturingDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<AccountingDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<SalesDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<QualityDbContext>().Database.MigrateAsync();
}

await app.Services.EnsureBootstrapOperatorAsync();

await app.RunAsync();

static string ResolveSigningKey(string configured, IHostEnvironment environment)
{
    if (!string.IsNullOrWhiteSpace(configured))
    {
        return configured;
    }

    if (!environment.IsDevelopment())
    {
        throw new InvalidOperationException("Auth:SigningKey is required outside Development.");
    }

    return Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
}
