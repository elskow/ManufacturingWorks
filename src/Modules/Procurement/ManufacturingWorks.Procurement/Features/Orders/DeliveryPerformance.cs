using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

internal static class DeliveryPerformanceEndpoint
{
    internal static async Task<IResult> Handle(
        Guid supplierId,
        ProcurementDbContext database,
        IBusinessPartnerDirectory partners,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);
        var tenantId = session.RequiredTenantId;

        if (from is { } fromDate && to is { } toDate && fromDate > toDate)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "from must not be after to.",
                new Dictionary<string, string> { ["from"] = "Not after to." });
        }

        await ProcurementItems.EnsureSupplierAsync(partners, tenantId, supplierId, cancellationToken);

        if (legalEntityId is { } targetEntityId)
        {
            await scopeAuthorizer.Demand(ProcurementPermissions.Read, targetEntityId, cancellationToken);
        }

        var utcFrom = from is { } lower
            ? new DateTimeOffset(lower.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
            : DateTimeOffset.MinValue;

        var utcTo = to is { } upper
            ? new DateTimeOffset(upper.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
            : DateTimeOffset.MaxValue;

        var rows = await (
            from receiptLine in database.GoodsReceiptLines
            join receipt in database.GoodsReceipts on receiptLine.GoodsReceiptId equals receipt.Id
            join orderLine in database.PurchaseOrderLines on receiptLine.PurchaseOrderLineId equals orderLine.Id
            join order in database.PurchaseOrders on orderLine.PurchaseOrderId equals order.Id
            where order.TenantId == tenantId
                && receipt.TenantId == tenantId
                && orderLine.TenantId == tenantId
                && order.SupplierId == supplierId
                && receipt.Status == GoodsReceiptStatuses.Posted
                && receiptLine.Quantity > receiptLine.RejectedQuantity
                && (receipt.PostedAt ?? receipt.ReceivedAt) >= utcFrom
                && (receipt.PostedAt ?? receipt.ReceivedAt) < utcTo
                && (legalEntityId == null || order.LegalEntityId == legalEntityId)
            select new DeliveryRow(
                order.Id,
                orderLine.Id,
                orderLine.ItemId,
                order.LegalEntityId,
                orderLine.PromisedDate,
                receipt.PostedAt ?? receipt.ReceivedAt))
            .ToListAsync(cancellationToken);

        if (legalEntityId is null && rows.Count > 0)
        {
            var candidateEntityIds = rows.Select(x => x.LegalEntityId).Distinct().ToArray();
            var allowedEntityIds = (await scopeAuthorizer.AllowedLegalEntityIds(
                ProcurementPermissions.Read,
                candidateEntityIds,
                cancellationToken)).ToHashSet();
            rows = rows.Where(x => allowedEntityIds.Contains(x.LegalEntityId)).ToList();
        }

        var entityIds = rows.Select(x => x.LegalEntityId).Distinct().ToArray();
        IReadOnlyDictionary<Guid, LegalEntitySnapshot> entities = entityIds.Length == 0
            ? new Dictionary<Guid, LegalEntitySnapshot>()
            : await legalEntities.GetMany(entityIds, cancellationToken);

        var classified = rows
            .Select(row => new
            {
                Row = row,
                BusinessDate = Format.BusinessDate(entities[row.LegalEntityId].TimeZone, row.PostedAt)
            })
            .Where(x => from is null || x.BusinessDate >= from)
            .Where(x => to is null || x.BusinessDate <= to)
            .ToList();

        var lines = classified
            .GroupBy(x => (x.Row.PurchaseOrderId, x.Row.PurchaseOrderLineId, x.Row.ItemId))
            .Select(group => new DeliveryPerformanceLineView(
                group.Key.PurchaseOrderId,
                group.Key.PurchaseOrderLineId,
                group.Key.ItemId,
                group.Count(x => x.BusinessDate == x.Row.PromisedDate),
                group.Count(x => x.BusinessDate < x.Row.PromisedDate),
                group.Count(x => x.BusinessDate > x.Row.PromisedDate)))
            .OrderBy(x => x.PurchaseOrderId)
            .ThenBy(x => x.PurchaseOrderLineId)
            .ToList();

        var totals = new DeliveryPerformanceTotalsView(
            lines.Sum(x => x.OnTime),
            lines.Sum(x => x.Early),
            lines.Sum(x => x.Late),
            lines.Sum(x => x.OnTime + x.Early + x.Late));

        return Results.Ok(new DeliveryPerformanceView(
            supplierId,
            legalEntityId,
            from,
            to,
            totals,
            lines));
    }

    private sealed record DeliveryRow(
        Guid PurchaseOrderId,
        Guid PurchaseOrderLineId,
        Guid ItemId,
        Guid LegalEntityId,
        DateOnly PromisedDate,
        DateTimeOffset PostedAt);
}
