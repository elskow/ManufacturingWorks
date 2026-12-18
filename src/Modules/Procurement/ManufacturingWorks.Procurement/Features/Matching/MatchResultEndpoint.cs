using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Procurement;

internal static class MatchResultEndpoint
{
    internal static async Task<IResult> Get(
        Guid supplierInvoiceId,
        IProcurementMatching procurementMatching,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var result = await procurementMatching.GetMatchResult(
            session.RequiredTenantId,
            supplierInvoiceId,
            cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No supplier invoice match matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.Read, result.LegalEntityId, cancellationToken);

        return Results.Ok(View(result));
    }

    internal static MatchResultView View(MatchResult result) =>
        new(
            result.Id,
            result.SupplierInvoiceId,
            result.SupplierInvoiceNumber,
            result.LegalEntityId,
            result.PurchaseOrderId,
            result.GoodsReceiptId,
            result.Currency,
            result.Status,
            result.ComparedAt,
            result.Lines
                .Select(line => new MatchResultLineView(
                    line.SupplierInvoiceLineId,
                    line.PurchaseOrderLineId,
                    line.ItemId,
                    line.Uom,
                    line.Status,
                    Format.Quantity(line.OrderedQuantity, line.Uom),
                    Format.Quantity(line.ReceivedQuantity, line.Uom),
                    Format.Quantity(line.InvoicedQuantity, line.Uom),
                    Format.Money(line.InvoiceUnitPrice, result.Currency),
                    Format.Money(line.OrderUnitPrice, result.Currency),
                    Format.Quantity(line.QuantityVariance, line.Uom),
                    Format.Money(line.PriceVariance.Amount, line.PriceVariance.Currency),
                    Format.Money(line.AmountVariance.Amount, line.AmountVariance.Currency),
                    line.WithinTolerance,
                    line.OverrideReason,
                    line.OverrideActorUserId,
                    line.OverriddenAt))
                .ToList());
}
