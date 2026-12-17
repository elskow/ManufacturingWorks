using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Procurement;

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
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        var lines = await PurchaseOrderQueries.LinesAsync(database, tenantId, purchaseOrderId, cancellationToken);
        var tolerance = ProcurementSettings.MatchTolerancePercent(configuration);
        var computations = Matching.Compute(lines, tolerance);
        var total = order.Currency;

        var views = computations
            .Select(line => new MatchResultLineView(
                line.PurchaseOrderLineId,
                Matching.LineStatus(line),
                Format.Quantity(line.OrderedQuantity, line.Uom),
                Format.Quantity(line.ReceivedQuantity, line.Uom),
                Format.Quantity(line.InvoicedQuantity, line.Uom),
                Format.Quantity(line.QuantityVariance, line.Uom),
                Format.Money(line.PriceVariance, total),
                Format.Money(line.AmountVariance, total),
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
