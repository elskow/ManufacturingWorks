using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Inventory;

public sealed class ReservationExpiryService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ReservationExpiryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(configuration.GetValue<int?>("Inventory:ReservationExpiryMinutes") ?? 5);

        using var timer = new PeriodicTimer(interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var database = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
                var reservations = scope.ServiceProvider.GetRequiredService<StockReservations>();
                var now = DateTimeOffset.UtcNow;

                await AdvisoryLocks.TryRunExclusiveAsync(
                    database.Database,
                    "worker:inventory:reservation_expiry",
                    async cancellationToken =>
                    {
                        var tenants = await database.Reservations
                            .AsNoTracking()
                            .Where(x => x.ReleasedAt == null
                                        && x.ReleasedQuantity + x.ConsumedQuantity < x.Quantity
                                        && x.ExpiresAt <= now)
                            .Select(x => x.TenantId)
                            .Distinct()
                            .ToListAsync(cancellationToken);

                        foreach (var tenantId in tenants)
                            await reservations.ReleaseExpiredAsync(tenantId, now, cancellationToken);
                    },
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Reservation expiry sweep failed.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken)) return;
        }
    }
}