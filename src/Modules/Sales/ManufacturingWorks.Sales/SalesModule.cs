using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Sales;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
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

        services.AddDbContextPool<SalesDbContext>(options => options.UseNpgsql(connectionString), poolSize: 64);
        services.AddOutboxFeed<SalesDbContext, OutboxMessage>("Sales");
        services.AddHttpContextAccessor();
        services.AddScoped<IReserveDemandSource, SalesReserveDemandSource>();
        services.AddScoped<ISalesOrderCommitmentReader, SalesOrderCommitmentReader>();
        services.AddScoped<IOpenSalesOrderLineReader, OpenSalesOrderLineReader>();
        services.AddScoped<ISalesDemandReader, SalesDemandReader>();
        services.AddScoped<IOpenScopeTransactionReader, SalesScopeTransactionReader>();
        services.AddHostedService<GoodsIssueInboxWorker>();

        return services;
    }

    public static IEndpointRouteBuilder MapSalesModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/quotations", QuotationsEndpoints.List);
        group.MapPost("/quotations", QuotationsEndpoints.Create);
        group.MapGet("/quotations/{quotationId:guid}", QuotationsEndpoints.Get);
        group.MapPost("/quotations/{quotationId:guid}/issue", QuotationsEndpoints.Issue);
        group.MapPost("/quotations/{quotationId:guid}/accept", QuotationsEndpoints.Accept);

        group.MapGet("/sales-orders", SalesOrdersEndpoints.List);
        group.MapPost("/sales-orders", SalesOrdersEndpoints.Create);
        group.MapGet("/sales-orders/{salesOrderId:guid}", SalesOrdersEndpoints.Get);
        group.MapPost("/sales-orders/{salesOrderId:guid}/link-purchase-order", SalesOrdersEndpoints.LinkPurchaseOrder);
        group.MapPost("/sales-orders/{salesOrderId:guid}/confirm", OrderLifecycleEndpoints.Confirm);
        group.MapPost("/sales-orders/{salesOrderId:guid}/reserve", OrderLifecycleEndpoints.Reserve);
        group.MapPost("/sales-orders/{salesOrderId:guid}/cancel", OrderLifecycleEndpoints.Cancel);
        group.MapPost("/sales-orders/{salesOrderId:guid}/reject", OrderLifecycleEndpoints.Reject);
        group.MapPost("/sales-orders/{salesOrderId:guid}/lines/{lineId:guid}/cancel", OrderLifecycleEndpoints.CancelLine);

        group.MapGet("/delivery-requests", DeliveryRequestsEndpoints.List);
        group.MapPost("/delivery-requests", DeliveryRequestsEndpoints.Create);
        group.MapGet("/delivery-requests/{deliveryRequestId:guid}", DeliveryRequestsEndpoints.Get);
        group.MapPost("/delivery-requests/{deliveryRequestId:guid}/confirm", DeliveryPosting.Confirm);

        group.MapGet("/customer-invoice-requests", CustomerInvoiceRequestsEndpoints.List);
        group.MapPost("/customer-invoice-requests", CustomerInvoiceRequestsEndpoints.Create);

        group.MapGet("/sales-returns", SalesReturnsEndpoints.List);
        group.MapGet("/sales-returns/{salesReturnId:guid}", SalesReturnsEndpoints.Get);
        group.MapPost("/sales-returns", SalesReturnsEndpoints.Create);
        group.MapPost("/sales-returns/{salesReturnId:guid}/authorize", SalesReturnsEndpoints.Authorize);

        return app;
    }
}
