using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace ManufacturingWorks.Api;

internal static class ApiOpenApi
{
    internal const string AuthScheme = "bearerAuth";
    internal const string ProblemSchemaId = "Problem";
    internal const string ProblemResponseId = "Problem";

    internal static readonly IReadOnlyDictionary<string, string> TagDescriptions =
        new Dictionary<string, string>
        {
            ["Platform"] = "Tenancy, organization, identity, access, numbering, approvals, audit, and webhooks.",
            ["MasterData"] = "Items, units, business partners, terms, prices, currencies, and exchange rates.",
            ["Inventory"] = "Stock ledger, reservations, status, valuation, and genealogy.",
            ["Procurement"] = "Requisitions, quotations, purchase orders, receipts, matching, and returns.",
            ["Manufacturing"] = "Definitions, work centers, planning, production orders, and execution.",
            ["Sales"] = "Quotations, orders, deliveries, returns, and invoice requests.",
            ["Quality"] = "Inspection plans, inspections, nonconformances, dispositions, and corrective actions.",
            ["Accounting"] = "Accounts, journals, payables, receivables, tax, periods, assets, and statements.",
            ["Reporting"] = "Read-only live reports for operations, finance, and traceability."
        };

    internal static IServiceCollection AddApiOpenApi(this IServiceCollection services)
    {
        services.AddOpenApi("v1", options =>
        {
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
            options.CreateSchemaReferenceId = ApiSchemaReferenceIds.Discover().Resolve;
            options.ShouldInclude = IsApiDescription;
            options.AddDocumentTransformer<ApiOpenApiDocumentTransformer>();
            options.AddOperationTransformer<ApiOpenApiOperationTransformer>();
        });

        return services;
    }

    private static bool IsApiDescription(ApiDescription description)
    {
        var path = description.RelativePath;
        return path is not null
            && path.TrimStart('/').StartsWith("api/v1/", StringComparison.Ordinal);
    }
}
