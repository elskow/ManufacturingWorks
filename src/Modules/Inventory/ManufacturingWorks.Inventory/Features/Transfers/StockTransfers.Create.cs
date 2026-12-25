using System.Globalization;
using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static partial class StockTransfers
{
    internal static async Task<IResult> Create(
        InventoryDbContext database,
        IItemCatalog items,
        ITrackingDirectory tracking,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        IWarehouseDirectory warehouseDirectory,
        IBusinessPartnerDirectory businessPartners,
        IDocumentNumbering numbering,
        IInventorySettingsReader inventorySettings,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CreateStockTransferRequest body,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.TransferManage, body.FromWarehouseId, cancellationToken);
        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.TransferManage, body.ToWarehouseId, cancellationToken);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var idempotencyKey = request.IdempotencyKey();
        var parsedQuantity = InventoryFormat.ParseQuantity(body.Quantity, "quantity");
        var quantity = parsedQuantity.Value;
        var now = DateTimeOffset.UtcNow;

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        Format.EnsureIdentifier(body.ItemId, "itemId");
        Format.EnsureIdentifier(body.FromWarehouseId, "fromWarehouseId");
        Format.EnsureIdentifier(body.ToWarehouseId, "toWarehouseId");

        if (quantity <= 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_QUANTITY_INVALID,
                "A transfer requires a positive quantity.",
                new Dictionary<string, string> { ["quantity"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture) });
        }

        var fingerprint = InventoryPostingKeys.Fingerprint(body);
        var existingKey = await InventoryPostingKeys.FindAsync(
            database,
            tenantId,
            CreateKind,
            idempotencyKey,
            cancellationToken);

        if (existingKey is not null)
        {
            InventoryPostingKeys.EnsureCompatible(existingKey, fingerprint, idempotencyKey);
            var replay = await LoadAsync(database, tenantId, existingKey.PostingId, cancellationToken);
            return Results.Ok(View(replay));
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);
        var (fromOwnership, fromOwnerPartyId) = await StockOwnership.ResolveAsync(
            businessPartners,
            tenantId,
            body.FromOwnership,
            body.FromOwnerPartyId,
            cancellationToken);
        var (toOwnership, toOwnerPartyId) = await StockOwnership.ResolveAsync(
            businessPartners,
            tenantId,
            body.ToOwnership,
            body.ToOwnerPartyId,
            cancellationToken);
        var fromStorageLocationId = await InventoryLocations.ResolveAsync(
            warehouseDirectory,
            body.LegalEntityId,
            body.FromWarehouseId,
            body.FromStorageLocationId,
            cancellationToken);
        var toStorageLocationId = await InventoryLocations.ResolveAsync(
            warehouseDirectory,
            body.LegalEntityId,
            body.ToWarehouseId,
            body.ToStorageLocationId,
            cancellationToken);

        if (body.FromWarehouseId == body.ToWarehouseId && fromStorageLocationId == toStorageLocationId)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_TRANSFER_INVALID,
                "A transfer requires a different source or destination.",
                new Dictionary<string, string> { ["toStorageLocationId"] = toStorageLocationId.ToString() });
        }

        var snapshot = await items.Get(tenantId, body.ItemId, cancellationToken);
        var itemSettings = await items.GetCompanySettings(tenantId, body.ItemId, body.LegalEntityId, cancellationToken);
        InventoryItems.EnsureStockManaged(snapshot, itemSettings);
        var settings = await inventorySettings.Get(tenantId, body.LegalEntityId, cancellationToken);
        var transferTimeoutDays = settings.TransitTimeoutDays;
        var useFifo = InventoryValuationMethods.IsFifo(settings.ValuationMethod);

        var baseQuantity = await InventoryItems.BaseQuantityAsync(
            uomConverter,
            tenantId,
            snapshot,
            quantity,
            parsedQuantity.Uom,
            cancellationToken);

        var resolved = await InventoryTracking.ResolveAsync(
            tracking,
            snapshot,
            body.LotId,
            body.LotCode,
            body.LotExpiresAt,
            body.SerialId,
            body.SerialCode,
            cancellationToken);

        var lot = resolved.LotId is { } lotId
            ? await database.Lots.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == lotId, cancellationToken)
            : null;

        var serial = resolved.SerialId is { } serialId
            ? await database.SerialNumbers.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == serialId, cancellationToken)
            : null;

        InventoryItems.EnsureTracking(snapshot, baseQuantity, resolved.LotId, resolved.SerialId, lot, serial, now);

        var transferId = Guid.NewGuid();
        var issuePostingId = Guid.NewGuid();
        var issueEntryId = Guid.NewGuid();
        var reference = (await numbering.Allocate(
            new DocumentNumberRequest("Inventory", "stock_transfer", body.LegalEntityId),
            cancellationToken)).Value;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = CreateKind,
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = fingerprint,
            PostingId = transferId,
            CreatedAt = now
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            var actual = await InventoryPostingKeys.FindAsync(database, tenantId, CreateKind, idempotencyKey, cancellationToken)
                ?? throw new Rejection(RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED, "The transfer key exists without its transfer.");
            InventoryPostingKeys.EnsureCompatible(actual, fingerprint, idempotencyKey);
            var replay = await LoadAsync(database, tenantId, actual.PostingId, cancellationToken);
            return Results.Ok(View(replay));
        }

        var valuation = await InventoryValuations.LockAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.ItemId,
            now,
            cancellationToken,
            fromOwnership,
            fromOwnerPartyId);
        var sourceKey = new StockKey(
            body.ItemId,
            body.FromWarehouseId,
            fromStorageLocationId,
            resolved.LotId,
            resolved.SerialId,
            StockStatuses.Available,
            fromOwnership,
            fromOwnerPartyId);

        var transitKey = sourceKey with { StockStatus = StockStatuses.InTransit };
        var lockedBalances = new Dictionary<StockKey, StockBalance>();

        foreach (var key in new[] { sourceKey, transitKey }.OrderBy(x => x.Order, StringComparer.Ordinal))
        {
            lockedBalances[key] = await InventoryBalances.LockOneAsync(
                database,
                tenantId,
                body.LegalEntityId,
                key,
                cancellationToken);
        }

        var source = lockedBalances[sourceKey];
        var transit = lockedBalances[transitKey];
        var available = source.Quantity - source.Reserved;

        if (available < baseQuantity)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_INSUFFICIENT_AVAILABLE,
                "The transfer exceeds the eligible available quantity.",
                new Dictionary<string, string>
                {
                    ["available"] = available.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["requested"] = baseQuantity.ToString("0.000000", CultureInfo.InvariantCulture)
                });
        }

        if (valuation.Quantity < baseQuantity)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                "The transfer exceeds the legal-entity quantity.",
                new Dictionary<string, string>
                {
                    ["itemId"] = body.ItemId.ToString(),
                    ["onHand"] = valuation.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["requested"] = baseQuantity.ToString("0.000000", CultureInfo.InvariantCulture)
                });
        }

        var quantityAfter = Amounts.RoundQuantity(valuation.Quantity - baseQuantity);
        decimal unitCost;
        decimal value;
        StockValuation updatedValuation;

        if (useFifo)
        {
            var layers = await InventoryCostLayers.LoadAsync(
                database,
                tenantId,
                body.LegalEntityId,
                sourceKey,
                cancellationToken);
            var allocations = InventoryCostLayers.Consume(
                database,
                layers,
                baseQuantity,
                tenantId,
                issueEntryId,
                null,
                now);
            value = ValuationFifo.TotalValue(allocations);
            unitCost = ValuationFifo.UnitCost(baseQuantity, value);
            var valueAfter = quantityAfter == 0
                ? 0
                : Math.Max(0, Valuation.RoundValue(valuation.Value - value));
            updatedValuation = valuation with
            {
                Quantity = quantityAfter,
                Value = valueAfter,
                AverageCost = quantityAfter == 0 ? 0 : ValuationFifo.UnitCost(quantityAfter, valueAfter),
                Version = valuation.Version + 1,
                UpdatedAt = now
            };
        }
        else
        {
            unitCost = InventoryValuations.CurrentUnitCost(valuation);
            value = quantityAfter == 0
                ? valuation.Value
                : Valuation.IssueValue(baseQuantity, unitCost);
            updatedValuation = valuation with
            {
                Quantity = quantityAfter,
                Value = quantityAfter == 0 ? 0 : Math.Max(0, Valuation.RoundValue(valuation.Value - value)),
                AverageCost = quantityAfter == 0 ? 0 : unitCost,
                Version = valuation.Version + 1,
                UpdatedAt = now
            };
        }
        var beforeValuation = valuation with { };
        InventoryValuations.Set(database, valuation, updatedValuation);
        InventoryValuations.EnqueueChanged(database, tenantId, beforeValuation, updatedValuation, reference, now, correlationId);
        var displayAverage = InventoryValuations.DisplayAverage(updatedValuation);

        var updatedSource = source with
        {
            Quantity = Amounts.RoundQuantity(source.Quantity - baseQuantity),
            Value = Math.Max(0, Valuation.RoundValue(source.Value - value)),
            AverageCost = source.Quantity == baseQuantity ? 0 : displayAverage,
            Version = source.Version + 1
        };

        var updatedTransit = transit with
        {
            Quantity = Amounts.RoundQuantity(transit.Quantity + baseQuantity),
            Value = Valuation.RoundValue(transit.Value + value),
            AverageCost = displayAverage,
            Version = transit.Version + 1
        };

        InventoryBalances.Set(database, source, updatedSource);
        InventoryBalances.Set(database, transit, updatedTransit);

        var eventId = Guid.NewGuid();
        var transfer = new StockTransfer
        {
            Id = transferId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            Reference = reference,
            Status = "in_transit",
            FromWarehouseId = body.FromWarehouseId,
            FromStorageLocationId = fromStorageLocationId,
            ToWarehouseId = body.ToWarehouseId,
            ToStorageLocationId = toStorageLocationId,
            IssuedAt = now,
            ShippedAt = now,
            PlannedArrivalAt = now.AddDays(transferTimeoutDays),
            Version = 1,
            IdempotencyKey = idempotencyKey,
            CreatedAt = now,
            ActorUserId = actorUserId,
            CorrelationId = correlationId
        };

        var line = new StockTransferLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            TransferId = transferId,
            ItemId = body.ItemId,
            LotId = resolved.LotId,
            SerialId = resolved.SerialId,
            Quantity = baseQuantity,
            Uom = snapshot.BaseUom,
            FromOwnership = fromOwnership,
            FromOwnerPartyId = fromOwnerPartyId,
            ToOwnership = toOwnership,
            ToOwnerPartyId = toOwnerPartyId,
            UnitCost = unitCost,
            Value = value,
            IssuePostingId = issuePostingId
        };

        var entries = new[]
        {
            Entry(tenantId, body.LegalEntityId, issuePostingId, transferId, reference, body.ItemId,
                body.FromWarehouseId, fromStorageLocationId, resolved.LotId, resolved.SerialId,
                StockStatuses.Available, -baseQuantity, unitCost, -value, entity.BaseCurrency,
                actorUserId, eventId, correlationId, now, fromOwnership, fromOwnerPartyId, issueEntryId),
            Entry(tenantId, body.LegalEntityId, issuePostingId, transferId, reference, body.ItemId,
                body.FromWarehouseId, fromStorageLocationId, resolved.LotId, resolved.SerialId,
                StockStatuses.InTransit, baseQuantity, unitCost, value, entity.BaseCurrency,
                actorUserId, eventId, correlationId, now, fromOwnership, fromOwnerPartyId)
        };

        var posting = new StockPosting
        {
            Id = issuePostingId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            Kind = "stock_transfer_issue",
            DocumentNumber = reference,
            SourceModule = "Inventory",
            SourceType = "stock_transfer",
            SourceId = transferId,
            TotalValue = value,
            Currency = entity.BaseCurrency,
            PostedAt = now,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
            IdempotencyKey = idempotencyKey
        };

        database.StockTransfers.Add(transfer);
        database.StockTransferLines.Add(line);
        database.StockLedgerEntries.AddRange(entries);
        database.StockPostings.Add(posting);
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
                    legalEntityId = body.LegalEntityId,
                    transferId,
                    reference,
                    legType = "issue",
                    body.ItemId,
                    resolved.LotId,
                    resolved.SerialId,
                    fromWarehouseId = body.FromWarehouseId,
                    toWarehouseId = body.ToWarehouseId,
                    fromOwnership,
                    fromOwnerPartyId,
                    toOwnership,
                    toOwnerPartyId,
                    quantity = baseQuantity,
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
                "issued",
                "StockTransfer",
                transferId,
                body.LegalEntityId,
                null,
                new { reference, quantity = baseQuantity, unitCost, value }),
            cancellationToken);

        return Results.Created($"/api/v1/stock-transfers/{transferId}", View(new TransferDocument(transfer, line)));
    }

}
