using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Quality;

internal sealed record NonconformanceSupplierAttribution(
    Guid? SupplierId,
    Guid? PurchaseOrderId,
    string? PurchaseOrderNumber,
    string? SupplierCode,
    string? SupplierName);

internal static class NonconformanceSupplierAttributionRules
{
    internal static async Task<NonconformanceSupplierAttribution> ResolveCreateAsync(
        Guid tenantId,
        Guid legalEntityId,
        Guid? supplierId,
        Guid? purchaseOrderId,
        Inspection? linkedInspection,
        IPurchaseOrderReferenceReader purchaseOrders,
        IBusinessPartnerDirectory businessPartners,
        CancellationToken cancellationToken)
    {
        var supplier = Normalize(supplierId);
        var purchaseOrderIdValue = Normalize(purchaseOrderId);
        PurchaseOrderReference? purchaseOrder = null;

        if (purchaseOrderIdValue is { } suppliedPurchaseOrderId)
        {
            purchaseOrder = await RequirePurchaseOrderAsync(
                tenantId,
                suppliedPurchaseOrderId,
                legalEntityId,
                purchaseOrders,
                cancellationToken);

            if (supplier is { } suppliedSupplierId && suppliedSupplierId != purchaseOrder.SupplierId)
            {
                throw SupplierMismatch(suppliedSupplierId, purchaseOrder);
            }

            supplier = purchaseOrder.SupplierId;
        }
        else if (supplier is null
            && linkedInspection is { SourceType: QualitySourceTypes.GoodsReceipt, SourceDocumentId: { } goodsReceiptId })
        {
            purchaseOrder = await purchaseOrders.FindByGoodsReceipt(tenantId, goodsReceiptId, cancellationToken);

            if (purchaseOrder is not null)
            {
                EnsurePurchaseOrderEntity(purchaseOrder, legalEntityId);
                purchaseOrderIdValue = purchaseOrder.PurchaseOrderId;
                supplier = purchaseOrder.SupplierId;
            }
        }

        if (supplier is null)
        {
            return new NonconformanceSupplierAttribution(null, null, null, null, null);
        }

        var partner = await RequireActiveSupplierAsync(
            tenantId,
            supplier.Value,
            businessPartners,
            cancellationToken);

        return new NonconformanceSupplierAttribution(
            partner.PartnerId,
            purchaseOrderIdValue,
            purchaseOrder?.DocumentNumber,
            partner.Code,
            partner.Name);
    }

