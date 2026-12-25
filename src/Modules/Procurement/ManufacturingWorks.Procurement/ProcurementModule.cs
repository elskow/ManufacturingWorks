using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

public static class ProcurementModule
{
    public static IServiceCollection AddProcurementModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Procurement")
            ?? configuration.GetConnectionString("Platform");

        services.AddDbContextPool<ProcurementDbContext>(options => options.UseNpgsql(connectionString), poolSize: 64);
        services.AddHttpContextAccessor();
        services.AddScoped<IPurchaseOrderInvoicing, PurchaseOrderInvoicing>();
        services.AddScoped<IProcurementMatching, ProcurementMatching>();
        services.AddScoped<IOpenPurchaseOrderLineReader, OpenPurchaseOrderLineReader>();
        services.AddScoped<IPurchaseOrderReferenceReader, PurchaseOrderReferenceReader>();
        services.AddScoped<IUomUsageReader, ProcurementUomUsageReader>();
        services.AddScoped<IBusinessPartnerUsageReader, ProcurementBusinessPartnerUsageReader>();
        services.AddScoped<IProcurementSupplyReader, PurchaseOrderSupplyReader>();
        services.AddScoped<IPurchaseRequisitionSuggester, PurchaseRequisitionSuggester>();
        services.AddScoped<IOpenScopeTransactionReader, ProcurementScopeTransactionReader>();
        services.AddScoped<IAttachmentEntityValidator, ProcurementAttachmentEntityValidator>();
        services.AddOutboxFeed<ProcurementDbContext, OutboxMessage>("Procurement");
        services.AddScoped<ITenantExportContributor, ProcurementTenantExportContributor>();

