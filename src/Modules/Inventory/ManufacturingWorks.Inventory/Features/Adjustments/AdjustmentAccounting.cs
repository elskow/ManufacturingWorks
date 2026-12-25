using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class AdjustmentAccounting
{
    internal static string Key(Guid adjustmentId) => $"inventory-adjustment:{adjustmentId}";

    internal static Task<StockPosting> PostAsync(
        IAccountingPosting accounting,
        InventoryDbContext database,
        LegalEntitySnapshot entity,
        AdjustmentOutcome outcome,
        CancellationToken cancellationToken) =>
        InventoryAccounting.PostAsync(
            accounting,
            database,
            entity,
            outcome.Posting,
            InventoryAccounting.AdjustmentEventType(outcome.Header.ValueDelta),
            InventoryAccounting.StockAdjustmentDocumentType,
            outcome.Header.Id,
            Key(outcome.Header.Id),
            InventoryAccounting.AdjustmentAmountCode,
            Math.Abs(outcome.Header.ValueDelta),
            outcome.Outbox,
            cancellationToken);

    internal static async Task SettleAsync(
        InventoryDbContext database,
        IAccountingPosting accounting,
        LegalEntitySnapshot entity,
        AdjustmentOutcome outcome,
        CancellationToken cancellationToken)
    {
        if (outcome.Header.ValueDelta == 0)
        {
            await InventoryAccounting.MarkPostedAsync(database, outcome.Posting, outcome.Outbox, cancellationToken);
        }
        else if (string.Equals(outcome.Line.Ownership, StockOwnership.Owned, StringComparison.Ordinal))
        {
            await PostAsync(accounting, database, entity, outcome, cancellationToken);
        }
    }

    internal static async Task RetryAsync(
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        IAccountingPosting accounting,
        Guid tenantId,
        Guid adjustmentId,
        CancellationToken cancellationToken)
    {
        var valueDelta = await database.StockAdjustments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Id == adjustmentId)
            .Select(x => (decimal?)x.ValueDelta)
            .FirstOrDefaultAsync(cancellationToken);

        if (valueDelta is null)
        {
            return;
        }

        var postingId = await database.StockAdjustmentLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.AdjustmentId == adjustmentId)
            .Select(x => (Guid?)x.PostingId)
            .FirstOrDefaultAsync(cancellationToken);

        if (postingId is not { } id)
        {
            return;
        }

        var posting = await database.StockPostings
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == id, cancellationToken);

        if (posting is null
            || posting.AccountingStatus is not (InventoryAccounting.Pending or InventoryAccounting.Failed))
        {
            return;
        }

        if (valueDelta.Value == 0)
        {
            var outbox = await InventoryAccounting.FindOutboxAsync(database, tenantId, posting.Id, cancellationToken);
            await InventoryAccounting.MarkPostedAsync(database, posting, outbox, cancellationToken);
            return;
        }

        var entity = await legalEntities.Get(posting.LegalEntityId, cancellationToken);
        var pendingOutbox = await InventoryAccounting.FindOutboxAsync(database, tenantId, posting.Id, cancellationToken);

        await InventoryAccounting.PostAsync(
            accounting,
            database,
            entity,
            posting,
            InventoryAccounting.AdjustmentEventType(valueDelta.Value),
            InventoryAccounting.StockAdjustmentDocumentType,
            adjustmentId,
            Key(adjustmentId),
            InventoryAccounting.AdjustmentAmountCode,
            Math.Abs(valueDelta.Value),
            pendingOutbox,
            cancellationToken);
    }
}

