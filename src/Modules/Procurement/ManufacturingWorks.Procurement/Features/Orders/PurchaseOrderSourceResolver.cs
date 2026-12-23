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
    string? DocumentNumber);

internal static class PurchaseOrderSourceResolver
{
    internal static async Task<ResolvedPurchaseOrderSource> ResolveAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid supplierId,
        PurchaseOrderSourcePayload? source,
        IReadOnlyList<(Guid ItemId, decimal BaseQuantity)> lines,
        IReadOnlyDictionary<Guid, string> baseUoms,
        IUomConverter converter,
        Guid? excludeOrderId,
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

        var itemIds = lines.Select(x => x.ItemId).Distinct().ToArray();

        if (string.Equals(type, ProcurementSources.PurchaseRequisition, StringComparison.Ordinal))
        {
            return await ResolveRequisitionAsync(database, tenantId, legalEntityId, source, itemIds, lines, baseUoms, converter, excludeOrderId, cancellationToken);
        }

        if (string.Equals(type, ProcurementSources.SupplierQuotation, StringComparison.Ordinal))
        {
            return await ResolveQuotationAsync(database, tenantId, legalEntityId, supplierId, source, itemIds, lines, baseUoms, converter, excludeOrderId, cancellationToken);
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
        IReadOnlyList<(Guid ItemId, decimal BaseQuantity)> lines,
        IReadOnlyDictionary<Guid, string> baseUoms,
        IUomConverter converter,
        Guid? excludeOrderId,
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

        var existingOrder = await database.PurchaseOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.SourceType == ProcurementSources.PurchaseRequisition
                && x.SourceDocumentId == requisition.Id
                && x.Status != PurchaseOrderStatuses.Cancelled
                && x.Status != PurchaseOrderStatuses.Rejected
                && (excludeOrderId == null || x.Id != excludeOrderId.Value))
            .OrderBy(x => x.CreatedAt)
            .Select(x => new { x.Id, x.DocumentNumber })
            .FirstOrDefaultAsync(cancellationToken);

