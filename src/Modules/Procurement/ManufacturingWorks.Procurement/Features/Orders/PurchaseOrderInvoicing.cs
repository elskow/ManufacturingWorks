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

        var state = lines.ToDictionary(
            x => x.Id,
            x => (Quantity: x.InvoicedQuantity, UnitPrice: x.InvoicedUnitPrice ?? x.UnitPrice));
        var changed = new HashSet<Guid>();

        void Apply(Guid lineId, decimal quantity, decimal unitPrice)
        {
            var current = state[lineId];
            var nextQuantity = Amounts.RoundQuantity(current.Quantity + quantity);
            var nextPrice = nextQuantity > 0m
                ? Amounts.RoundMoney((current.Quantity * current.UnitPrice + quantity * unitPrice) / nextQuantity)
                : unitPrice;
            state[lineId] = (nextQuantity, nextPrice);
            changed.Add(lineId);
        }

        foreach (var itemGroup in request.Lines.GroupBy(x => x.ItemId))
        {
            var itemLines = lines
                .Where(x => x.ItemId == itemGroup.Key)
                .OrderBy(x => x.LineNumber)
                .ToList();

            if (itemLines.Count == 0)
            {
                continue;
            }

            foreach (var invoiceLine in itemGroup)
            {
                var remaining = Amounts.RoundQuantity(invoiceLine.Quantity);

                foreach (var line in itemLines)
                {
                    if (remaining <= 0m)
                    {
                        break;
                    }

                    var capacity = Amounts.RoundQuantity(line.OrderedQuantity - state[line.Id].Quantity);

                    if (capacity <= 0m)
                    {
                        continue;
                    }

                    var applied = Math.Min(capacity, remaining);
                    Apply(line.Id, applied, invoiceLine.UnitPrice ?? line.UnitPrice);
                    remaining = Amounts.RoundQuantity(remaining - applied);
                }

                if (remaining > 0m)
                {
                    var last = itemLines[^1];
                    Apply(last.Id, remaining, invoiceLine.UnitPrice ?? last.UnitPrice);
                }
            }
        }

        foreach (var line in lines)
        {
            if (!changed.Contains(line.Id))
            {
                continue;
            }

            var next = state[line.Id];
            database.Entry(line).CurrentValues.SetValues(line with
            {
                InvoicedQuantity = next.Quantity,
                InvoicedUnitPrice = Amounts.RoundMoney(next.UnitPrice),
                MatchOverrideReason = null,
                MatchOverrideActorUserId = null,
                MatchOverriddenAt = null,
            });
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
