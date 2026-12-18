using System.Text.Json.Nodes;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class InventoryAccounting
{
    internal const string StockPostingDocumentType = "stock_posting";
    internal const string StockAdjustmentDocumentType = "stock_adjustment";
    internal const string AdjustmentKind = "stock_adjustment";
    internal const string PostingAmountCode = "postingId";
    internal const string AdjustmentAmountCode = "adjustmentId";

    internal const string Pending = "pending";
    internal const string Posted = "posted";
    internal const string Failed = "failed";
    internal const string NotRequired = "not_required";

    internal const string GoodsReceipt = "inventory.goods_receipt";
    internal const string GoodsIssue = "inventory.goods_issue";
    internal const string ProductionOutput = "inventory.production_output";
    internal const string ProductionIssue = "inventory.production_issue";
    internal const string SalesReturnReceipt = "inventory.sales_return_receipt";
    internal const string Scrap = "inventory.scrap";
    internal const string AdjustmentGain = "inventory.adjustment_gain";
    internal const string AdjustmentLoss = "inventory.adjustment_loss";

    internal static string AdjustmentEventType(decimal valueDelta) =>
        valueDelta >= 0 ? AdjustmentGain : AdjustmentLoss;

    internal static string StockPostingKey(Guid postingId) => $"inventory:{postingId}";

    internal static string ScrapKey(Guid dispositionId) => $"inventory:scrap:{dispositionId}";

    internal static Task<StockPosting> MarkPostedAsync(
        InventoryDbContext database,
        StockPosting posting,
        OutboxMessage? outbox,
        CancellationToken cancellationToken) =>
        PersistAsync(database, posting, outbox, Posted, null, null, null, cancellationToken);

    internal static async Task<StockPosting> PostAsync(
        IAccountingPosting accounting,
        InventoryDbContext database,
        LegalEntitySnapshot entity,
        StockPosting posting,
        string eventType,
        string documentType,
        Guid documentId,
        string idempotencyKey,
        string amountCode,
        decimal amount,
        OutboxMessage? outbox,
        CancellationToken cancellationToken)
    {
        if (amount <= 0)
        {
            return await MarkPostedAsync(database, posting, outbox, cancellationToken);
        }

        PostingResult result;

        try
        {
            result = await accounting.Post(
                new PostingRequest(
                    idempotencyKey,
                    posting.TenantId,
                    posting.ActorUserId,
                    entity.LegalEntityId,
                    new DocumentReference("Inventory", documentType, documentId) { Version = 1 },
                    eventType,
                    Format.BusinessDate(entity.TimeZone, posting.PostedAt),
                    entity.BaseCurrency,
                    new[] { new PostingAmount(amountCode, amount) },
                    CorrelationId: posting.CorrelationId),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Rejection rejection)
        {
            await PersistAsync(database, posting, outbox, Failed, null, null, rejection.Code, cancellationToken);
            throw PendingRejection(rejection.Code);
        }
        catch (Exception)
        {
            await PersistAsync(database, posting, outbox, Failed, null, null, "ACCOUNTING_POSTING_FAILED", cancellationToken);
            throw PendingRejection("ACCOUNTING_POSTING_FAILED");
        }

        return await PersistAsync(
            database,
            posting,
            outbox,
            Posted,
            result.JournalEntryId,
            result.DocumentNumber,
            null,
            cancellationToken);
    }

    internal static async Task<OutboxMessage?> FindOutboxAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid postingId,
        CancellationToken cancellationToken)
    {
        var eventId = await database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PostingId == postingId)
            .Select(x => (Guid?)x.EventId)
            .FirstOrDefaultAsync(cancellationToken);

        return eventId is { } id
            ? await database.OutboxMessages
                .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == id, cancellationToken)
            : null;
    }

    private static async Task<StockPosting> PersistAsync(
        InventoryDbContext database,
        StockPosting posting,
        OutboxMessage? outbox,
        string status,
        Guid? journalEntryId,
        string? journalEntryNumber,
        string? accountingCode,
        CancellationToken cancellationToken)
    {
        var updated = posting with
        {
            AccountingStatus = status,
            JournalEntryId = journalEntryId,
            JournalEntryNumber = journalEntryNumber,
            AccountingCode = accountingCode,
        };

        database.Entry(posting).CurrentValues.SetValues(updated);

        if (outbox is not null)
        {
            var payload = JsonNode.Parse(outbox.Payload) as JsonObject ?? new JsonObject();
            payload["accountingStatus"] = status;

            if (journalEntryId is { } entryId)
            {
                payload["journalEntryId"] = entryId;
            }
            else
            {
                payload.Remove("journalEntryId");
            }

            if (journalEntryNumber is { } number)
            {
                payload["journalEntryNumber"] = number;
            }
            else
            {
                payload.Remove("journalEntryNumber");
            }

            if (accountingCode is { } code)
            {
                payload["accountingCode"] = code;
            }
            else
            {
                payload.Remove("accountingCode");
            }

            database.Entry(outbox).CurrentValues.SetValues(outbox with { Payload = payload.ToJsonString() });
        }

        await database.SaveChangesAsync(cancellationToken);

        return updated;
    }

    private static Rejection PendingRejection(string accountingCode) =>
        new(
            RejectionCodes.INVENTORY_ACCOUNTING_PENDING,
            "The stock posting is committed and its journal entry is pending.",
            new Dictionary<string, string> { ["accountingCode"] = accountingCode });
}
