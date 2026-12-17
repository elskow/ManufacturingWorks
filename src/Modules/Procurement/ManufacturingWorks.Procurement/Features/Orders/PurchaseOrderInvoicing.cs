using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

public sealed class PurchaseOrderInvoicing(ProcurementDbContext database) : IPurchaseOrderInvoicing
{
    private const string Operation = "supplier_invoice_match";

    public async Task RecordSupplierInvoice(SupplierInvoiceMatchRequest request, CancellationToken cancellationToken)
    {
        var key = request.SupplierInvoiceId.ToString();
        var now = DateTimeOffset.UtcNow;

        var replayed = await database.IdempotencyKeys
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == request.TenantId
                    && x.Operation == Operation
                    && x.Key == key,
                cancellationToken);

        if (replayed)
        {
            return;
        }

        var purchaseOrderId = request.PurchaseOrderId;

        if (purchaseOrderId is null && request.GoodsReceiptId is { } goodsReceiptId)
        {
            purchaseOrderId = await database.GoodsReceipts
                .AsNoTracking()
                .Where(x => x.TenantId == request.TenantId && x.Id == goodsReceiptId)
                .Select(x => (Guid?)x.PurchaseOrderId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (purchaseOrderId is null)
        {
            return;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(
            database,
            request.TenantId,
            purchaseOrderId.Value,
            cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "The supplier invoice references a purchase order that does not exist.",
                new Dictionary<string, string> { ["purchaseOrderId"] = purchaseOrderId.Value.ToString() });

        if (order.LegalEntityId != request.LegalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "The supplier invoice references a purchase order of another legal entity.",
                new Dictionary<string, string> { ["purchaseOrderId"] = order.Id.ToString() });
        }

        var lines = await PurchaseOrderQueries.LockLinesAsync(
            database,
            request.TenantId,
            order.Id,
            cancellationToken);

        var updated = new Dictionary<Guid, decimal>();

        foreach (var itemGroup in request.Lines.GroupBy(x => x.ItemId))
        {
            var remaining = Amounts.RoundQuantity(itemGroup.Sum(x => x.Quantity));
            var itemLines = lines
                .Where(x => x.ItemId == itemGroup.Key)
                .OrderBy(x => x.LineNumber)
                .ToList();

            foreach (var line in itemLines)
            {
                if (remaining <= 0m)
                {
                    break;
                }

                var capacity = Amounts.RoundQuantity(line.OrderedQuantity - line.InvoicedQuantity);

                if (capacity <= 0m)
                {
                    continue;
                }

                var applied = Math.Min(capacity, remaining);
                updated[line.Id] = Amounts.RoundQuantity(line.InvoicedQuantity + applied);
                remaining = Amounts.RoundQuantity(remaining - applied);
            }

            if (remaining > 0m && itemLines.Count > 0)
            {
                var last = itemLines[^1];
                var current = updated.TryGetValue(last.Id, out var recorded) ? recorded : last.InvoicedQuantity;
                updated[last.Id] = Amounts.RoundQuantity(current + remaining);
            }
        }

        foreach (var line in lines)
        {
            if (updated.TryGetValue(line.Id, out var invoiced))
            {
                database.Entry(line).CurrentValues.SetValues(line with { InvoicedQuantity = invoiced });
            }
        }

        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = request.TenantId,
            Operation = Operation,
            Key = key,
            ResourceId = order.Id,
            CreatedAt = now,
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
