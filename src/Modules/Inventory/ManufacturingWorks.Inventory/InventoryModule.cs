using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

public static class InventoryModule
{
    public static IServiceCollection AddInventoryModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Inventory")
            ?? configuration.GetConnectionString("Platform");

        services.AddDbContextPool<InventoryDbContext>(options => options.UseNpgsql(connectionString), poolSize: 64);
        services.AddOutboxFeed<InventoryDbContext, OutboxMessage>("Inventory");
        services.AddScoped<IOpenScopeTransactionReader, InventoryScopeTransactionReader>();

        services.AddHttpContextAccessor();
        services.AddScoped<StockAvailabilityReader>();
        services.AddScoped<IStockAvailabilityReader>(provider => provider.GetRequiredService<StockAvailabilityReader>());
        services.AddScoped<IItemStockMovementReader, ItemStockMovementReader>();
        services.AddScoped<IInventorySettingsReader, InventorySettingsReader>();
        services.AddScoped<StockReconciliationReader>();
        services.AddScoped<StockReservations>();
        services.AddScoped<IStockReservations>(provider => provider.GetRequiredService<StockReservations>());
        services.AddScoped<StockMovementPostings>();
        services.AddScoped<IStockMovementPostings>(provider => provider.GetRequiredService<StockMovementPostings>());
        services.AddScoped<StockStatusApplier>();
        services.AddScoped<IStockStatusApplier>(provider => provider.GetRequiredService<StockStatusApplier>());
        services.AddScoped<IInventoryControlFactsReader, InventoryControlFactsReader>();
        services.AddScoped<QualitySourceEventReader>();
        services.AddScoped<IQualitySourceEventReader>(provider => provider.GetRequiredService<QualitySourceEventReader>());
        services.AddScoped<TrackingDirectory>();
        services.AddScoped<ITrackingDirectory>(provider => provider.GetRequiredService<TrackingDirectory>());
        services.AddScoped<LotGenealogyReader>();
        services.AddScoped<ILotGenealogyReader>(provider => provider.GetRequiredService<LotGenealogyReader>());
        services.AddScoped<LotContextReader>();
        services.AddScoped<ILotContextReader>(provider => provider.GetRequiredService<LotContextReader>());
        services.AddHostedService<ReservationExpiryService>();
        services.AddHostedService<AccountingRetryService>();
        services.AddHostedService<InventoryReconciliationService>();

        return services;
    }

    public static IEndpointRouteBuilder MapInventoryModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/stock-availability", StockAvailabilityEndpoint.Handle);
        group.MapGet("/stock-balances", StockBalancesEndpoint.Handle);
        group.MapGet("/stock-ledger-entries", StockLedgerEntriesEndpoint.Handle);
        group.MapGet("/stock-reconciliation", StockReconciliationEndpoint.Handle);
        group.MapGet("/inventory-settings", InventorySettingsEndpoint.Get);
        group.MapPut("/inventory-settings", InventorySettingsEndpoint.Update);
        group.MapGet("/lots", LotsEndpoint.List);
        group.MapGet("/serials", LotsEndpoint.ListSerials);

        group.MapPost("/stock-transfers", StockTransfers.Create);
        group.MapGet("/stock-transfers", StockTransfers.List);
        group.MapGet("/stock-transfers/{stockTransferId:guid}", StockTransfers.Get);
        group.MapPost("/stock-transfers/{stockTransferId:guid}/receive", StockTransfers.Receive);
        group.MapGet("/warehouses/{warehouseId:guid}/putaway-suggestion", PickTaskEndpoints.SuggestPutaway);
        group.MapPost("/pick-tasks", PickTaskEndpoints.Create);
        group.MapGet("/pick-tasks", PickTaskEndpoints.List);
        group.MapGet("/pick-tasks/{pickTaskId:guid}", PickTaskEndpoints.Get);
        group.MapPost("/pick-tasks/{pickTaskId:guid}/complete", PickTaskEndpoints.Complete);
        group.MapPost("/pick-tasks/{pickTaskId:guid}/cancel", PickTaskEndpoints.Cancel);

        group.MapPost("/stock-adjustments", StockAdjustmentsEndpoints.Create);
        group.MapGet("/stock-adjustments", StockAdjustmentsEndpoints.List);
        group.MapGet("/stock-adjustments/{stockAdjustmentId:guid}", StockAdjustmentsEndpoints.Get);
        group.MapPost("/stock-adjustments/{stockAdjustmentId:guid}/post", StockAdjustmentsEndpoints.Post);

        group.MapPost("/reservations", ReservationsEndpoints.Create);
        group.MapGet("/reservations", ReservationsEndpoints.List);
        group.MapGet("/reservation-demands", ReservationsEndpoints.Demands);
        group.MapGet("/reservations/{reservationId:guid}", ReservationsEndpoints.Get);
        group.MapPost("/reservations/{reservationId:guid}/release", ReservationsEndpoints.Release);
        group.MapPost("/reservations/{reservationId:guid}/consume", ReservationsEndpoints.Consume);

        group.MapPost("/stock-dispositions", StockDispositionsEndpoint.Create);
        group.MapGet("/stock-dispositions/{dispositionId:guid}", StockDispositionsEndpoint.Get);

        group.MapPost("/cycle-counts", CycleCounts.Create);
        group.MapGet("/cycle-counts", CycleCounts.List);
        group.MapPost("/cycle-counts/{cycleCountId:guid}/post", CycleCounts.Post);

        group.MapGet("/lot-genealogy", LotGenealogyEndpoint.Handle);

        return app;
    }
}
