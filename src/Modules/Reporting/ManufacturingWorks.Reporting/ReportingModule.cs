using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Reporting;

public static class ReportingModule
{
    public static IServiceCollection AddReportingModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Reporting")
            ?? configuration.GetConnectionString("Platform");

        return services.AddReportingModule(connectionString);
    }

    public static IServiceCollection AddReportingModule(
        this IServiceCollection services,
        string? connectionString)
    {
        services.AddDbContextPool<ReportingDbContext>(options => options.UseNpgsql(connectionString), poolSize: 64);
        services.AddHttpContextAccessor();

        return services;
    }

    public static IEndpointRouteBuilder MapReportingModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/reports/inventory-balances", InventoryReports.InventoryBalances);
        group.MapGet("/reports/inventory-movements", InventoryReports.InventoryMovements);
        group.MapGet("/reports/stock-aging", InventoryReports.StockAging);
        group.MapGet("/reports/procurement-spend", ProcurementReports.ProcurementSpend);
        group.MapGet("/reports/supplier-performance", ProcurementReports.SupplierPerformance);
        group.MapGet("/reports/open-purchase-orders", ProcurementReports.OpenPurchaseOrders);
        group.MapGet("/reports/sales-fulfillment", SalesReports.SalesFulfillment);
        group.MapGet("/reports/sales-margin", SalesReports.SalesMargin);
        group.MapGet("/reports/outstanding-invoices", SalesReports.OutstandingInvoices);
        group.MapGet("/reports/production-output", ManufacturingReports.ProductionOutput);
        group.MapGet("/reports/production-variance", ManufacturingReports.ProductionVariance);
        group.MapGet("/reports/production-scrap", ManufacturingReports.ProductionScrap);
        group.MapGet("/reports/quality-metrics", QualityReports.QualityMetrics);
        group.MapGet("/reports/group-summary", GroupReports.GroupSummary);
        group.MapGet("/reports/intercompany", GroupReports.Intercompany);
        group.MapGet("/reports/group-financials", GroupReports.GroupFinancials);
        group.MapGet("/reports/lot-genealogy", InventoryReports.LotGenealogy);
        group.MapGet("/reports/financial-statements/{statement}", FinancialReports.FinancialStatement);
        group.MapGet("/reports/ap-aging", FinancialReports.ApAging);

        return app;
    }
}
