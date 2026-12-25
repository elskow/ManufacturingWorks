using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Sales;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

public static class SalesModule
{
    public static IServiceCollection AddSalesModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Sales")
                               ?? configuration.GetConnectionString("Platform");

        services.AddDbContextPool<SalesDbContext>(options => options.UseNpgsql(connectionString), 64);
        services.AddOutboxFeed<SalesDbContext, OutboxMessage>("Sales");
        services.AddHttpContextAccessor();
        services.AddScoped<IReserveDemandSource, SalesReserveDemandSource>();
        services.AddScoped<ISalesOrderCommitmentReader, SalesOrderCommitmentReader>();
        services.AddScoped<IOpenSalesOrderLineReader, OpenSalesOrderLineReader>();
        services.AddScoped<IShipmentReader, ShipmentReader>();
        services.AddScoped<IUomUsageReader, SalesUomUsageReader>();
        services.AddScoped<IBusinessPartnerUsageReader, SalesBusinessPartnerUsageReader>();
        services.AddScoped<ISalesDemandReader, SalesDemandReader>();
        services.AddScoped<IOpenScopeTransactionReader, SalesScopeTransactionReader>();
        services.AddScoped<IAttachmentEntityValidator, SalesAttachmentEntityValidator>();
        services.AddHostedService<GoodsIssueInboxWorker>();
        services.AddScoped<ITenantExportContributor, SalesTenantExportContributor>();

