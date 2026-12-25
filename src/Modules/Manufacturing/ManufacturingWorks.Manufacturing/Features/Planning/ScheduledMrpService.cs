using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.Contracts.Sales;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ManufacturingWorks.Manufacturing;

internal sealed class MrpScheduleOptions
{
    public bool Enabled { get; init; }

    public Guid ServiceUserId { get; init; }

    public int IntervalHours { get; init; } = 24;
}

internal sealed class ScheduledMrpService(
    IServiceScopeFactory scopeFactory,
    IOptions<MrpScheduleOptions> options,
    ILogger<ScheduledMrpService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var interval = TimeSpan.FromHours(Math.Max(1, settings.IntervalHours));
        using var timer = new PeriodicTimer(interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(settings, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Scheduled MRP sweep failed.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken))
            {
                return;
            }
        }
    }

    private async Task RunOnceAsync(MrpScheduleOptions settings, CancellationToken cancellationToken)
    {
        if (!settings.Enabled || settings.ServiceUserId == Guid.Empty)
        {
            return;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var database = provider.GetRequiredService<ManufacturingDbContext>();

        await AdvisoryLocks.TryRunExclusiveAsync(
            database.Database,
            "worker:manufacturing:scheduled_mrp",
            async token =>
            {
                var scopes = await database.MaterialPlans
                    .AsNoTracking()
                    .Select(x => new { x.TenantId, x.LegalEntityId })
                    .Union(database.ProductionOrders
                        .AsNoTracking()
                        .Select(x => new { x.TenantId, x.LegalEntityId }))
                    .ToListAsync(token);

                var memberships = provider.GetRequiredService<IMembershipDirectory>();
                var accessor = provider.GetRequiredService<IHttpContextAccessor>();

                foreach (var target in scopes)
                {
                    try
                    {
                        var membershipId = await memberships.FindActiveMembershipIdAsync(
                            target.TenantId,
                            settings.ServiceUserId,
                            token);

                        if (membershipId is null)
                        {
                            logger.LogWarning(
                                "Scheduled MRP skipped tenant {TenantId} legal entity {LegalEntityId}: service user has no active membership.",
                                target.TenantId,
                                target.LegalEntityId);
                            continue;
                        }

                        var principal = new ClaimsPrincipal(new ClaimsIdentity(
                        [
                            new Claim(SessionClaims.UserId, settings.ServiceUserId.ToString()),
                            new Claim(SessionClaims.TenantId, target.TenantId.ToString()),
                            new Claim(SessionClaims.MembershipId, membershipId.Value.ToString()),
                            new Claim(SessionClaims.Scope, SessionClaims.TenantScope),
                            new Claim(SessionClaims.Permission, ManufacturingPermissions.PlanningRun)
                        ], "scheduled"));

                        var httpContext = new DefaultHttpContext { User = principal };
                        httpContext.TraceIdentifier = Guid.NewGuid().ToString("N");
                        accessor.HttpContext = httpContext;

                        await MaterialPlanningEndpoints.Create(
                            new CreateMaterialPlanRequest(
                                target.LegalEntityId,
                                $"scheduled-{DateTime.UtcNow:yyyyMMdd}",
                                null,
                                null,
                                null,
                                null),
                            database,
                            provider.GetRequiredService<IScopeAuthorizer>(),
                            provider.GetRequiredService<IItemCatalog>(),
                            provider.GetRequiredService<ILegalEntityDirectory>(),
                            provider.GetRequiredService<IStockAvailabilityReader>(),
                            provider.GetRequiredService<ISalesDemandReader>(),
                            provider.GetRequiredService<IProcurementSupplyReader>(),
                            provider.GetRequiredService<IPurchaseRequisitionSuggester>(),
                            provider.GetRequiredService<IStockReservations>(),
                            provider.GetRequiredService<IAuditTrail>(),
                            principal,
                            accessor,
                            httpContext,
                            provider.GetRequiredService<IUomConverter>(),
                            token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Rejection rejection)
                    {
                        logger.LogWarning(
                            rejection,
                            "Scheduled MRP run rejected for tenant {TenantId} legal entity {LegalEntityId} with {Code}.",
                            target.TenantId,
                            target.LegalEntityId,
                            rejection.Code);
                    }
                    catch (Exception exception)
                    {
                        logger.LogWarning(
                            exception,
                            "Scheduled MRP run failed for tenant {TenantId} legal entity {LegalEntityId}.",
                            target.TenantId,
                            target.LegalEntityId);
                    }
                }
            },
            cancellationToken);
    }
}
