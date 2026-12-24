using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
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
        services.AddScoped<StockPostingStatusReader>();
        services.AddScoped<IStockPostingAccountingStatusReader>(provider => provider.GetRequiredService<StockPostingStatusReader>());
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
        services.AddScoped<IAttachmentEntityValidator, InventoryAttachmentEntityValidator>();
        services.AddScoped<IBulkImportHandler, OpeningStockImportHandler>();
        services.AddScoped<ITenantExportContributor, InventoryTenantExportContributor>();
        services.AddHostedService<ReservationExpiryService>();
        services.AddHostedService<AccountingRetryService>();
        services.AddHostedService<InventoryReconciliationService>();

        return services;
    }

    public static IEndpointRouteBuilder MapInventoryModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/stock-availability", StockAvailabilityEndpoint.Handle)
            .Produces<PageView<StockAvailabilityRowView>>()
            .WithPaging()
            .WithQueryParameter("ownership")
            .WithQueryParameter("ownerPartyId", format: "uuid")
            .WithQueryParameter("stockStatus");
        group.MapGet("/stock-balances", StockBalancesEndpoint.Handle)
            .Produces<PageView<StockBalanceView>>()
            .WithPaging()
            .WithQueryParameter("ownership")
            .WithQueryParameter("ownerPartyId", format: "uuid")
            .WithQueryParameter("stockStatus");
        group.MapGet("/stock-ledger-entries", StockLedgerEntriesEndpoint.Handle)
            .Produces<PageView<StockLedgerEntryView>>()
            .WithPaging();
        group.MapGet("/inventory-cost-layers", InventoryCostLayersEndpoint.Handle)
            .Produces<PageView<InventoryCostLayerView>>()
            .WithPaging()
            .WithQueryParameter("legalEntityId", required: true, format: "uuid")
            .WithQueryParameter("itemId", format: "uuid")
            .WithQueryParameter("warehouseId", format: "uuid")
            .WithQueryParameter("storageLocationId", format: "uuid")
            .WithQueryParameter("lotId", format: "uuid")
            .WithQueryParameter("serialId", format: "uuid")
            .WithQueryParameter("stockStatus")
            .WithQueryParameter("ownership")
            .WithQueryParameter("ownerPartyId", format: "uuid")
            .WithQueryParameter("remainingOnly", type: "boolean");
        group.MapGet("/stock-postings", StockPostingEndpoints.List)
            .Produces<PageView<StockPostingAccountingStatus>>()
            .WithPaging()
            .WithQueryParameter("legalEntityId", required: true, format: "uuid")
            .WithQueryParameter("sourceModule")
            .WithQueryParameter("sourceType")
            .WithQueryParameter("sourceId", format: "uuid")
            .WithQueryParameter("accountingStatus")
            .WithQueryParameter("documentNumber");
        group.MapGet("/stock-postings/{postingId:guid}", StockPostingEndpoints.Get)
            .Produces<StockPostingAccountingStatus>();
        group.MapPost("/stock-postings/{postingId:guid}/retry", StockPostingEndpoints.Retry)
            .Produces<StockPostingAccountingStatus>()
            .WithIdempotencyKey();
        group.MapGet("/stock-reconciliation", StockReconciliationEndpoint.Handle)
            .Produces<StockReconciliationView>();
        group.MapGet("/inventory-settings", InventorySettingsEndpoint.Get)
            .Produces<InventorySettingsView>();
        group.MapPut("/inventory-settings", InventorySettingsEndpoint.Update)
            .Produces<InventorySettingsView>();
        group.MapGet("/inventory-standard-costs", StandardCostEndpoints.List)
            .Produces<PageView<InventoryStandardCostView>>()
            .WithPaging()
            .WithQueryParameter("legalEntityId", required: true, format: "uuid")
            .WithQueryParameter("itemId", format: "uuid");
        group.MapPut("/inventory-standard-costs/{itemId:guid}", StandardCostEndpoints.Set)
            .Produces<InventoryStandardCostView>()
            .WithQueryParameter("legalEntityId", required: true, format: "uuid")
            .WithIfMatch()
            .WithETag();
        group.MapGet("/lots", LotsEndpoint.List)
            .Produces<PageView<LotView>>()
            .WithPaging()
            .WithQueryParameter("itemId", format: "uuid")
            .WithQueryParameter("code")
            .WithQueryParameter("expired", type: "boolean")
            .WithQueryParameter("expiresBefore", format: "date-time")
            .WithQueryParameter("expiresAfter", format: "date-time");
        group.MapGet("/serials", LotsEndpoint.ListSerials)
            .Produces<PageView<SerialNumberView>>()
            .WithPaging();

        group.MapPost("/stock-transfers", StockTransfers.Create)
            .Produces<StockTransferView>()
            .Produces<StockTransferView>(StatusCodes.Status201Created)
            .WithIdempotencyKey();
        group.MapGet("/stock-transfers", StockTransfers.List)
            .Produces<PageView<StockTransferView>>()
            .WithPaging();
        group.MapGet("/stock-transfers/{stockTransferId:guid}", StockTransfers.Get)
            .Produces<StockTransferView>()
            .WithETag();
        group.MapPost("/stock-transfers/{stockTransferId:guid}/receive", StockTransfers.Receive)
            .Produces<StockTransferView>()
            .WithIdempotencyKey()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/warehouses/{warehouseId:guid}/putaway-suggestion", PickTaskEndpoints.SuggestPutaway)
            .Produces<PutawaySuggestionView>()
            .WithQueryParameter("quantity", type: "number", minimum: "0")
            .WithQueryParameter("preferredLocationId", format: "uuid");
        group.MapPost("/pick-tasks", PickTaskEndpoints.Create)
            .Produces<PickTaskView>(StatusCodes.Status201Created);
        group.MapGet("/pick-tasks", PickTaskEndpoints.List)
            .Produces<PageView<PickTaskView>>()
            .WithPaging();
        group.MapGet("/pick-tasks/{pickTaskId:guid}", PickTaskEndpoints.Get)
            .Produces<PickTaskView>();
        group.MapPost("/pick-tasks/{pickTaskId:guid}/complete", PickTaskEndpoints.Complete)
            .Produces<PickTaskView>();
        group.MapPost("/pick-tasks/{pickTaskId:guid}/cancel", PickTaskEndpoints.Cancel)
            .Produces<PickTaskView>();

        group.MapPost("/stock-adjustments", StockAdjustmentsEndpoints.Create)
            .Produces<StockAdjustmentView>()
            .Produces<StockAdjustmentView>(StatusCodes.Status201Created)
            .WithIdempotencyKey();
        group.MapGet("/stock-adjustments", StockAdjustmentsEndpoints.List)
            .Produces<PageView<StockAdjustmentView>>()
            .WithPaging();
        group.MapGet("/stock-adjustments/{stockAdjustmentId:guid}", StockAdjustmentsEndpoints.Get)
            .Produces<StockAdjustmentView>();
        group.MapPost("/stock-adjustments/{stockAdjustmentId:guid}/post", StockAdjustmentsEndpoints.Post)
            .Produces<StockAdjustmentView>()
            .WithIdempotencyKey()
            .WithIfMatch()
            .WithETag();

        group.MapPost("/reservations", ReservationsEndpoints.Create)
            .Produces<ReservationView>()
            .Produces<ReservationView>(StatusCodes.Status201Created)
            .WithIdempotencyKey();
        group.MapGet("/reservations", ReservationsEndpoints.List)
            .Produces<PageView<ReservationView>>()
            .WithPaging();
        group.MapGet("/reservation-demands", ReservationsEndpoints.Demands)
            .Produces<PageView<ReservationDemandView>>()
            .WithLimit();
        group.MapGet("/reservations/{reservationId:guid}", ReservationsEndpoints.Get)
            .Produces<ReservationView>();
        group.MapPost("/reservations/{reservationId:guid}/release", ReservationsEndpoints.Release)
            .Produces<ReservationView>()
            .WithIdempotencyKey()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/reservations/{reservationId:guid}/consume", ReservationsEndpoints.Consume)
            .Produces<StockMovement>()
            .WithIdempotencyKey();

        group.MapPost("/stock-dispositions", StockDispositionsEndpoint.Create)
            .Produces<StockDispositionView>()
            .Produces<StockDispositionView>(StatusCodes.Status201Created)
            .WithIdempotencyKey();
        group.MapGet("/stock-dispositions/{dispositionId:guid}", StockDispositionsEndpoint.Get)
            .Produces<StockDispositionView>();

        group.MapPost("/cycle-counts", CycleCounts.Create)
            .Produces<CycleCountView>()
            .Produces<CycleCountView>(StatusCodes.Status201Created)
            .WithIdempotencyKey();
        group.MapGet("/cycle-counts", CycleCounts.List)
            .Produces<PageView<CycleCountView>>()
            .WithPaging();
        group.MapPost("/cycle-counts/{cycleCountId:guid}/post", CycleCounts.Post)
            .Produces<CycleCountView>()
            .WithIdempotencyKey()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/lot-genealogy", LotGenealogyEndpoint.Handle)
            .Produces<LotGenealogyGraphView>();

        return app;
    }
}