        if (existingOrder is not null)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_REQUISITION_ALREADY_CONVERTED,
                "The purchase requisition is already converted to a purchase order.",
                new Dictionary<string, string>
                {
                    ["source.documentId"] = requisition.Id.ToString(),
                    ["purchaseOrderId"] = existingOrder.Id.ToString(),
                    ["purchaseOrderNumber"] = existingOrder.DocumentNumber,
                });
        }

        var requisitionLines = await database.PurchaseRequisitionLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PurchaseRequisitionId == requisition.Id)
            .ToListAsync(cancellationToken);

        var covered = requisitionLines.Select(x => x.ItemId).ToHashSet();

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

        var sourceQuantities = await LoadSourceQuantitiesAsync(
            database,
            tenantId,
            ProcurementSources.PurchaseRequisition,
            requisition.Id,
            itemIds.ToHashSet(),
            baseUoms,
            converter,
            cancellationToken);

        await EnsureWithinSourceAsync(
            database,
            tenantId,
            ProcurementSources.PurchaseRequisition,
            requisition.Id,
            lines,
            sourceQuantities,
            baseUoms,
            converter,
            excludeOrderId,
            cancellationToken);

        return new ResolvedPurchaseOrderSource(
            ProcurementSources.PurchaseRequisition,
            requisition.Id,
            requisition.DocumentNumber);
    }

    private static async Task<ResolvedPurchaseOrderSource> ResolveQuotationAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid supplierId,
        PurchaseOrderSourcePayload source,
        Guid[] itemIds,
        IReadOnlyList<(Guid ItemId, decimal BaseQuantity)> lines,
        IReadOnlyDictionary<Guid, string> baseUoms,
        IUomConverter converter,
        Guid? excludeOrderId,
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

        var quotedItems = quotationLines
            .Select(line => rfqLineItems.GetValueOrDefault(line.RfqLineId))
            .Where(itemId => itemId != Guid.Empty)
            .ToHashSet();

        foreach (var itemId in itemIds)
        {
            if (!quotedItems.Contains(itemId))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_PRICE_NOT_FOUND,
                    "The supplier quotation carries no line for this item.",
                    new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
            }
        }

        var sourceQuantities = await LoadSourceQuantitiesAsync(
            database,
            tenantId,
            ProcurementSources.SupplierQuotation,
            quotation.Id,
            itemIds.ToHashSet(),
            baseUoms,
            converter,
            cancellationToken);

        await EnsureWithinSourceAsync(
            database,
            tenantId,
            ProcurementSources.SupplierQuotation,
            quotation.Id,
            lines,
            sourceQuantities,
            baseUoms,
            converter,
            excludeOrderId,
            cancellationToken);

        return new ResolvedPurchaseOrderSource(
            ProcurementSources.SupplierQuotation,
            quotation.Id,
            rfq.DocumentNumber);
    }

    internal static async Task EnsureAmendmentWithinSourceAsync(
        ProcurementDbContext database,
        Guid tenantId,
        PurchaseOrder order,
        IReadOnlyList<PurchaseOrderLine> finalLines,
        IReadOnlyDictionary<Guid, string> baseUoms,
        IUomConverter converter,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(order.SourceType, ProcurementSources.PurchaseRequisition, StringComparison.Ordinal)
            && !string.Equals(order.SourceType, ProcurementSources.SupplierQuotation, StringComparison.Ordinal))
        {
            return;
        }

        var requested = new List<(Guid ItemId, decimal BaseQuantity)>();

        foreach (var line in finalLines)
        {
            requested.Add((line.ItemId, await ToBaseAsync(tenantId, converter, line.OrderedQuantity, line.Uom, baseUoms[line.ItemId], line.ItemId, cancellationToken)));
        }

        var sourceQuantities = await LoadSourceQuantitiesAsync(
            database,
            tenantId,
            order.SourceType,
            order.SourceDocumentId,
            requested.Select(x => x.ItemId).ToHashSet(),
            baseUoms,
            converter,
            cancellationToken);

        await EnsureWithinSourceAsync(
            database,
            tenantId,
            order.SourceType,
            order.SourceDocumentId,
            requested,
            sourceQuantities,
            baseUoms,
            converter,
            order.Id,
            cancellationToken);
    }

    private static async Task<Dictionary<Guid, decimal>> LoadSourceQuantitiesAsync(
        ProcurementDbContext database,
        Guid tenantId,
        string sourceType,
        Guid sourceDocumentId,
        IReadOnlySet<Guid> itemIds,
        IReadOnlyDictionary<Guid, string> baseUoms,
        IUomConverter converter,
        CancellationToken cancellationToken)
    {
        var totals = new Dictionary<Guid, decimal>();

        if (string.Equals(sourceType, ProcurementSources.PurchaseRequisition, StringComparison.Ordinal))
        {
            var requisitionLines = await database.PurchaseRequisitionLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.PurchaseRequisitionId == sourceDocumentId && itemIds.Contains(x.ItemId))
                .ToListAsync(cancellationToken);

            foreach (var requisitionLine in requisitionLines)
            {
                var quantity = await ToBaseAsync(tenantId, converter, requisitionLine.Quantity, requisitionLine.Uom, baseUoms[requisitionLine.ItemId], requisitionLine.ItemId, cancellationToken);
                totals[requisitionLine.ItemId] = totals.GetValueOrDefault(requisitionLine.ItemId) + quantity;
            }

            return totals;
        }

        var quotation = await database.SupplierQuotations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == sourceDocumentId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PROCUREMENT_SOURCE_REQUIRED, "The supplier quotation does not exist.");

        var rfqLines = await database.RfqLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RfqId == quotation.RfqId && itemIds.Contains(x.ItemId))
            .ToListAsync(cancellationToken);
        var rfqLineIds = rfqLines.Select(x => x.Id).ToHashSet();
        var quotedLineIds = await database.SupplierQuotationLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SupplierQuotationId == quotation.Id && rfqLineIds.Contains(x.RfqLineId))
            .Select(x => x.RfqLineId)
            .ToListAsync(cancellationToken);

        foreach (var rfqLine in rfqLines.Where(x => quotedLineIds.Contains(x.Id)))
        {
            var quantity = await ToBaseAsync(tenantId, converter, rfqLine.Quantity, rfqLine.Uom, baseUoms[rfqLine.ItemId], rfqLine.ItemId, cancellationToken);
            totals[rfqLine.ItemId] = totals.GetValueOrDefault(rfqLine.ItemId) + quantity;
        }

        return totals;
    }

    private static async Task EnsureWithinSourceAsync(
        ProcurementDbContext database,
        Guid tenantId,
        string sourceType,
        Guid sourceDocumentId,
        IReadOnlyList<(Guid ItemId, decimal BaseQuantity)> lines,
        IReadOnlyDictionary<Guid, decimal> sourceQuantities,
        IReadOnlyDictionary<Guid, string> baseUoms,
        IUomConverter converter,
        Guid? excludeOrderId,
        CancellationToken cancellationToken)
    {
        var requested = lines
            .GroupBy(x => x.ItemId)
            .ToDictionary(x => x.Key, x => x.Sum(line => line.BaseQuantity));

        var consumingOrderIds = await database.PurchaseOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.SourceType == sourceType
                && x.SourceDocumentId == sourceDocumentId
                && x.Status != PurchaseOrderStatuses.Cancelled
                && x.Status != PurchaseOrderStatuses.Rejected
                && (excludeOrderId == null || x.Id != excludeOrderId.Value))
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);

        var alreadyOrdered = new Dictionary<Guid, decimal>();

        if (consumingOrderIds.Count > 0)
        {
            var existingLines = await database.PurchaseOrderLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && consumingOrderIds.Contains(x.PurchaseOrderId))
                .ToListAsync(cancellationToken);

            foreach (var existingLine in existingLines)
            {
                var baseQuantity = await ToBaseAsync(
                    tenantId,
                    converter,
                    existingLine.OrderedQuantity,
                    existingLine.Uom,
                    baseUoms.GetValueOrDefault(existingLine.ItemId) ?? existingLine.Uom,
                    existingLine.ItemId,
                    cancellationToken);
                alreadyOrdered[existingLine.ItemId] = alreadyOrdered.GetValueOrDefault(existingLine.ItemId) + baseQuantity;
            }
        }

        foreach (var (itemId, requestedQuantity) in requested)
        {
            var sourceQuantity = sourceQuantities.GetValueOrDefault(itemId);
            var remaining = sourceQuantity - alreadyOrdered.GetValueOrDefault(itemId);

            if (requestedQuantity > remaining)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_SOURCE_QUANTITY_EXCEEDED,
                    "The ordered quantity exceeds the remaining source quantity.",
                    new Dictionary<string, string>
                    {
                        ["itemId"] = itemId.ToString(),
                        ["quantity"] = $"At most {remaining:0.######} remaining on the source document.",
                    });
            }
        }
    }

    private static async Task<decimal> ToBaseAsync(
        Guid tenantId,
        IUomConverter converter,
        decimal quantity,
        string? fromUom,
        string baseUom,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        var from = (fromUom ?? "").Trim();

        if (from.Length == 0 || string.Equals(from, baseUom, StringComparison.OrdinalIgnoreCase))
        {
            return Amounts.RoundQuantity(quantity);
        }

        return Amounts.RoundQuantity(
            await converter.Convert(tenantId, quantity, from, baseUom, itemId, cancellationToken));
    }
}
