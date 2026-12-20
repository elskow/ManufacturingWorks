using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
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
        ISupplierInvoiceReader supplierInvoices,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var result = await procurementMatching.GetMatchResult(
            tenantId,
            supplierInvoiceId,
            cancellationToken);

        if (result is null)
        {
            var invoice = await supplierInvoices.GetForMatching(tenantId, supplierInvoiceId, cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No supplier invoice matches the identifier.");

            await scopeAuthorizer.Demand(ProcurementPermissions.Read, invoice.LegalEntityId, cancellationToken);

            result = await procurementMatching.Evaluate(
                new SupplierInvoiceMatchRequest(
                    tenantId,
                    invoice.Id,
                    invoice.Number,
                    invoice.LegalEntityId,
                    invoice.SupplierId,
                    invoice.PurchaseOrderId,
                    invoice.GoodsReceiptId,
                    invoice.Lines
                        .Select(x => new SupplierInvoiceLineMatch(x.ItemId, x.Quantity, x.UnitPrice, x.Uom, x.LineId))
                        .ToList(),
                    invoice.Currency,
                    invoice.InvoiceDate),
                cancellationToken);

            return Results.Ok(View(result));
        }

        await scopeAuthorizer.Demand(ProcurementPermissions.Read, result.LegalEntityId, cancellationToken);

        return Results.Ok(View(result));
    }

    internal static async Task<IResult> Clear(
        Guid supplierInvoiceId,
        ClearMatchExceptionsRequest? body,
        IProcurementMatching procurementMatching,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var existing = await procurementMatching.GetMatchResult(
            session.RequiredTenantId,
            supplierInvoiceId,
            cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No supplier invoice match matches the identifier.");

        if (!await scopeAuthorizer.Allows(
                ProcurementPermissions.MatchOverride,
                existing.LegalEntityId,
                cancellationToken))
        {
            throw new Rejection(
                ProcurementRejections.MatchOverrideForbidden,
                "Clearing a three-way match exception requires the procurement.match.override permission at this legal entity.",
                new Dictionary<string, string>
                {
                    ["matchResultId"] = existing.Id.ToString(),
                    ["supplierInvoiceId"] = existing.SupplierInvoiceId.ToString(),
                });
        }

        var lines = body?.Lines?
            .Select(line => new MatchExceptionClearLine(line.LineId, line.Reason ?? ""))
            .ToList() ?? [];

        var result = await procurementMatching.ClearExceptions(
            session.RequiredTenantId,
            supplierInvoiceId,
            lines,
            session.UserId,
            cancellationToken);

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
                    line.Id,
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
