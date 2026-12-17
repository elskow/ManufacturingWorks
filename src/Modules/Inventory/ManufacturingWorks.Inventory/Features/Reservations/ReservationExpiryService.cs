using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ReservationEntity = ManufacturingWorks.Inventory.Reservation;
using ReservationContract = ManufacturingWorks.Contracts.Inventory.Reservation;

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

                var tenants = await database.Reservations
                    .AsNoTracking()
                    .Where(x => x.ReleasedAt == null
                        && x.ReleasedQuantity + x.ConsumedQuantity < x.Quantity
                        && x.ExpiresAt <= now)
                    .Select(x => x.TenantId)
                    .Distinct()
                    .ToListAsync(stoppingToken);

                foreach (var tenantId in tenants)
                {
                    await reservations.ReleaseExpiredAsync(tenantId, now, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Reservation expiry sweep failed.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken))
            {
                return;
            }
        }
    }
}
