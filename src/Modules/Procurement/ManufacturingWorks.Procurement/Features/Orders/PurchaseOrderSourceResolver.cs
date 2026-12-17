using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal sealed record ResolvedPurchaseOrderSource(
    string Type,
    Guid DocumentId,
    string? DocumentNumber,
    IReadOnlyDictionary<Guid, (decimal UnitPrice, string Currency)> QuotationPrices);

internal static class PurchaseOrderSourceResolver
{
    internal static async Task<ResolvedPurchaseOrderSource> ResolveAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid supplierId,
        PurchaseOrderSourcePayload? source,
        Guid[] itemIds,
        CancellationToken cancellationToken)
    {
        if (source is null || source.DocumentId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_SOURCE_REQUIRED,
                "A purchase order requires an approved purchase requisition or an approved supplier quotation.",
                new Dictionary<string, string> { ["source"] = "Required." });
        }

        var type = source.Type?.Trim() ?? "";

        if (string.Equals(type, ProcurementSources.PurchaseRequisition, StringComparison.Ordinal))
        {
            return await ResolveRequisitionAsync(database, tenantId, legalEntityId, source, itemIds, cancellationToken);
        }

        if (string.Equals(type, ProcurementSources.SupplierQuotation, StringComparison.Ordinal))
        {
            return await ResolveQuotationAsync(database, tenantId, legalEntityId, supplierId, source, itemIds, cancellationToken);
        }

        throw new Rejection(
            RejectionCodes.PROCUREMENT_SOURCE_REQUIRED,
            "The source type must be purchase_requisition or supplier_quotation.",
            new Dictionary<string, string> { ["source.type"] = "Unsupported." });
    }

    private static async Task<ResolvedPurchaseOrderSource> ResolveRequisitionAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        PurchaseOrderSourcePayload source,
        Guid[] itemIds,
        CancellationToken cancellationToken)
    {
        var requisition = await database.PurchaseRequisitions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == source.DocumentId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PROCUREMENT_SOURCE_REQUIRED,
                "The purchase requisition does not exist.",
                new Dictionary<string, string> { ["source.documentId"] = "Not found." });

        if (requisition.LegalEntityId != legalEntityId
            || !string.Equals(requisition.Status, PurchaseRequisitionStatuses.Approved, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_SOURCE_REQUIRED,
                "The purchase requisition is not approved for this legal entity.",
                new Dictionary<string, string> { ["source.documentId"] = requisition.Status });
        }

        var lineItems = await database.PurchaseRequisitionLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PurchaseRequisitionId == requisition.Id)
            .Select(x => x.ItemId)
            .ToListAsync(cancellationToken);

        var covered = lineItems.ToHashSet();

        foreach (var itemId in itemIds)
        {
            if (!covered.Contains(itemId))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_SOURCE_REQUIRED,
                    "The item is not on the approved purchase requisition.",
                    new Dictionary<string, string> { ["source.documentId"] = itemId.ToString() });
            }
        }

        return new ResolvedPurchaseOrderSource(
            ProcurementSources.PurchaseRequisition,
            requisition.Id,
            requisition.DocumentNumber,
            new Dictionary<Guid, (decimal, string)>());
    }

    private static async Task<ResolvedPurchaseOrderSource> ResolveQuotationAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid supplierId,
        PurchaseOrderSourcePayload source,
        Guid[] itemIds,
        CancellationToken cancellationToken)
    {
        var quotation = await database.SupplierQuotations
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == source.DocumentId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PROCUREMENT_SOURCE_REQUIRED,
                "The supplier quotation does not exist.",
                new Dictionary<string, string> { ["source.documentId"] = "Not found." });

        if (quotation.SupplierId != supplierId
            || !string.Equals(quotation.Status, "received", StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_SOURCE_REQUIRED,
                "The supplier quotation does not belong to this supplier or is not received.",
                new Dictionary<string, string> { ["source.documentId"] = quotation.Status });
        }

        var rfq = await database.Rfqs
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == quotation.RfqId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PROCUREMENT_SOURCE_REQUIRED, "The quotation RFQ no longer exists.");

        if (rfq.LegalEntityId != legalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_SOURCE_REQUIRED,
                "The quotation belongs to another legal entity.",
                new Dictionary<string, string> { ["source.documentId"] = rfq.Id.ToString() });
        }

        var rfqLines = await database.RfqLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RfqId == rfq.Id)
            .ToListAsync(cancellationToken);

        var rfqLineItems = rfqLines.ToDictionary(x => x.Id, x => x.ItemId);

        var quotationLines = await database.SupplierQuotationLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SupplierQuotationId == quotation.Id)
            .ToListAsync(cancellationToken);

        var prices = new Dictionary<Guid, (decimal UnitPrice, string Currency)>();

        foreach (var line in quotationLines)
        {
            if (rfqLineItems.TryGetValue(line.RfqLineId, out var itemId) && !prices.ContainsKey(itemId))
            {
                prices[itemId] = (line.UnitPrice, line.Currency);
            }
        }

        foreach (var itemId in itemIds)
        {
            if (!prices.ContainsKey(itemId))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_PRICE_NOT_FOUND,
                    "The supplier quotation carries no line for this item.",
                    new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
            }
        }

        return new ResolvedPurchaseOrderSource(
            ProcurementSources.SupplierQuotation,
            quotation.Id,
            rfq.DocumentNumber,
            prices);
    }
}