        return services;
    }

    public static IEndpointRouteBuilder MapProcurementModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/purchase-requisitions", PurchaseRequisitionsEndpoints.List)
            .Produces<PageView<PurchaseRequisitionView>>()
            .WithPaging();
        group.MapPost("/purchase-requisitions", PurchaseRequisitionsEndpoints.Create)
            .Produces<PurchaseRequisitionView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPost("/purchase-requisitions/from-below-minimum", PurchaseRequisitionsEndpoints.FromBelowMinimum)
            .Produces<PurchaseRequisitionView>(StatusCodes.Status201Created)
            .WithIdempotencyKey()
            .WithETag();
        group.MapGet("/purchase-requisitions/{purchaseRequisitionId:guid}", PurchaseRequisitionsEndpoints.Get)
            .Produces<PurchaseRequisitionView>()
            .WithETag();
        group.MapPost("/purchase-requisitions/{purchaseRequisitionId:guid}/submit", PurchaseRequisitionsEndpoints.Submit)
            .Produces<PurchaseRequisitionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPut("/purchase-requisitions/{purchaseRequisitionId:guid}", PurchaseRequisitionsEndpoints.Revise)
            .Produces<PurchaseRequisitionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/purchase-requisitions/{purchaseRequisitionId:guid}/cancel", PurchaseRequisitionsEndpoints.Cancel)
            .Produces<PurchaseRequisitionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/purchase-requisitions/{purchaseRequisitionId:guid}/approve", PurchaseRequisitionsEndpoints.Approve)
            .Produces<PurchaseRequisitionView>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/rfqs", RfqsEndpoints.List)
            .Produces<PageView<RfqView>>()
            .WithPaging();
        group.MapPost("/rfqs", RfqsEndpoints.Create)
            .Produces<RfqView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPost("/rfqs/{rfqId:guid}/quotations", RfqsEndpoints.RecordQuotation)
            .Produces<SupplierQuotationView>(StatusCodes.Status201Created);
        group.MapGet("/rfqs/{rfqId:guid}/comparison", RfqsEndpoints.Comparison)
            .Produces<QuotationComparisonView>();
        group.MapPost("/rfqs/{rfqId:guid}/close", RfqsEndpoints.Close)
            .Produces<RfqView>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/purchase-orders", PurchaseOrdersEndpoints.List)
            .Produces<PageView<PurchaseOrderView>>()
            .WithPaging();
        group.MapPost("/purchase-orders", PurchaseOrdersEndpoints.Create)
            .Produces<PurchaseOrderView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/purchase-orders/{purchaseOrderId:guid}", PurchaseOrdersEndpoints.Get)
            .Produces<PurchaseOrderView>()
            .WithETag();
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/link-sales-order", PurchaseOrdersEndpoints.LinkSalesOrder)
            .Produces<PurchaseOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPut("/purchase-orders/{purchaseOrderId:guid}", PurchaseOrdersEndpoints.Revise)
            .Produces<PurchaseOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/purchase-orders/{purchaseOrderId:guid}/versions", PurchaseOrdersEndpoints.GetVersions)
            .Produces<PurchaseOrderVersionHistoryView>()
            .WithETag();
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/issue", PurchaseOrderLifecycleEndpoints.Issue)
            .Produces<PurchaseOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/reject", PurchaseOrderLifecycleEndpoints.Reject)
            .Produces<PurchaseOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/submit", PurchaseOrderLifecycleEndpoints.Submit)
            .Produces<PurchaseOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/approve", PurchaseOrderLifecycleEndpoints.Approve)
            .Produces<PurchaseOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/amend", PurchaseOrderLifecycleEndpoints.Amend)
            .Produces<PurchaseOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/cancel", PurchaseOrderLifecycleEndpoints.Cancel)
            .Produces<PurchaseOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/waive", PurchaseOrderLifecycleEndpoints.Waive)
            .Produces<PurchaseOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/close", PurchaseOrderLifecycleEndpoints.Close)
            .Produces<PurchaseOrderView>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/procurement/settings", ProcurementSettingsEndpoints.Get)
            .Produces<ProcurementSettingsView>();
        group.MapPut("/procurement/settings", ProcurementSettingsEndpoints.Update)
            .Produces<ProcurementSettingsView>();
        group.MapGet("/supplier-invoices/{supplierInvoiceId:guid}/match-result", MatchResultEndpoint.Get)
            .Produces<MatchResultView>();
        group.MapPost("/supplier-invoices/{supplierInvoiceId:guid}/match-result/clear", MatchResultEndpoint.Clear)
            .Produces<MatchResultView>();

        group.MapGet("/goods-receipts", GoodsReceiptsEndpoints.List)
            .Produces<PageView<GoodsReceiptView>>()
            .WithPaging();
        group.MapPost("/goods-receipts", GoodsReceiptsEndpoints.Create)
            .Produces<GoodsReceiptView>()
            .Produces<GoodsReceiptView>(StatusCodes.Status201Created)
            .WithIdempotencyKey();
        group.MapPost("/integration/goods-receipts", GoodsReceiptIntakeEndpoint.Intake)
            .Produces<GoodsReceiptView>(StatusCodes.Status201Created)
            .Produces<GoodsReceiptView>()
            .WithIdempotencyKey();
        group.MapGet("/goods-receipts/{goodsReceiptId:guid}", GoodsReceiptsEndpoints.Get)
            .Produces<GoodsReceiptView>();
        group.MapPost("/goods-receipts/{goodsReceiptId:guid}/post", GoodsReceiptsEndpoints.Post)
            .Produces<GoodsReceiptView>()
            .WithIdempotencyKey();
        group.MapPost("/goods-receipts/{goodsReceiptId:guid}/reverse", GoodsReceiptsEndpoints.Reverse)
            .Produces<GoodsReceiptView>()
            .WithIdempotencyKey();

        group.MapGet("/purchase-returns", PurchaseReturnsEndpoints.List)
            .Produces<PageView<PurchaseReturnView>>()
            .WithPaging();
        group.MapPost("/purchase-returns", PurchaseReturnsEndpoints.Create)
            .Produces<PurchaseReturnView>()
            .Produces<PurchaseReturnView>(StatusCodes.Status201Created)
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapGet("/purchase-returns/{purchaseReturnId:guid}", PurchaseReturnsEndpoints.Get)
            .Produces<PurchaseReturnView>()
            .WithETag();
        group.MapPost("/purchase-returns/{purchaseReturnId:guid}/complete", PurchaseReturnsEndpoints.Complete)
            .Produces<PurchaseReturnView>()
            .WithIfMatch()
            .WithETag()
            .WithIdempotencyKey();

        group.MapGet("/suppliers/{supplierId:guid}/delivery-performance", DeliveryPerformanceEndpoint.Handle)
            .Produces<DeliveryPerformanceView>();

        return app;
    }
}