    internal static async Task<NonconformanceSupplierAttribution> ResolveUpdateAsync(
        Guid tenantId,
        Guid legalEntityId,
        Nonconformance current,
        Guid? supplierId,
        Guid? purchaseOrderId,
        IPurchaseOrderReferenceReader purchaseOrders,
        IBusinessPartnerDirectory businessPartners,
        CancellationToken cancellationToken)
    {
        var supplierSpecified = supplierId is not null;
        var purchaseOrderSpecified = purchaseOrderId is not null;

        if (!supplierSpecified && !purchaseOrderSpecified)
        {
            return Current(current);
        }

        var supplier = supplierSpecified
            ? Normalize(supplierId)
            : current.SupplierId;
        var purchaseOrderIdValue = purchaseOrderSpecified
            ? Normalize(purchaseOrderId)
            : current.PurchaseOrderId;
        PurchaseOrderReference? purchaseOrder = null;

        if (purchaseOrderIdValue is { } requestedPurchaseOrderId)
        {
            purchaseOrder = await RequirePurchaseOrderAsync(
                tenantId,
                requestedPurchaseOrderId,
                legalEntityId,
                purchaseOrders,
                cancellationToken);

            if (purchaseOrderSpecified && !supplierSpecified)
            {
                supplier = purchaseOrder.SupplierId;
            }
            else if (supplier is null)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_SUPPLIER_MISMATCH,
                    "A purchase order requires its supplier attribution.",
                    new Dictionary<string, string>
                    {
                        ["supplierId"] = "Required while the nonconformance references a purchase order.",
                        ["purchaseOrderId"] = purchaseOrder.PurchaseOrderId.ToString(),
                    });
            }
            else if (supplier.Value != purchaseOrder.SupplierId)
            {
                throw SupplierMismatch(supplier.Value, purchaseOrder);
            }
        }

        if (supplier is null)
        {
            return current.SupplierId is null
                && current.PurchaseOrderId is null
                && current.SupplierCode is null
                && current.SupplierName is null
                ? Current(current)
                : new NonconformanceSupplierAttribution(null, null, null, null, null);
        }

        var supplierChanged = supplier.Value != current.SupplierId;
        var snapshotMissing = string.IsNullOrWhiteSpace(current.SupplierCode)
            || string.IsNullOrWhiteSpace(current.SupplierName);

        if (supplierChanged || snapshotMissing)
        {
            var partner = await RequireActiveSupplierAsync(
                tenantId,
                supplier.Value,
                businessPartners,
                cancellationToken);

            return new NonconformanceSupplierAttribution(
                partner.PartnerId,
                purchaseOrderIdValue,
                purchaseOrderIdValue == current.PurchaseOrderId
                    ? current.PurchaseOrderNumber
                    : purchaseOrder?.DocumentNumber,
                partner.Code,
                partner.Name);
        }

        return new NonconformanceSupplierAttribution(
            current.SupplierId,
            purchaseOrderIdValue,
            purchaseOrderIdValue == current.PurchaseOrderId
                ? current.PurchaseOrderNumber
                : purchaseOrder?.DocumentNumber,
            current.SupplierCode,
            current.SupplierName);
    }

    private static NonconformanceSupplierAttribution Current(Nonconformance nonconformance) => new(
        nonconformance.SupplierId,
        nonconformance.PurchaseOrderId,
        nonconformance.PurchaseOrderNumber,
        nonconformance.SupplierCode,
        nonconformance.SupplierName);

    private static Guid? Normalize(Guid? identifier) =>
        identifier is { } value && value != Guid.Empty ? value : null;

    private static async Task<PurchaseOrderReference> RequirePurchaseOrderAsync(
        Guid tenantId,
        Guid purchaseOrderId,
        Guid legalEntityId,
        IPurchaseOrderReferenceReader purchaseOrders,
        CancellationToken cancellationToken)
    {
        var purchaseOrder = await purchaseOrders.FindByPurchaseOrder(tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No purchase order matches the identifier.");

        EnsurePurchaseOrderEntity(purchaseOrder, legalEntityId);
        return purchaseOrder;
    }

    private static void EnsurePurchaseOrderEntity(PurchaseOrderReference purchaseOrder, Guid legalEntityId)
    {
        if (purchaseOrder.LegalEntityId != legalEntityId)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PURCHASE_ORDER_MISMATCH,
                "The purchase order belongs to another legal entity.",
                new Dictionary<string, string>
                {
                    ["purchaseOrderId"] = purchaseOrder.PurchaseOrderId.ToString(),
                    ["legalEntityId"] = legalEntityId.ToString(),
                });
        }
    }

    private static async Task<BusinessPartnerSnapshot> RequireActiveSupplierAsync(
        Guid tenantId,
        Guid supplierId,
        IBusinessPartnerDirectory businessPartners,
        CancellationToken cancellationToken)
    {
        BusinessPartnerSnapshot partner;

        try
        {
            partner = await businessPartners.Get(tenantId, supplierId, cancellationToken);
        }
        catch (Rejection rejection) when (rejection.Code == RejectionCodes.MASTERDATA_PARTNER_INACTIVE)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_SUPPLIER_INVALID,
                rejection.Message,
                new Dictionary<string, string> { ["supplierId"] = supplierId.ToString() });
        }

        if (!partner.IsSupplier || !partner.IsActive)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_SUPPLIER_INVALID,
                $"The business partner {partner.Code} is not an active supplier.",
                new Dictionary<string, string> { ["supplierId"] = supplierId.ToString() });
        }

        return partner;
    }

    private static Rejection SupplierMismatch(Guid supplierId, PurchaseOrderReference purchaseOrder) => new(
        RejectionCodes.QUALITY_SUPPLIER_MISMATCH,
        "The supplier does not match the purchase order supplier.",
        new Dictionary<string, string>
        {
            ["supplierId"] = supplierId.ToString(),
            ["purchaseOrderId"] = purchaseOrder.PurchaseOrderId.ToString(),
            ["purchaseOrderSupplierId"] = purchaseOrder.SupplierId.ToString(),
        });
}