        return services;
    }

    public static IEndpointRouteBuilder MapSalesModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/quotations", QuotationsEndpoints.List)
            .Produces<PageView<QuotationView>>()
            .WithPaging();
        group.MapPost("/quotations", QuotationsEndpoints.Create)
            .Produces<QuotationView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/quotations/{quotationId:guid}", QuotationsEndpoints.Get)
            .Produces<QuotationView>()
            .WithETag();
        group.MapGet("/quotations/{quotationId:guid}/document", SalesDocumentEndpoints.Quotation)
            .Produces<string>(StatusCodes.Status200OK, "text/html")
            .WithETag();
        group.MapPost("/quotations/{quotationId:guid}/issue", QuotationsEndpoints.Issue)
            .Produces<QuotationView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/quotations/{quotationId:guid}/accept", QuotationsEndpoints.Accept)
            .Produces<QuotationView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/quotations/{quotationId:guid}/reject", QuotationsEndpoints.Reject)
            .Produces<QuotationView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/quotations/{quotationId:guid}/revisions", QuotationsEndpoints.CreateRevision)
            .Produces<QuotationRevisionView>(StatusCodes.Status201Created)
            .WithIfMatch()
            .WithETag();
        group.MapGet("/quotations/{quotationId:guid}/revisions", QuotationsEndpoints.ListRevisions)
            .Produces<PageView<QuotationRevisionView>>()
            .WithPaging();
        group.MapGet("/quotations/{quotationId:guid}/revisions/{revisionId:guid}", QuotationsEndpoints.GetRevision)
            .Produces<QuotationRevisionView>()
            .WithETag();
        group.MapPut("/quotations/{quotationId:guid}/revisions/{revisionId:guid}", QuotationsEndpoints.UpdateRevision)
            .Produces<QuotationRevisionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/quotations/{quotationId:guid}/revisions/{revisionId:guid}/issue",
                QuotationsEndpoints.IssueRevision)
            .Produces<QuotationRevisionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/quotations/{quotationId:guid}/revisions/{revisionId:guid}/accept",
                QuotationsEndpoints.AcceptRevision)
            .Produces<QuotationRevisionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/quotations/{quotationId:guid}/revisions/{revisionId:guid}/reject",
                QuotationsEndpoints.RejectRevision)
            .Produces<QuotationRevisionView>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/sales-orders", SalesOrdersEndpoints.List)
            .Produces<PageView<SalesOrderView>>()
            .WithPaging();
        group.MapPost("/sales-orders", SalesOrdersEndpoints.Create)
            .Produces<SalesOrderView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPost("/integration/sales-orders", SalesOrderIntakeEndpoint.Intake)
            .Produces<SalesOrderView>(StatusCodes.Status201Created)
            .Produces<SalesOrderView>()
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapGet("/integration/marketplace-connectors", MarketplaceConnectorsEndpoints.List)
            .Produces<PageView<MarketplaceConnectorView>>()
            .WithPaging();
        group.MapGet("/integration/marketplace-connectors/{connectorId:guid}", MarketplaceConnectorsEndpoints.Get)
            .Produces<MarketplaceConnectorView>()
            .WithETag();
        group.MapPost("/integration/marketplace-connectors", MarketplaceConnectorsEndpoints.Create)
            .Produces<MarketplaceConnectorView>(StatusCodes.Status201Created)
            .WithETag(StatusCodes.Status201Created);
        group.MapPut("/integration/marketplace-connectors/{connectorId:guid}", MarketplaceConnectorsEndpoints.Update)
            .Produces<MarketplaceConnectorView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/integration/marketplaces/{provider}/orders", MarketplaceConnectorsEndpoints.Intake)
            .Produces<SalesOrderView>(StatusCodes.Status201Created)
            .Produces<SalesOrderView>()
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapPost("/sales/pricing-preview", SalesPricingPreviewEndpoint.Preview)
            .Produces<SalesPricePreviewView>();
        group.MapGet("/sales-orders/{salesOrderId:guid}", SalesOrdersEndpoints.Get)
            .Produces<SalesOrderView>()
            .WithETag();
        group.MapGet("/sales-orders/{salesOrderId:guid}/document", SalesDocumentEndpoints.SalesOrder)
            .Produces<string>(StatusCodes.Status200OK, "text/html")
            .WithETag();
        group.MapPost("/sales-orders/{salesOrderId:guid}/link-purchase-order", SalesOrdersEndpoints.LinkPurchaseOrder)
            .Produces<SalesOrderView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        group.MapPost("/sales-orders/{salesOrderId:guid}/confirm", OrderLifecycleEndpoints.Confirm)
            .Produces<SalesOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/sales-orders/{salesOrderId:guid}/reserve", OrderLifecycleEndpoints.Reserve)
            .Produces<SalesOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/sales-orders/{salesOrderId:guid}/cancel", OrderLifecycleEndpoints.Cancel)
            .Produces<SalesOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/sales-orders/{salesOrderId:guid}/reject", OrderLifecycleEndpoints.Reject)
            .Produces<SalesOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/sales-orders/{salesOrderId:guid}/lines/{lineId:guid}/cancel",
                OrderLifecycleEndpoints.CancelLine)
            .Produces<SalesOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/sales-orders/{salesOrderId:guid}/amendments", SalesOrderAmendmentEndpoints.Amend)
            .Produces<SalesOrderView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        group.MapGet("/sales-orders/{salesOrderId:guid}/amendments", SalesOrderAmendmentEndpoints.List)
            .Produces<PageView<SalesOrderAmendmentView>>()
            .WithPaging();

        group.MapGet("/delivery-requests", DeliveryRequestsEndpoints.List)
            .Produces<PageView<DeliveryRequestView>>()
            .WithPaging();
        group.MapPost("/delivery-requests", DeliveryRequestsEndpoints.Create)
            .Produces<DeliveryRequestView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/delivery-requests/{deliveryRequestId:guid}", DeliveryRequestsEndpoints.Get)
            .Produces<DeliveryRequestView>()
            .WithETag();
        group.MapGet("/deliveries/{deliveryRequestId:guid}/document", SalesDocumentEndpoints.Delivery)
            .Produces<string>(StatusCodes.Status200OK, "text/html")
            .WithETag();
        group.MapPost("/delivery-requests/{deliveryRequestId:guid}/confirm", DeliveryPosting.Confirm)
            .Produces<DeliveryRequestView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        group.MapPost("/deliveries/{deliveryRequestId:guid}/cancel", DeliveryRequestsEndpoints.Cancel)
            .Produces<DeliveryRequestView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        group.MapPost("/delivery-requests/{deliveryRequestId:guid}/cancel",
                DeliveryRequestsEndpoints.CancelByDeliveryRequest)
            .Produces<DeliveryRequestView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        var fulfillment = app.MapGroup("/api/v1/sales").RequireAuthorization();
        fulfillment.MapPost("/deliveries/{deliveryRequestId:guid}/ship", DeliveryPosting.Ship)
            .Produces<DeliveryRequestView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        fulfillment.MapPut("/deliveries/{deliveryRequestId:guid}/instructions", DeliveryInstructionsEndpoints.Update)
            .Produces<DeliveryRequestView>()
            .WithIfMatch()
            .WithETag();
        fulfillment.MapGet("/deliveries/{deliveryRequestId:guid}/packing", PackingEndpoints.Get)
            .Produces<DeliveryPackingView>()
            .WithETag();
        fulfillment.MapPost("/deliveries/{deliveryRequestId:guid}/packing", PackingEndpoints.Record)
            .Produces<DeliveryPackingView>()
            .WithIfMatch()
            .WithETag();
        fulfillment.MapPost("/deliveries/{deliveryRequestId:guid}/pick-tasks", PickTaskEndpoints.Create)
            .Produces<PickTaskView>()
            .Produces<PickTaskView>(StatusCodes.Status201Created)
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        fulfillment.MapGet("/pick-tasks", PickTaskEndpoints.List)
            .Produces<PageView<PickTaskView>>()
            .WithPaging();
        fulfillment.MapGet("/pick-tasks/{pickTaskId:guid}", PickTaskEndpoints.Get)
            .Produces<PickTaskView>()
            .WithETag();
        fulfillment.MapPost("/pick-tasks/{pickTaskId:guid}/record-picks", PickTaskEndpoints.RecordPicks)
            .Produces<PickTaskView>()
            .WithIfMatch()
            .WithETag();
        fulfillment.MapPost("/pick-tasks/{pickTaskId:guid}/complete", PickTaskEndpoints.Complete)
            .Produces<PickTaskView>()
            .WithIfMatch()
            .WithETag();
        fulfillment.MapPost("/pick-tasks/{pickTaskId:guid}/cancel", PickTaskEndpoints.Cancel)
            .Produces<PickTaskView>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/sales/inbox-failures", SalesInboxEndpoints.ListFailures)
            .Produces<PageView<SalesInboxFailureView>>()
            .WithPaging();
        group.MapPost("/sales/inbox-failures/{eventId:guid}/retry", SalesInboxEndpoints.RetryFailure)
            .Produces(StatusCodes.Status204NoContent);

        group.MapPost("/deliveries/{deliveryRequestId:guid}/shipments", ShipmentEndpoints.Create)
            .Produces<ShipmentView>()
            .Produces<ShipmentView>(StatusCodes.Status201Created)
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        group.MapGet("/shipments", ShipmentEndpoints.List)
            .Produces<PageView<ShipmentView>>()
            .WithPaging();
        group.MapGet("/shipments/{shipmentId:guid}", ShipmentEndpoints.Get)
            .Produces<ShipmentView>()
            .WithETag();
        group.MapPatch("/shipments/{shipmentId:guid}", ShipmentEndpoints.Update)
            .Produces<ShipmentView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/shipments/{shipmentId:guid}/dispatch", ShipmentEndpoints.Dispatch)
            .Produces<ShipmentView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/shipments/{shipmentId:guid}/deliver", ShipmentEndpoints.Deliver)
            .Produces<ShipmentView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/shipments/{shipmentId:guid}/proof-of-delivery", ShipmentEndpoints.Deliver)
            .Produces<ShipmentView>()
            .WithIfMatch()
            .WithETag();
        group.MapPatch("/shipments/{shipmentId:guid}/proof-of-delivery", ShipmentEndpoints.UpdateProofOfDelivery)
            .Produces<ShipmentView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/shipments/{shipmentId:guid}/events", ShipmentEndpoints.RecordEvent)
            .Produces<ShipmentView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/shipments/{shipmentId:guid}/cancel", ShipmentEndpoints.Cancel)
            .Produces<ShipmentView>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/customer-invoice-requests", CustomerInvoiceRequestsEndpoints.List)
            .Produces<PageView<CustomerInvoiceRequestView>>()
            .WithPaging();
        group.MapPost("/customer-invoice-requests", CustomerInvoiceRequestsEndpoints.Create)
            .Produces<CustomerInvoiceRequestView>()
            .Produces<CustomerInvoiceRequestView>(StatusCodes.Status201Created)
            .WithIdempotencyKey();

        group.MapGet("/sales-returns", SalesReturnsEndpoints.List)
            .Produces<PageView<SalesReturnView>>()
            .WithPaging();
        group.MapGet("/sales-returns/{salesReturnId:guid}", SalesReturnsEndpoints.Get)
            .Produces<SalesReturnView>()
            .WithETag();
        group.MapGet("/sales-returns/{salesReturnId:guid}/document", SalesDocumentEndpoints.Return)
            .Produces<string>(StatusCodes.Status200OK, "text/html")
            .WithETag();
        group.MapPost("/sales-returns", SalesReturnsEndpoints.Create)
            .Produces<SalesReturnView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPost("/sales-returns/{salesReturnId:guid}/authorize", SalesReturnsEndpoints.Authorize)
            .Produces<SalesReturnView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        group.MapPost("/sales-returns/{salesReturnId:guid}/cancel", SalesReturnsEndpoints.Cancel)
            .Produces<SalesReturnView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();

        return app;
    }
}