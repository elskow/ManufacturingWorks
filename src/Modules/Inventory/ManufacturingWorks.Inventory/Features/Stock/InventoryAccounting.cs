using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class InventoryAccounting
{
    internal const string StockPostingDocumentType = "stock_posting";
    internal const string StockAdjustmentDocumentType = "stock_adjustment";
    internal const string AdjustmentKind = "stock_adjustment";
    internal const string StandardCostRevaluationKind = "standard_cost_revaluation";
    internal const string PostingAmountCode = "postingId";
    internal const string AdjustmentAmountCode = "adjustmentId";
    internal const string VarianceAmountCode = "varianceValue";

    internal const string Pending = "pending";
    internal const string Posted = "posted";
    internal const string Failed = "failed";
    internal const string NotRequired = "not_required";

    internal const string GoodsReceipt = "inventory.goods_receipt";
    internal const string GoodsReceiptReversal = "inventory.goods_receipt_reversal";
    internal const string GoodsIssue = "inventory.goods_issue";
    internal const string ProductionOutput = "inventory.production_output";
    internal const string ProductionIssue = "inventory.production_issue";
    internal const string SalesReturnReceipt = "inventory.sales_return_receipt";
    internal const string Scrap = "inventory.scrap";
    internal const string AdjustmentGain = "inventory.adjustment_gain";
    internal const string AdjustmentLoss = "inventory.adjustment_loss";
    internal const string PurchasePriceVarianceLoss = "inventory.purchase_price_variance_loss";
    internal const string PurchasePriceVarianceGain = "inventory.purchase_price_variance_gain";
    internal const string StandardCostRevaluationLoss = "inventory.standard_cost_revaluation_loss";
    internal const string StandardCostRevaluationGain = "inventory.standard_cost_revaluation_gain";

    internal static string AdjustmentEventType(decimal valueDelta) =>
        valueDelta >= 0 ? AdjustmentGain : AdjustmentLoss;

    internal static string StandardCostRevaluationEventType(decimal valueDelta) =>
        valueDelta >= 0 ? StandardCostRevaluationGain : StandardCostRevaluationLoss;

    internal static string StockPostingKey(Guid postingId) => $"inventory:{postingId}";

    internal static string ScrapKey(Guid dispositionId) => $"inventory:scrap:{dispositionId}";

    internal static Task<StockPosting> MarkPostedAsync(
        InventoryDbContext database,
        StockPosting posting,
        OutboxMessage? outbox,
        CancellationToken cancellationToken) =>
        PersistAsync(
            database,
            posting,
            outbox,
            Posted,
            null,
            null,
            null,
            posting.VarianceValue,
            posting.VarianceAccountingEventType,
            posting.VarianceAccountingStatus,
            posting.VarianceJournalEntryId,
            posting.VarianceJournalEntryNumber,
            posting.VarianceAccountingCode,
            cancellationToken);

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
        CancellationToken cancellationToken,
        decimal varianceValue = 0m,
        string? varianceEventType = null)
    {
        var varianceAmount = Math.Abs(varianceValue);
        var varianceRequired = varianceAmount > 0m && !string.IsNullOrWhiteSpace(varianceEventType);

        if (amount <= 0m && !varianceRequired)
        {
            return await PersistAsync(
                database,
                posting,
                outbox,
                Posted,
                null,
                null,
                null,
                varianceValue,
                varianceEventType,
                NotRequired,
                null,
                null,
                null,
                cancellationToken);
        }

        PostingResult? primary = null;

        if (amount > 0m)
        {
            try
            {
                primary = await accounting.Post(
                    Request(
                        entity,
                        posting,
                        idempotencyKey,
                        eventType,
                        documentType,
                        documentId,
                        amountCode,
                        amount),
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Rejection rejection)
            {
                await PersistAsync(
                    database,
                    posting,
                    outbox,
                    Failed,
                    null,
                    null,
                    rejection.Code,
                    varianceValue,
                    varianceEventType,
                    varianceRequired ? Pending : NotRequired,
                    null,
                    null,
                    null,
                    cancellationToken);
                throw PendingRejection(rejection.Code);
            }
            catch (Exception)
            {
                await PersistAsync(
                    database,
                    posting,
                    outbox,
                    Failed,
                    null,
                    null,
                    "ACCOUNTING_POSTING_FAILED",
                    varianceValue,
                    varianceEventType,
                    varianceRequired ? Pending : NotRequired,
                    null,
                    null,
                    null,
                    cancellationToken);
                throw PendingRejection("ACCOUNTING_POSTING_FAILED");
            }
        }

        if (!varianceRequired)
        {
            return await PersistAsync(
                database,
                posting,
                outbox,
                Posted,
                primary?.JournalEntryId,
                primary?.DocumentNumber,
                null,
                varianceValue,
                varianceEventType,
                NotRequired,
                null,
                null,
                null,
                cancellationToken);
        }

        try
        {
            var variance = await accounting.Post(
                Request(
                    entity,
                    posting,
                    VarianceKey(idempotencyKey),
                    varianceEventType!,
                    documentType + "_variance",
                    documentId,
                    VarianceAmountCode,
                    varianceAmount),
                cancellationToken);

            return await PersistAsync(
                database,
                posting,
                outbox,
                Posted,
                primary?.JournalEntryId,
                primary?.DocumentNumber,
                null,
                varianceValue,
                varianceEventType,
                Posted,
                variance.JournalEntryId,
                variance.DocumentNumber,
                null,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Rejection rejection)
        {
            await PersistAsync(
                database,
                posting,
                outbox,
                Failed,
                primary?.JournalEntryId,
                primary?.DocumentNumber,
                rejection.Code,
                varianceValue,
                varianceEventType,
                Failed,
                null,
                null,
                rejection.Code,
                cancellationToken);
            throw PendingRejection(rejection.Code);
        }
        catch (Exception)
        {
            await PersistAsync(
                database,
                posting,
                outbox,
                Failed,
                primary?.JournalEntryId,
                primary?.DocumentNumber,
                "ACCOUNTING_POSTING_FAILED",
                varianceValue,
                varianceEventType,
                Failed,
                null,
                null,
                "ACCOUNTING_POSTING_FAILED",
                cancellationToken);
            throw PendingRejection("ACCOUNTING_POSTING_FAILED");
        }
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

    private static PostingRequest Request(
        LegalEntitySnapshot entity,
        StockPosting posting,
        string idempotencyKey,
        string eventType,
        string documentType,
        Guid documentId,
        string amountCode,
        decimal amount) =>
        new(
            idempotencyKey,
            posting.TenantId,
            posting.ActorUserId,
            entity.LegalEntityId,
            new DocumentReference("Inventory", documentType, documentId) { Version = 1 },
            eventType,
            Format.BusinessDate(entity.TimeZone, posting.PostedAt),
            entity.BaseCurrency,
            new[] { new PostingAmount(amountCode, amount) },
            CorrelationId: posting.CorrelationId);

    private static string VarianceKey(string idempotencyKey) =>
        "inventory-variance-" + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey))).ToLowerInvariant();

    private static async Task<StockPosting> PersistAsync(
        InventoryDbContext database,
        StockPosting posting,
        OutboxMessage? outbox,
        string status,
        Guid? journalEntryId,
        string? journalEntryNumber,
        string? accountingCode,
        decimal varianceValue,
        string? varianceEventType,
        string varianceStatus,
        Guid? varianceJournalEntryId,
        string? varianceJournalEntryNumber,
        string? varianceAccountingCode,
        CancellationToken cancellationToken)
    {
        var updated = posting with
        {
            AccountingStatus = status,
            JournalEntryId = journalEntryId,
            JournalEntryNumber = journalEntryNumber,
            AccountingCode = accountingCode,
            VarianceValue = varianceValue,
            VarianceAccountingEventType = varianceEventType,
            VarianceAccountingStatus = varianceStatus,
            VarianceJournalEntryId = varianceJournalEntryId,
            VarianceJournalEntryNumber = varianceJournalEntryNumber,
            VarianceAccountingCode = varianceAccountingCode
        };

        database.Entry(posting).CurrentValues.SetValues(updated);

        if (outbox is not null)
        {
            var payload = JsonNode.Parse(outbox.Payload) as JsonObject ?? new JsonObject();
            payload["accountingStatus"] = status;
            payload["varianceValue"] = varianceValue;
            payload["varianceAccountingStatus"] = varianceStatus;

            SetOrRemove(payload, "journalEntryId", journalEntryId);
            SetOrRemove(payload, "journalEntryNumber", journalEntryNumber);
            SetOrRemove(payload, "accountingCode", accountingCode);
            SetOrRemove(payload, "varianceEventType", varianceEventType);
            SetOrRemove(payload, "varianceJournalEntryId", varianceJournalEntryId);
            SetOrRemove(payload, "varianceJournalEntryNumber", varianceJournalEntryNumber);
            SetOrRemove(payload, "varianceAccountingCode", varianceAccountingCode);

            database.Entry(outbox).CurrentValues.SetValues(outbox with { Payload = payload.ToJsonString() });
        }

        await database.SaveChangesAsync(cancellationToken);

        return updated;
    }

    private static void SetOrRemove(JsonObject payload, string key, object? value)
    {
        if (value is null)
        {
            payload.Remove(key);
            return;
        }

        payload[key] = value switch
        {
            Guid id => JsonValue.Create(id),
            string text => JsonValue.Create(text),
            _ => JsonSerializer.SerializeToNode(value)
        };
    }

    private static Rejection PendingRejection(string accountingCode) =>
        new(
            RejectionCodes.INVENTORY_ACCOUNTING_PENDING,
            "The stock posting is committed and its journal entry is pending.",
            new Dictionary<string, string> { ["accountingCode"] = accountingCode });
}
