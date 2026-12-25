using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Reporting;

public static class ReportingModule
{
    private static readonly string[] CsvMediaTypes = ["text/csv"];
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
        services.AddScoped<ITenantExportContributor, ReportingTenantExportContributor>();

        return services;
    }

    public static IEndpointRouteBuilder MapReportingModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();
        group.AddEndpointFilter<ReportExportFilter>();
        group.WithMetadata(
            new ApiQueryParameterMetadata(
                "format",
                false,
                null,
                "csv or json; omitted returns the report JSON."),
            new ProducesResponseTypeMetadata(
                StatusCodes.Status200OK,
                typeof(string),
                CsvMediaTypes));

        group.MapGet("/reports/inventory-balances", InventoryReports.InventoryBalances)
            .Produces<InventoryBalanceReport>();
        group.MapGet("/reports/inventory-movements", InventoryReports.InventoryMovements)
            .Produces<InventoryMovementReport>();
        group.MapGet("/reports/stock-aging", InventoryReports.StockAging)
            .Produces<StockAgingReport>();
        group.MapGet("/reports/stock-card", InventoryReports.StockCard)
            .Produces<StockCardReport>();
        group.MapGet("/reports/expiring-lots", InventoryReports.ExpiringLots)
            .Produces<ExpiringLotReport>();
        group.MapGet("/reports/below-minimum", InventoryReports.BelowMinimumStock)
            .Produces<BelowMinimumStockReport>();
        group.MapGet("/reports/dead-stock", InventoryReports.DeadStock)
            .Produces<DeadStockReport>();
        group.MapGet("/reports/count-variance", InventoryReports.CountVariance)
            .Produces<CountVarianceReport>();
        group.MapGet("/reports/procurement-spend", ProcurementReports.ProcurementSpend)
            .Produces<ProcurementSpendReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/supplier-performance", ProcurementReports.SupplierPerformance)
            .Produces<SupplierPerformanceReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/open-purchase-orders", ProcurementReports.OpenPurchaseOrders)
            .Produces<OpenPurchaseOrderReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/sales-fulfillment", SalesReports.SalesFulfillment)
            .Produces<SalesFulfillmentReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/sales-margin", SalesReports.SalesMargin)
            .Produces<SalesMarginReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/outstanding-invoices", SalesReports.OutstandingInvoices)
            .Produces<OutstandingInvoiceReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/production-output", ManufacturingReports.ProductionOutput)
            .Produces<ProductionOutputReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/production-variance", ManufacturingReports.ProductionVariance)
            .Produces<ProductionVarianceReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/production-scrap", ManufacturingReports.ProductionScrap)
            .Produces<ProductionScrapReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/quality-metrics", QualityReports.QualityMetrics)
            .Produces<QualityMetricsReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/quality-reason-pareto", QualityReports.QualityReasonPareto)
            .Produces<QualityReasonParetoReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/quality-disposition-outcomes", QualityReports.QualityDispositionOutcomes)
            .Produces<QualityDispositionOutcomeReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/capa-aging", QualityReports.CapaAging)
            .Produces<CapaAgingReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/supplier-quality", QualityReports.SupplierQuality)
            .Produces<SupplierQualityReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/group-summary", GroupReports.GroupSummary)
            .Produces<GroupSummaryReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/intercompany", GroupReports.Intercompany)
            .Produces<IntercompanyReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);
        group.MapGet("/reports/group-financials", GroupReports.GroupFinancials)
            .Produces<GroupFinancialReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true)
            .WithQueryParameter("consolidate", required: false, description: "When true, consolidates group financials across legal entities.", type: "boolean");
        group.MapGet("/reports/lot-genealogy", InventoryReports.LotGenealogy)
            .Produces<LotGenealogyReport>();
        group.MapGet("/reports/financial-statements/{statement}", FinancialReports.FinancialStatement)
            .Produces<FinancialStatementReport>();
        group.MapGet("/reports/ap-aging", FinancialReports.ApAging)
            .Produces<ApAgingReport>()
            .WithQueryParameter("legalEntityIds", required: true, format: "uuid", description: "One or more comma-separated legal entity identifiers.", array: true);

        return app;
    }
}
