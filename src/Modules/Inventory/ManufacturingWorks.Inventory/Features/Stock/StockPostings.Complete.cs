using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;

namespace ManufacturingWorks.Inventory;

public sealed partial class StockMovementPostings
{
    private PostingDraft QueuePosting(
        MovementApplication movement,
        PostingContext context,
        StockMovementRequest request,
        PostingDefinition definition,
        LegalEntitySnapshot entity,
        Guid postingId,
        Guid eventId,
        DateTimeOffset now,
        string documentNumber)
    {
        var entries = movement.Entries;
        var totalValue = entries
            .Where(x => string.Equals(x.Ownership, StockOwnership.Owned, StringComparison.Ordinal))
            .Sum(x => Math.Abs(x.Value));
        var accountingRequired = entries.Any(x => string.Equals(x.Ownership, StockOwnership.Owned, StringComparison.Ordinal))
            && !string.Equals(definition.AccountingEventType, InventoryAccounting.NotRequired, StringComparison.Ordinal);
        var initialAccountingStatus = accountingRequired
            ? InventoryAccounting.Pending
            : InventoryAccounting.NotRequired;
        var varianceEventType = movement.VarianceValue > 0m
            ? InventoryAccounting.PurchasePriceVarianceLoss
            : movement.VarianceValue < 0m
                ? InventoryAccounting.PurchasePriceVarianceGain
                : null;
        var posting = new StockPosting
        {
            Id = postingId,
            TenantId = context.TenantId,
            LegalEntityId = request.LegalEntityId,
            Kind = definition.Kind,
            DocumentNumber = documentNumber,
            SourceModule = request.Source.Module,
            SourceType = request.Source.DocumentType,
            SourceId = request.Source.DocumentId,
            SourceVersion = request.Source.Version,
            TotalValue = Valuation.RoundValue(totalValue),
            Currency = entity.BaseCurrency,
            PostedAt = now,
            ActorUserId = context.ActorUserId,
            CorrelationId = context.CorrelationId,
            IdempotencyKey = request.IdempotencyKey,
            AccountingEventType = definition.AccountingEventType,
            AccountingStatus = initialAccountingStatus,
            VarianceValue = movement.VarianceValue,
            VarianceAccountingEventType = varianceEventType,
            VarianceAccountingStatus = varianceEventType is null
                ? InventoryAccounting.NotRequired
                : InventoryAccounting.Pending
        };

        var outbox = OutboxWriter<OutboxMessage>.Create(
            context.TenantId,
            eventId,
            definition.EventType,
            new
            {
                eventId,
                tenantId = context.TenantId,
                legalEntityId = request.LegalEntityId,
                postingId,
                documentNumber,
                accountingStatus = initialAccountingStatus,
                varianceValue = movement.VarianceValue,
                varianceEventType,
                varianceAccountingStatus = varianceEventType is null
                    ? InventoryAccounting.NotRequired
                    : InventoryAccounting.Pending,
                source = Source(request.Source),
                lines = entries.Select(x => new
                {
                    x.ItemId,
                    x.WarehouseId,
                    x.StorageLocationId,
                    x.LotId,
                    x.SerialId,
                    x.StockStatus,
                    x.Ownership,
                    x.OwnerPartyId,
                    x.Quantity,
                    x.UnitCost,
                    x.Value
                }),
                totalValue = posting.TotalValue,
                currency = entity.BaseCurrency,
                occurredAt = now
            },
            now,
            context.CorrelationId);

        database.StockLedgerEntries.AddRange(entries);
        database.StockPostings.Add(posting);
        OutboxWriter<OutboxMessage>.Add(database, outbox);

        return new PostingDraft(accountingRequired, posting, outbox);
    }

    private async Task<PostingCompletion> CompletePostingAsync(
        PostingDraft draft,
        MovementApplication movement,
        StockMovementRequest request,
        PostingDefinition definition,
        LegalEntitySnapshot entity,
        Guid postingId,
        string documentNumber,
        CancellationToken cancellationToken)
    {
        var inspectionReferences = await OpenInspectionsAsync(
            movement.Entries,
            definition,
            request.LegalEntityId,
            request.Source.DocumentId,
            cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "posted",
                "StockPosting",
                postingId,
                request.LegalEntityId,
                null,
                new
                {
                    kind = definition.Kind,
                    documentNumber,
                    totalValue = draft.Posting.TotalValue,
                    currency = entity.BaseCurrency
                }),
            cancellationToken);

        var posting = draft.Posting;

        if (draft.AccountingRequired)
        {
            posting = await InventoryAccounting.PostAsync(
                accounting,
                database,
                entity,
                posting,
                definition.AccountingEventType,
                InventoryAccounting.StockPostingDocumentType,
                postingId,
                InventoryAccounting.StockPostingKey(postingId),
                InventoryAccounting.PostingAmountCode,
                posting.TotalValue,
                draft.Outbox,
                cancellationToken,
                posting.VarianceValue,
                posting.VarianceAccountingEventType);
        }

        return new PostingCompletion(posting, inspectionReferences);
    }

    private static StockMovement BuildMovement(
        MovementApplication movement,
        PostingCompletion completion,
        LegalEntitySnapshot entity,
        IReadOnlyList<PostingLine> lines,
        Guid postingId,
        string documentNumber)
    {
        return new StockMovement(
            postingId,
            documentNumber,
            movement.Entries.Select(x => x.Id).ToList(),
            completion.Posting.TotalValue,
            entity.BaseCurrency,
            lines.Select(x => x.StorageLocationId).ToList(),
            lines
                .Select(x =>
                {
                    movement.EntryByLineNumber.TryGetValue(x.LineNumber, out var entry);
                    return new StockMovementResultLine(
                        x.LineNumber,
                        x.ItemId,
                        x.ResultAcceptedQuantity,
                        x.ResultRejectedQuantity,
                        x.StockStatus,
                        x.WarehouseId,
                        x.StorageLocationId,
                        x.LotId,
                        x.SerialId,
                        x.ReservationId,
                        entry is not null && completion.InspectionReferences.TryGetValue(entry.Id, out var inspectionId)
                            ? inspectionId.ToString()
                            : null,
                        entry?.UnitCost);
                })
                .ToList());
    }

    private async Task<IReadOnlyDictionary<Guid, Guid>> OpenInspectionsAsync(
        IReadOnlyList<StockLedgerEntry> entries,
        PostingDefinition definition,
        Guid legalEntityId,
        Guid sourceDocumentId,
        CancellationToken cancellationToken)
    {
        var references = new Dictionary<Guid, Guid>();

        if (definition.InspectionSource is not { } sourceType)
        {
            return references;
        }

        foreach (var entry in entries.Where(x => x.StockStatus == StockStatuses.QualityHold && x.Quantity > 0))
        {
            var inspectionId = await inspectionGate.OpenInspection(
                new OpenInspectionRequest(
                    legalEntityId,
                    entry.ItemId,
                    sourceType,
                    entry.Id.ToString(),
                    sourceDocumentId,
                    entry.LotId,
                    entry.Quantity,
                    null,
                    null),
                cancellationToken);

            if (inspectionId is { } id)
            {
                references[entry.Id] = id;
            }
        }

        return references;
    }

    private static object Source(DocumentReference source) => new
    {
        module = source.Module,
        documentType = source.DocumentType,
        documentId = source.DocumentId,
        documentNumber = source.DocumentNumber,
        version = source.Version
    };
}
