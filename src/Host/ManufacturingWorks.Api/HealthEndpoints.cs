using ManufacturingWorks.Accounting;
using ManufacturingWorks.Inventory;
using ManufacturingWorks.Manufacturing;
using ManufacturingWorks.MasterData;
using ManufacturingWorks.Platform;
using ManufacturingWorks.Procurement;
using ManufacturingWorks.Quality;
using ManufacturingWorks.Reporting;
using ManufacturingWorks.Sales;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Api;

internal static class HealthEndpoints
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    internal static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health/live", Live);
        app.MapGet("/health/ready", ReadyAsync);
        app.MapGet("/health/startup", ReadyAsync);
        app.MapGet("/health", ReadyAsync);
        return app;
    }

    private static IResult Live()
    {
        return Results.Ok(new
        {
            status = "ok",
            checkedAt = DateTimeOffset.UtcNow,
            processId = Environment.ProcessId,
        });
    }

    private static async Task<IResult> ReadyAsync(
        PlatformDbContext platform,
        MasterDataDbContext masterData,
        InventoryDbContext inventory,
        ProcurementDbContext procurement,
        ManufacturingDbContext manufacturing,
        AccountingDbContext accounting,
        SalesDbContext sales,
        QualityDbContext quality,
        ReportingDbContext reporting,
        CancellationToken cancellationToken) =>
        await EvaluateAsync(
            cancellationToken,
            ("platform", platform),
            ("masterdata", masterData),
            ("inventory", inventory),
            ("procurement", procurement),
            ("manufacturing", manufacturing),
            ("accounting", accounting),
            ("sales", sales),
            ("quality", quality),
            ("reporting", reporting));

    private static async Task<IResult> EvaluateAsync(
        CancellationToken cancellationToken,
        params (string Name, DbContext Context)[] dependencies)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);

        var statuses = new Dictionary<string, string>(StringComparer.Ordinal);
        var ready = true;

        foreach (var (name, context) in dependencies)
        {
            var status = await ProbeAsync(context, timeout.Token);
            statuses[name] = status;
            ready &= status == "ok";
        }

        return Results.Json(
            new { status = ready ? "ready" : "not_ready", dependencies = statuses },
            statusCode: ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<string> ProbeAsync(DbContext context, CancellationToken cancellationToken)
    {
        try
        {
            if (!await context.Database.CanConnectAsync(cancellationToken))
            {
                return "unreachable";
            }

            var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken)).ToArray();

            return pending.Length == 0 ? "ok" : $"pending migrations: {string.Join(", ", pending)}";
        }
        catch (OperationCanceledException)
        {
            return "timeout";
        }
        catch (Exception)
        {
            return "unreachable";
        }
    }
}
