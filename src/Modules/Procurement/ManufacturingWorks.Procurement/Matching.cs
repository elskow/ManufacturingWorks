using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Procurement;

internal sealed record MatchLineComputation(
    Guid PurchaseOrderLineId,
    string Uom,
    decimal OrderedQuantity,
    decimal ReceivedQuantity,
    decimal InvoicedQuantity,
    decimal QuantityVariance,
    decimal PriceVariance,
    decimal AmountVariance,
    bool WithinTolerance);

internal static class Matching
{
    internal static IReadOnlyList<MatchLineComputation> Compute(
        IEnumerable<PurchaseOrderLine> lines,
        decimal tolerancePercent)
    {
        var results = new List<MatchLineComputation>();

        foreach (var line in lines.OrderBy(x => x.LineNumber))
        {
            var ordered = ProcurementFormat.RoundQuantity(line.OrderedQuantity);
            var received = ProcurementFormat.RoundQuantity(line.ReceivedQuantity);
            var invoiced = ProcurementFormat.RoundQuantity(line.InvoicedQuantity);
            var quantityVariance = invoiced > 0
                ? ProcurementFormat.RoundQuantity(invoiced - received)
                : ProcurementFormat.RoundQuantity(received - ordered);
            var priceVariance = 0m;
            var amountVariance = ProcurementFormat.RoundMoney(quantityVariance * line.UnitPrice);
            var quantityTolerance = ordered * tolerancePercent / 100m;
            var priceTolerance = Math.Abs(line.UnitPrice) * tolerancePercent / 100m;
            var withinTolerance = Math.Abs(quantityVariance) <= quantityTolerance
                && Math.Abs(priceVariance) <= priceTolerance;

            results.Add(new MatchLineComputation(
                line.Id,
                line.Uom,
                ordered,
                received,
                invoiced,
                quantityVariance,
                priceVariance,
                amountVariance,
                withinTolerance));
        }

        return results;
    }

    internal static string Status(IReadOnlyList<MatchLineComputation> lines) =>
        lines.All(x => x.WithinTolerance) ? "matched" : "exception";

    internal static string LineStatus(MatchLineComputation line) =>
        line.WithinTolerance ? "passed" : "exception";
}

public sealed class MatchResultReader(
    ProcurementDbContext database,
    IHttpContextAccessor httpContextAccessor,
    IConfiguration configuration) : IMatchResultReader
{
    public async Task<MatchResult> Get(Guid purchaseOrderId, CancellationToken cancellationToken)
    {
        var session = ProcurementRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;

        var order = await PurchaseOrderQueries.FindAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase order matches the identifier.");

        var lines = await PurchaseOrderQueries.LinesAsync(database, tenantId, purchaseOrderId, cancellationToken);
        var tolerance = ProcurementSettings.MatchTolerancePercent(configuration);
        var computations = Matching.Compute(lines, tolerance);

        return new MatchResult(
            order.Id,
            Matching.Status(computations),
            computations
                .Select(line => new MatchLineResult(
                    line.PurchaseOrderLineId,
                    line.OrderedQuantity,
                    line.ReceivedQuantity,
                    line.InvoicedQuantity,
                    line.QuantityVariance,
                    new Money(line.PriceVariance, order.Currency),
                    new Money(line.AmountVariance, order.Currency),
                    line.WithinTolerance))
                .ToList());
    }
}

internal static class MatchResultEndpoint
{
    internal static async Task<IResult> Handle(
        Guid purchaseOrderId,
        ProcurementDbContext database,
        IConfiguration configuration,
        System.Security.Claims.ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);
        var tenantId = session.RequiredTenantId;

        var order = await PurchaseOrderQueries.FindAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase order matches the identifier.");

        var lines = await PurchaseOrderQueries.LinesAsync(database, tenantId, purchaseOrderId, cancellationToken);
        var tolerance = ProcurementSettings.MatchTolerancePercent(configuration);
        var computations = Matching.Compute(lines, tolerance);
        var total = order.Currency;

        var views = computations
            .Select(line => new MatchResultLineView(
                line.PurchaseOrderLineId,
                Matching.LineStatus(line),
                ProcurementFormat.Quantity(line.OrderedQuantity, line.Uom),
                ProcurementFormat.Quantity(line.ReceivedQuantity, line.Uom),
                ProcurementFormat.Quantity(line.InvoicedQuantity, line.Uom),
                ProcurementFormat.Quantity(line.QuantityVariance, line.Uom),
                ProcurementFormat.Money(line.PriceVariance, total),
                ProcurementFormat.Money(line.AmountVariance, total),
                line.WithinTolerance))
            .ToList();

        return Results.Ok(new MatchResultView(
            order.Id,
            null,
            Matching.Status(computations),
            DateTimeOffset.UtcNow,
            views));
    }
}
