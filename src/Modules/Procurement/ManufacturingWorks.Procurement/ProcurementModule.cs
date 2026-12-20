using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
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
        services.AddScoped<IProcurementSupplyReader, PurchaseOrderSupplyReader>();
        services.AddScoped<IPurchaseRequisitionSuggester, PurchaseRequisitionSuggester>();
        services.AddScoped<IOpenScopeTransactionReader, ProcurementScopeTransactionReader>();
        services.AddOutboxFeed<ProcurementDbContext, OutboxMessage>("Procurement");

        return services;
    }

    public static IEndpointRouteBuilder MapProcurementModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/purchase-requisitions", PurchaseRequisitionsEndpoints.List);
        group.MapPost("/purchase-requisitions", PurchaseRequisitionsEndpoints.Create);
        group.MapGet("/purchase-requisitions/{purchaseRequisitionId:guid}", PurchaseRequisitionsEndpoints.Get);
        group.MapPost("/purchase-requisitions/{purchaseRequisitionId:guid}/submit", PurchaseRequisitionsEndpoints.Submit);
        group.MapPost("/purchase-requisitions/{purchaseRequisitionId:guid}/approve", PurchaseRequisitionsEndpoints.Approve);

        group.MapGet("/rfqs", RfqsEndpoints.List);
        group.MapPost("/rfqs", RfqsEndpoints.Create);
        group.MapPost("/rfqs/{rfqId:guid}/quotations", RfqsEndpoints.RecordQuotation);
        group.MapGet("/rfqs/{rfqId:guid}/comparison", RfqsEndpoints.Comparison);
        group.MapPost("/rfqs/{rfqId:guid}/close", RfqsEndpoints.Close);

        group.MapGet("/purchase-orders", PurchaseOrdersEndpoints.List);
        group.MapPost("/purchase-orders", PurchaseOrdersEndpoints.Create);
        group.MapGet("/purchase-orders/{purchaseOrderId:guid}", PurchaseOrdersEndpoints.Get);
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/link-sales-order", PurchaseOrdersEndpoints.LinkSalesOrder);
        group.MapGet("/purchase-orders/{purchaseOrderId:guid}/versions", PurchaseOrdersEndpoints.GetVersions);
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/issue", PurchaseOrderLifecycleEndpoints.Issue);
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/reject", PurchaseOrderLifecycleEndpoints.Reject);
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/submit", PurchaseOrderLifecycleEndpoints.Submit);
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/approve", PurchaseOrderLifecycleEndpoints.Approve);
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/amend", PurchaseOrderLifecycleEndpoints.Amend);
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/cancel", PurchaseOrderLifecycleEndpoints.Cancel);
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/waive", PurchaseOrderLifecycleEndpoints.Waive);
        group.MapPost("/purchase-orders/{purchaseOrderId:guid}/close", PurchaseOrderLifecycleEndpoints.Close);

        group.MapGet("/procurement/settings", ProcurementSettingsEndpoints.Get);
        group.MapPut("/procurement/settings", ProcurementSettingsEndpoints.Update);
        group.MapGet("/supplier-invoices/{supplierInvoiceId:guid}/match-result", MatchResultEndpoint.Get);
        group.MapPost("/supplier-invoices/{supplierInvoiceId:guid}/match-result/clear", MatchResultEndpoint.Clear);

        group.MapGet("/goods-receipts", GoodsReceiptsEndpoints.List);
        group.MapPost("/goods-receipts", GoodsReceiptsEndpoints.Create);
        group.MapGet("/goods-receipts/{goodsReceiptId:guid}", GoodsReceiptsEndpoints.Get);
        group.MapPost("/goods-receipts/{goodsReceiptId:guid}/post", GoodsReceiptsEndpoints.Post);

        group.MapGet("/purchase-returns", PurchaseReturnsEndpoints.List);
        group.MapPost("/purchase-returns", PurchaseReturnsEndpoints.Create);
        group.MapGet("/purchase-returns/{purchaseReturnId:guid}", PurchaseReturnsEndpoints.Get);
        group.MapPost("/purchase-returns/{purchaseReturnId:guid}/complete", PurchaseReturnsEndpoints.Complete);

        group.MapGet("/suppliers/{supplierId:guid}/delivery-performance", DeliveryPerformanceEndpoint.Handle);

        return app;
    }
}
