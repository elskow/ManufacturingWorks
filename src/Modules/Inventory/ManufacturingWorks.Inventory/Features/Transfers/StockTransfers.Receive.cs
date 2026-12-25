using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static partial class StockTransfers
{
    internal static async Task<IResult> Receive(
        Guid stockTransferId,
        InventoryDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        IWarehouseDirectory warehouseDirectory,
        IInventorySettingsReader inventorySettings,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var idempotencyKey = http.Request.IdempotencyKey();
        var now = DateTimeOffset.UtcNow;

        var document = await LoadAsync(database, tenantId, stockTransferId, cancellationToken);
        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.TransferManage, document.Header.FromWarehouseId, cancellationToken);
        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.TransferManage, document.Header.ToWarehouseId, cancellationToken);

        var existingKey = await InventoryPostingKeys.FindAsync(
            database,
            tenantId,
            ReceiveKind,
            idempotencyKey,
            cancellationToken);

        if (existingKey is not null)
        {
            if (existingKey.PostingId != stockTransferId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_IDEMPOTENCY_KEY_REUSED,
                    "The idempotency key is already bound to another transfer receipt.",
                    new Dictionary<string, string> { ["idempotencyKey"] = idempotencyKey });
            }

            http.SetVersionHeader(document.Header.Version);
            return Results.Ok(View(document));
        }

        var version = http.Request.RequireVersion(document.Header.Version);

        if (document.Header.Status != "in_transit")
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_TRANSFER_ALREADY_RECEIVED,
                "The transfer has already been received.",
                new Dictionary<string, string> { ["stockTransferId"] = stockTransferId.ToString() });
        }

        var item = await items.Get(tenantId, document.Line.ItemId, cancellationToken);
        var lot = document.Line.LotId is { } lotId
            ? await database.Lots
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == lotId, cancellationToken)
            : null;
        InventoryItems.EnsureLotNotExpired(item, lot, now);

        var entity = await legalEntities.Get(document.Header.LegalEntityId, cancellationToken);
        var settings = await inventorySettings.Get(tenantId, document.Header.LegalEntityId, cancellationToken);
        var useFifo = InventoryValuationMethods.IsFifo(settings.ValuationMethod);
        var fromStorageLocationId = await InventoryLocations.ResolveAsync(
            warehouseDirectory,
            document.Header.LegalEntityId,
            document.Header.FromWarehouseId,
            document.Header.FromStorageLocationId,
            cancellationToken);
        var toStorageLocationId = await InventoryLocations.ResolveAsync(
            warehouseDirectory,
            document.Header.LegalEntityId,
            document.Header.ToWarehouseId,
            document.Header.ToStorageLocationId,
            cancellationToken);
        var sourceKey = new StockKey(
            document.Line.ItemId,
            document.Header.FromWarehouseId,
            fromStorageLocationId,
            document.Line.LotId,
            document.Line.SerialId,
            StockStatuses.InTransit,
            document.Line.FromOwnership,
            document.Line.FromOwnerPartyId);

        var destinationKey = new StockKey(
            document.Line.ItemId,
            document.Header.ToWarehouseId,
            toStorageLocationId,
            document.Line.LotId,
            document.Line.SerialId,
            StockStatuses.Available,
            document.Line.ToOwnership,
            document.Line.ToOwnerPartyId);

        var receiptPostingId = Guid.NewGuid();
        var receiptEntryId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = ReceiveKind,
            IdempotencyKey = idempotencyKey,
            PostingId = stockTransferId,
            CreatedAt = now
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            http.SetVersionHeader(version);
            return Results.Ok(View(document));
        }

        var valuation = await InventoryValuations.LockAsync(
            database,
            tenantId,
            document.Header.LegalEntityId,
            document.Line.ItemId,
            now,
            cancellationToken,
            document.Line.ToOwnership,
            document.Line.ToOwnerPartyId);

        var lockedBalances = new Dictionary<StockKey, StockBalance>();

        foreach (var key in new[] { sourceKey, destinationKey }.OrderBy(x => x.Order, StringComparer.Ordinal))
        {
            lockedBalances[key] = await InventoryBalances.LockOneAsync(
                database,
                tenantId,
                document.Header.LegalEntityId,
                key,
                cancellationToken);
        }

        var transit = lockedBalances[sourceKey];

        if (transit.Quantity < document.Line.Quantity)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                "The in-transit source quantity no longer covers the transfer.",
                new Dictionary<string, string>
                {
                    ["inTransit"] = transit.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["requested"] = document.Line.Quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                });
        }

        var destination = lockedBalances[destinationKey];
        var unitCost = document.Line.UnitCost;
        var value = document.Line.Value;
        var quantityAfter = Amounts.RoundQuantity(valuation.Quantity + document.Line.Quantity);
        var valuationValueAfter = Valuation.RoundValue(valuation.Value + value);
        var average = useFifo
            ? ValuationFifo.UnitCost(quantityAfter, valuationValueAfter)
            : Valuation.MovingAverage(valuation.Quantity, valuation.Value, document.Line.Quantity, value);
        var updatedValuation = valuation with
        {
            Quantity = quantityAfter,
            Value = valuationValueAfter,
            AverageCost = quantityAfter == 0 ? 0 : average,
            Version = valuation.Version + 1,
            UpdatedAt = now
        };
        var beforeValuation = valuation with { };
        InventoryValuations.Set(database, valuation, updatedValuation);
        InventoryValuations.EnqueueChanged(database, tenantId, beforeValuation, updatedValuation, document.Header.Reference, now, correlationId);
        var displayAverage = InventoryValuations.DisplayAverage(updatedValuation);

        var updatedTransit = transit with
        {
            Quantity = Amounts.RoundQuantity(transit.Quantity - document.Line.Quantity),
            Value = Math.Max(0, Valuation.RoundValue(transit.Value - value)),
            AverageCost = transit.Quantity == document.Line.Quantity ? 0 : displayAverage,
            Version = transit.Version + 1
        };

        var updatedDestination = destination with
        {
            Quantity = Amounts.RoundQuantity(destination.Quantity + document.Line.Quantity),
            Value = Valuation.RoundValue(destination.Value + value),
            AverageCost = displayAverage,
            Version = destination.Version + 1
        };

        InventoryBalances.Set(database, transit, updatedTransit);
        InventoryBalances.Set(database, destination, updatedDestination);

        if (useFifo)
        {
            InventoryCostLayers.AddReceipt(
                database,
                tenantId,
                document.Header.LegalEntityId,
                destinationKey,
                document.Line.Quantity,
                value,
                receiptEntryId,
                1,
                now,
                now);
        }

        var eventId = Guid.NewGuid();
        var entries = new[]
        {
            Entry(tenantId, document.Header.LegalEntityId, receiptPostingId, stockTransferId, document.Header.Reference,
                document.Line.ItemId, document.Header.FromWarehouseId, fromStorageLocationId,
                document.Line.LotId, document.Line.SerialId, StockStatuses.InTransit,
                -document.Line.Quantity, unitCost, -value, entity.BaseCurrency, actorUserId, eventId, correlationId, now,
                document.Line.FromOwnership, document.Line.FromOwnerPartyId),
            Entry(tenantId, document.Header.LegalEntityId, receiptPostingId, stockTransferId, document.Header.Reference,
                document.Line.ItemId, document.Header.ToWarehouseId, toStorageLocationId,
                document.Line.LotId, document.Line.SerialId, StockStatuses.Available,
                document.Line.Quantity, unitCost, value, entity.BaseCurrency, actorUserId, eventId, correlationId, now,
                document.Line.ToOwnership, document.Line.ToOwnerPartyId, receiptEntryId)
        };

        var updatedHeader = document.Header with
        {
            Status = "received",
            ReceivedAt = now,
            Version = version + 1
        };

        var updatedLine = document.Line with { ReceiptPostingId = receiptPostingId };

        database.Entry(await database.StockTransfers.FirstAsync(x => x.Id == stockTransferId, cancellationToken))
            .CurrentValues.SetValues(updatedHeader);
        database.Entry(await database.StockTransferLines.FirstAsync(x => x.Id == document.Line.Id, cancellationToken))
            .CurrentValues.SetValues(updatedLine);

        database.StockLedgerEntries.AddRange(entries);
        database.StockPostings.Add(new StockPosting
        {
            Id = receiptPostingId,
            TenantId = tenantId,
            LegalEntityId = document.Header.LegalEntityId,
            Kind = "stock_transfer_receipt",
            DocumentNumber = document.Header.Reference,
            SourceModule = "Inventory",
            SourceType = "stock_transfer",
            SourceId = stockTransferId,
            TotalValue = value,
            Currency = entity.BaseCurrency,
            PostedAt = now,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
            IdempotencyKey = idempotencyKey
        });

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "StockTransferred",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = document.Header.LegalEntityId,
                    transferId = stockTransferId,
                    reference = document.Header.Reference,
                    legType = "receipt",
                    document.Line.ItemId,
                    document.Line.LotId,
                    document.Line.SerialId,
                    fromWarehouseId = document.Header.FromWarehouseId,
                    toWarehouseId = document.Header.ToWarehouseId,
                    fromOwnership = document.Line.FromOwnership,
                    fromOwnerPartyId = document.Line.FromOwnerPartyId,
                    toOwnership = document.Line.ToOwnership,
                    toOwnerPartyId = document.Line.ToOwnerPartyId,
                    quantity = document.Line.Quantity,
                    unitCost,
                    value,
                    occurredAt = now
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "received",
                "StockTransfer",
                stockTransferId,
                document.Header.LegalEntityId,
                document.Header,
                updatedHeader),
            cancellationToken);

        http.SetVersionHeader(updatedHeader.Version);

        return Results.Ok(View(new TransferDocument(updatedHeader, updatedLine)));
    }

}
