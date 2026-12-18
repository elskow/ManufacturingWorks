using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ReservationEntity = ManufacturingWorks.Inventory.Reservation;
using ReservationContract = ManufacturingWorks.Contracts.Inventory.Reservation;

namespace ManufacturingWorks.Inventory;

public sealed class StockReservations(
    InventoryDbContext database,
    IItemCatalog items,
    IHttpContextAccessor httpContextAccessor,
    IAuditTrail auditTrail,
    IUomConverter uomConverter,
    IWarehouseDirectory warehouseDirectory) : IStockReservations
{
    internal const string CreatedKind = "stock_reservation";
    internal const string ReleasedKind = "reservation_release";

    public async Task<ReservationContract> Reserve(
        ReservationRequest request,
        CancellationToken cancellationToken)
    {
        var session = InventoryRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;

        Validate(request);

        var existing = await FindByKeyAsync(tenantId, request.IdempotencyKey, cancellationToken);

        if (existing is not null)
        {
            return Result(existing);
        }

        var snapshot = await items.Get(request.ItemId, cancellationToken);
        var settings = await items.GetCompanySettings(request.ItemId, request.LegalEntityId, cancellationToken);
        var (lot, serial) = await LoadTrackingAsync(tenantId, request.LotId, request.SerialId, cancellationToken);

        return await ReserveCore(
            request,
            tenantId,
            actorUserId,
            correlationId,
            now,
            snapshot,
            settings,
            lot,
            serial,
            cancellationToken);
    }

    public async Task<IReadOnlyList<ReservationOutcome>> ReserveMany(
        IReadOnlyList<ReservationRequest> requests,
        CancellationToken cancellationToken)
    {
        if (requests.Count == 0)
        {
            return [];
        }

        var session = InventoryRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;

        foreach (var request in requests)
        {
            Validate(request);
        }

        var itemIds = requests.Select(x => x.ItemId).Distinct().ToArray();
        var snapshots = (await items.GetMany(itemIds, cancellationToken)).ToDictionary(x => x.ItemId);
        var settingsByItem = new Dictionary<(Guid LegalEntityId, Guid ItemId), ItemCompanySettings>();

        foreach (var group in requests.GroupBy(x => x.LegalEntityId))
        {
            var groupItemIds = group.Select(x => x.ItemId).Distinct().ToArray();
            var groupSettings = await items.GetCompanySettingsMany(groupItemIds, group.Key, cancellationToken);

            foreach (var setting in groupSettings)
            {
                settingsByItem[(group.Key, setting.ItemId)] = setting;
            }
        }

        var keys = requests.Select(x => x.IdempotencyKey).Distinct().ToArray();
        var stored = await database.Reservations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && keys.Contains(x.IdempotencyKey))
            .ToListAsync(cancellationToken);
        var storedByKey = stored.ToDictionary(x => x.IdempotencyKey);
        var lotIds = requests.Where(x => x.LotId is not null).Select(x => x.LotId!.Value).Distinct().ToArray();
        var serialIds = requests.Where(x => x.SerialId is not null).Select(x => x.SerialId!.Value).Distinct().ToArray();
        var lots = lotIds.Length == 0
            ? new Dictionary<Guid, Lot>()
            : (await database.Lots
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && lotIds.Contains(x.Id))
                .ToListAsync(cancellationToken))
                .ToDictionary(x => x.Id);
        var serials = serialIds.Length == 0
            ? new Dictionary<Guid, SerialNumber>()
            : (await database.SerialNumbers
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && serialIds.Contains(x.Id))
                .ToListAsync(cancellationToken))
                .ToDictionary(x => x.Id);
        var outcomes = new List<ReservationOutcome>(requests.Count);

        foreach (var request in requests)
        {
            if (storedByKey.TryGetValue(request.IdempotencyKey, out var replay))
            {
                outcomes.Add(new ReservationOutcome(Result(replay), null));
                continue;
            }

            var snapshot = snapshots[request.ItemId];
            var settings = settingsByItem[(request.LegalEntityId, request.ItemId)];
            var lot = request.LotId is { } lotId ? lots.GetValueOrDefault(lotId) : null;
            var serial = request.SerialId is { } serialId ? serials.GetValueOrDefault(serialId) : null;

            try
            {
                outcomes.Add(new ReservationOutcome(
                    await ReserveCore(
                        request,
                        tenantId,
                        actorUserId,
                        correlationId,
                        now,
                        snapshot,
                        settings,
                        lot,
                        serial,
                        cancellationToken),
                    null));
            }
            catch (Rejection rejection) when (rejection.Code == RejectionCodes.INVENTORY_INSUFFICIENT_AVAILABLE)
            {
                outcomes.Add(new ReservationOutcome(null, rejection.Code));
            }
            catch (Rejection rejection) when (rejection.Code == RejectionCodes.INVENTORY_CONCURRENCY_CONFLICT)
            {
                try
                {
                    outcomes.Add(new ReservationOutcome(
                        await ReserveCore(
                            request,
                            tenantId,
                            actorUserId,
                            correlationId,
                            now,
                            snapshot,
                            settings,
                            lot,
                            serial,
                            cancellationToken),
                        null));
                }
                catch (Rejection retry) when (retry.Code == RejectionCodes.INVENTORY_INSUFFICIENT_AVAILABLE)
                {
                    outcomes.Add(new ReservationOutcome(null, retry.Code));
                }
            }
        }

        return outcomes;
    }

    private async Task<(Lot? Lot, SerialNumber? Serial)> LoadTrackingAsync(
        Guid tenantId,
        Guid? lotId,
        Guid? serialId,
        CancellationToken cancellationToken)
    {
        var lot = lotId is { } lotValue
            ? await database.Lots.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == lotValue, cancellationToken)
            : null;
        var serial = serialId is { } serialValue
            ? await database.SerialNumbers.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == serialValue, cancellationToken)
            : null;

        return (lot, serial);
    }

    private async Task<ReservationContract> ReserveCore(
        ReservationRequest request,
        Guid tenantId,
        Guid actorUserId,
        string correlationId,
        DateTimeOffset now,
        ItemSnapshot snapshot,
        ItemCompanySettings settings,
        Lot? lot,
        SerialNumber? serial,
        CancellationToken cancellationToken)
    {
        InventoryItems.EnsureStockManaged(snapshot, settings);

        var quantity = await InventoryItems.BaseQuantityAsync(
            uomConverter,
            snapshot,
            request.Quantity,
            request.Uom,
            cancellationToken);

        if (quantity <= 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_QUANTITY_INVALID,
                "A reservation requires a positive quantity.",
                new Dictionary<string, string> { ["quantity"] = quantity.ToString() });
        }

        InventoryItems.EnsureTracking(snapshot, quantity, request.LotId, request.SerialId, lot, serial, now);

        if (request.ExpiresAt <= now)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_RESERVATION_EXPIRED,
                "The reservation expiry must be in the future.",
                new Dictionary<string, string> { ["expiresAt"] = request.ExpiresAt.ToString("O") });
        }

        var storageLocationId = await InventoryLocations.ResolveAsync(
            warehouseDirectory,
            request.LegalEntityId,
            request.WarehouseId,
            request.StorageLocationId,
            cancellationToken);
        var reservationId = Guid.NewGuid();
        var key = new StockKey(
            request.ItemId,
            request.WarehouseId,
            storageLocationId,
            request.LotId,
            request.SerialId,
            StockStatuses.Available);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = CreatedKind,
            IdempotencyKey = request.IdempotencyKey,
            PostingId = reservationId,
            CreatedAt = now,
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);

            var replay = await FindByKeyAsync(tenantId, request.IdempotencyKey, cancellationToken)
                ?? throw new Rejection(RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED, "The reservation key exists without its reservation.");

            return Result(replay);
        }

        var balance = await InventoryBalances.LockOneAsync(
            database,
            tenantId,
            request.LegalEntityId,
            key,
            cancellationToken);

        var available = balance.Quantity - balance.Reserved;

        if (available < quantity)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_INSUFFICIENT_AVAILABLE,
                "The reservation exceeds the eligible available quantity.",
                new Dictionary<string, string>
                {
                    ["available"] = available.ToString("0.000000"),
                    ["requested"] = quantity.ToString("0.000000"),
                });
        }

        var updatedBalance = balance with
        {
            Reserved = Amounts.RoundQuantity(balance.Reserved + quantity),
            Version = balance.Version + 1,
        };

        InventoryBalances.Set(database, balance, updatedBalance);

        var reservation = new ReservationEntity
        {
            Id = reservationId,
            TenantId = tenantId,
            LegalEntityId = request.LegalEntityId,
            ItemId = request.ItemId,
            WarehouseId = request.WarehouseId,
            StorageLocationId = storageLocationId,
            LotId = request.LotId,
            SerialId = request.SerialId,
            StockStatus = StockStatuses.Available,
            Quantity = quantity,
            ReleasedQuantity = 0,
            Uom = snapshot.BaseUom,
            DemandModule = request.Demand.Module,
            DemandType = request.Demand.DocumentType,
            DemandId = request.Demand.DocumentId,
            IdempotencyKey = request.IdempotencyKey,
            ExpiresAt = request.ExpiresAt.ToUniversalTime(),
            CreatedAt = now,
            Version = 1,
        };

        database.Reservations.Add(reservation);

        var createdEventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                createdEventId,
                "ReservationCreated",
                new
                {
                    eventId = createdEventId,
                    tenantId,
                    legalEntityId = request.LegalEntityId,
                    reservationId,
                    request.ItemId,
                    request.WarehouseId,
                    storageLocationId,
                    request.LotId,
                    request.SerialId,
                    quantity,
                    uom = snapshot.BaseUom,
                    demand = new
                    {
                        module = request.Demand.Module,
                        documentType = request.Demand.DocumentType,
                        documentId = request.Demand.DocumentId,
                        request.Demand.DocumentNumber,
                        request.Demand.Version,
                    },
                    expiresAt = reservation.ExpiresAt,
                    occurredAt = now,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "created",
                "Reservation",
                reservationId,
                request.LegalEntityId,
                null,
                new { quantity, expiresAt = reservation.ExpiresAt, demandId = request.Demand.DocumentId }),
            cancellationToken);

        return Result(reservation);
    }

    public async Task Release(Guid reservationId, CancellationToken cancellationToken)
    {
        var session = InventoryRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var reservation = await LoadAsync(tenantId, reservationId, cancellationToken);
        var remaining = OpenQuantity(reservation);

        if (remaining <= 0)
        {
            return;
        }

        await ReleaseAsync(
            reservation,
            remaining,
            $"contract:{reservationId:N}:{reservation.Version}",
            cancellationToken);
    }

    public async Task<ReservationConsumption> Consume(
        ReservationConsumptionRequest request,
        CancellationToken cancellationToken)
    {
        var session = InventoryRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;
        var quantity = ValidateConsumption(request);

        var stored = await FindConsumptionAsync(tenantId, request.IdempotencyKey, cancellationToken);

        if (stored is not null)
        {
            return Replay(stored, request, quantity);
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var current = await LockReservationAsync(tenantId, request.ReservationId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No reservation matches the identifier.");
            var result = await ConsumeCore(request, quantity, actorUserId, correlationId, now, current, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            database.ChangeTracker.Clear();

            var replay = await FindConsumptionAsync(tenantId, request.IdempotencyKey, cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.INVENTORY_IDEMPOTENCY_KEY_REUSED,
                    "The idempotency key is already in use.");

            return Replay(replay, request, quantity);
        }
    }

    public async Task<IReadOnlyList<ReservationConsumption>> ConsumeMany(
        IReadOnlyList<ReservationConsumptionRequest> requests,
        CancellationToken cancellationToken)
    {
        if (requests.Count == 0)
        {
            return [];
        }

        var session = InventoryRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;

        for (var attempt = 0; ; attempt++)
        {
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var results = await ConsumeBatchCore(
                    requests,
                    tenantId,
                    actorUserId,
                    correlationId,
                    now,
                    cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return results;
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception) && attempt == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                database.ChangeTracker.Clear();
            }
        }
    }

    private async Task<IReadOnlyList<ReservationConsumption>> ConsumeBatchCore(
        IReadOnlyList<ReservationConsumptionRequest> requests,
        Guid tenantId,
        Guid actorUserId,
        string correlationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var quantities = requests.Select(ValidateConsumption).ToArray();
        var keys = requests.Select(x => x.IdempotencyKey).ToArray();
        var stored = await database.ReservationConsumptions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && keys.Contains(x.IdempotencyKey))
            .ToDictionaryAsync(x => x.IdempotencyKey, cancellationToken);
        var results = new ReservationConsumption?[requests.Count];
        var pending = new List<(int Index, ReservationConsumptionRequest Request, decimal Quantity)>(requests.Count);

        for (var index = 0; index < requests.Count; index++)
        {
            var request = requests[index];

            if (stored.TryGetValue(request.IdempotencyKey, out var replay))
            {
                results[index] = Replay(replay, request, quantities[index]);
                continue;
            }

            pending.Add((index, request, quantities[index]));
        }

        if (pending.Count > 0)
        {
            var reservationIds = pending.Select(x => x.Request.ReservationId).Distinct().ToArray();
            var locked = await database.Reservations
                .FromSqlInterpolated(
                    $"""
                    SELECT * FROM inventory.reservations
                    WHERE tenant_id = {tenantId}
                      AND id = ANY({reservationIds})
                    ORDER BY item_id, warehouse_id, storage_location_id, lot_id, serial_id
                    FOR UPDATE
                    """)
                .AsTracking()
                .ToListAsync(cancellationToken);
            var lockedById = locked.ToDictionary(x => x.Id);
            var ordered = pending
                .Select(x => (
                    x.Index,
                    x.Request,
                    x.Quantity,
                    Reservation: lockedById.GetValueOrDefault(x.Request.ReservationId)))
                .OrderBy(x => x.Reservation?.ItemId)
                .ThenBy(x => x.Reservation?.WarehouseId)
                .ThenBy(x => x.Reservation?.StorageLocationId)
                .ThenBy(x => x.Reservation?.LotId ?? Guid.Empty)
                .ThenBy(x => x.Reservation?.SerialId ?? Guid.Empty)
                .ToList();

            foreach (var entry in ordered)
            {
                var current = entry.Reservation
                    ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No reservation matches the identifier.");

                results[entry.Index] = await ConsumeCore(
                    entry.Request,
                    entry.Quantity,
                    actorUserId,
                    correlationId,
                    now,
                    current,
                    cancellationToken);
            }
        }

        return results!;
    }

    public async Task<IReadOnlyList<ReservationDetail>> GetActiveByDemand(
        DocumentReference demand,
        CancellationToken cancellationToken)
    {
        if (demand is null
            || string.IsNullOrWhiteSpace(demand.Module)
            || string.IsNullOrWhiteSpace(demand.DocumentType)
            || demand.DocumentId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A demand document reference is required.",
                new Dictionary<string, string> { ["demand"] = "module, documentType, and documentId are required." });
        }

        var tenantId = InventoryRequestContext.TenantId(httpContextAccessor);
        var now = DateTimeOffset.UtcNow;
        var module = demand.Module.Trim();
        var documentType = demand.DocumentType.Trim();
        var rows = await database.Reservations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.DemandModule == module
                && x.DemandType == documentType
                && x.DemandId == demand.DocumentId
                && x.ReleasedAt == null
                && x.ExpiresAt > now
                && x.Quantity > x.ReleasedQuantity + x.ConsumedQuantity)
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        return rows.Select(Detail).ToList();
    }

    private async Task<ReservationConsumption> ConsumeCore(
        ReservationConsumptionRequest request,
        decimal quantity,
        Guid actorUserId,
        string correlationId,
        DateTimeOffset now,
        ReservationEntity current,
        CancellationToken cancellationToken)
    {
        var open = OpenQuantity(current);

        if (current.ReleasedAt is not null || current.ExpiresAt <= now || open <= 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_RESERVATION_NOT_OPEN,
                "The reservation is not open for consumption.",
                new Dictionary<string, string>
                {
                    ["reservationId"] = current.Id.ToString(),
                    ["status"] = current.ReleasedAt is not null
                        ? "released"
                        : open <= 0 && current.ConsumedQuantity > 0
                            ? "consumed"
                            : current.ExpiresAt <= now
                                ? "expired"
                                : "closed",
                });
        }

        if (quantity > open)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_RESERVATION_EXCEEDS_OPEN,
                "The consumption exceeds the open quantity of the reservation.",
                new Dictionary<string, string>
                {
                    ["open"] = open.ToString("0.000000"),
                    ["requested"] = quantity.ToString("0.000000"),
                });
        }

        var key = new StockKey(
            current.ItemId,
            current.WarehouseId,
            current.StorageLocationId,
            current.LotId,
            current.SerialId,
            current.StockStatus);

        var balance = await InventoryBalances.LockExistingOneAsync(
            database,
            current.TenantId,
            current.LegalEntityId,
            key,
            cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.INVENTORY_LEDGER_PROJECTION_MISMATCH,
                "The reservation balance row is missing.",
                new Dictionary<string, string> { ["reservationId"] = current.Id.ToString() });

        var consumed = Amounts.RoundQuantity(current.ConsumedQuantity + quantity);
        var remaining = Amounts.RoundQuantity(current.Quantity - current.ReleasedQuantity - consumed);

        InventoryBalances.Set(
            database,
            balance,
            balance with
            {
                Reserved = Math.Max(0, Amounts.RoundQuantity(balance.Reserved - quantity)),
                Version = balance.Version + 1,
            });

        database.Entry(current).CurrentValues.SetValues(current with
        {
            ConsumedQuantity = consumed,
            Version = current.Version + 1,
        });

        database.ReservationConsumptions.Add(new ReservationConsumptionRecord
        {
            Id = Guid.NewGuid(),
            TenantId = current.TenantId,
            IdempotencyKey = request.IdempotencyKey,
            ReservationId = current.Id,
            Quantity = quantity,
            RemainingOpenQuantity = remaining,
            CreatedAt = now,
        });

        var consumedEventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                current.TenantId,
                consumedEventId,
                "ReservationConsumed",
                new
                {
                    eventId = consumedEventId,
                    tenantId = current.TenantId,
                    legalEntityId = current.LegalEntityId,
                    reservationId = current.Id,
                    current.ItemId,
                    current.WarehouseId,
                    current.StorageLocationId,
                    current.LotId,
                    current.SerialId,
                    quantity,
                    consumedQuantity = consumed,
                    remainingOpenQuantity = remaining,
                    uom = current.Uom,
                    demand = new
                    {
                        module = current.DemandModule,
                        documentType = current.DemandType,
                        documentId = current.DemandId,
                    },
                    occurredAt = now,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);

        if (actorUserId != Guid.Empty)
        {
            await auditTrail.Append(
                new AuditEntry(
                    "consumed",
                    "Reservation",
                    current.Id,
                    current.LegalEntityId,
                    new { open, consumed = current.ConsumedQuantity, released = current.ReleasedQuantity },
                    new { consumed = quantity, remainingOpen = remaining }),
                cancellationToken);
        }

        return new ReservationConsumption(current.Id, quantity, remaining);
    }

    internal async Task<int> ReleaseExpiredAsync(Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var expired = await database.Reservations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.ReleasedAt == null
                && x.ReleasedQuantity + x.ConsumedQuantity < x.Quantity
                && x.ExpiresAt <= now)
            .OrderBy(x => x.CreatedAt)
            .Take(500)
            .ToListAsync(cancellationToken);

        var released = 0;

        foreach (var reservation in expired)
        {
            var remaining = OpenQuantity(reservation);

            if (remaining <= 0)
            {
                continue;
            }

            await ReleaseAsync(
                reservation,
                remaining,
                $"expiry:{reservation.Id:N}:{reservation.Version}",
                cancellationToken,
                "expired",
                "system:reservation-expiry-job");
            released++;
        }

        return released;
    }

    internal async Task<ReservationView> ViewAsync(Guid id, CancellationToken cancellationToken)
    {
        var tenantId = InventoryRequestContext.TenantId(httpContextAccessor);
        var reservation = await LoadAsync(tenantId, id, cancellationToken);
        var demandType = reservation.DemandType;
        var demandModule = reservation.DemandModule;

        return new ReservationView(
            reservation.Id,
            reservation.LegalEntityId,
            reservation.ItemId,
            reservation.WarehouseId,
            reservation.StorageLocationId,
            reservation.LotId,
            reservation.SerialId,
            Format.Quantity(reservation.Quantity, reservation.Uom),
            Format.Quantity(reservation.ReleasedQuantity, reservation.Uom),
            Format.Quantity(reservation.ConsumedQuantity, reservation.Uom),
            Format.Quantity(OpenQuantity(reservation), reservation.Uom),
            Status(reservation),
            reservation.ReleaseReason,
            reservation.ReleasedBy,
            new DocumentRefView(demandModule, demandType, reservation.DemandId, null, null),
            reservation.ExpiresAt,
            reservation.CreatedAt,
            reservation.Version);
    }

    internal async Task<ReservationEntity?> LockReservationAsync(
        Guid tenantId,
        Guid reservationId,
        CancellationToken cancellationToken)
    {
        var rows = await database.Reservations
            .FromSqlInterpolated(
                $"""
                SELECT * FROM inventory.reservations
                WHERE tenant_id = {tenantId}
                  AND id = {reservationId}
                FOR UPDATE
                """)
            .AsTracking()
            .ToListAsync(cancellationToken);

        return rows.SingleOrDefault();
    }

    internal Task<ReservationConsumptionRecord?> FindConsumptionAsync(
        Guid tenantId,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        database.ReservationConsumptions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

    internal async Task<ReservationEntity?> FindByKeyAsync(
        Guid tenantId,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        await database.Reservations
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

    internal async Task<ReservationEntity> LoadAsync(
        Guid tenantId,
        Guid reservationId,
        CancellationToken cancellationToken) =>
        await database.Reservations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == reservationId, cancellationToken)
        ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No reservation matches the identifier.");

    internal async Task ReleaseAsync(
        ReservationEntity reservation,
        decimal quantity,
        string idempotencyKey,
        CancellationToken cancellationToken,
        string releaseReason = "requested",
        string? releasedBy = null)
    {
        SessionIdentity? session = httpContextAccessor.HttpContext is null ? null : InventoryRequestContext.Session(httpContextAccessor);
        var actorUserId = session?.UserId ?? Guid.Empty;
        var actor = releasedBy ?? (actorUserId == Guid.Empty ? "system" : actorUserId.ToString());
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;
        var remaining = OpenQuantity(reservation);

        if (quantity <= 0 || quantity > remaining)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_RELEASE_EXCEEDS_RESERVATION,
                "The release quantity must be positive and cannot exceed the reserved quantity.",
                new Dictionary<string, string>
                {
                    ["remaining"] = remaining.ToString("0.000000"),
                    ["requested"] = quantity.ToString("0.000000"),
                });
        }

        var key = new StockKey(
            reservation.ItemId,
            reservation.WarehouseId,
            reservation.StorageLocationId,
            reservation.LotId,
            reservation.SerialId,
            StockStatuses.Available);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = reservation.TenantId,
            Kind = ReleasedKind,
            IdempotencyKey = idempotencyKey,
            PostingId = reservation.Id,
            CreatedAt = now,
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return;
        }

        var current = await LockReservationAsync(reservation.TenantId, reservation.Id, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No reservation matches the identifier.");

        if (current.ReleasedAt is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return;
        }

        var remainingNow = current.Quantity - current.ReleasedQuantity - current.ConsumedQuantity;

        if (remainingNow <= 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return;
        }

        if (quantity > remainingNow)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_RELEASE_EXCEEDS_RESERVATION,
                "The release quantity cannot exceed the reserved quantity.",
                new Dictionary<string, string>
                {
                    ["remaining"] = remainingNow.ToString("0.000000"),
                    ["requested"] = quantity.ToString("0.000000"),
                });
        }

        var balance = await InventoryBalances.LockExistingOneAsync(
            database,
            current.TenantId,
            current.LegalEntityId,
            key,
            cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.INVENTORY_LEDGER_PROJECTION_MISMATCH,
                "The reservation balance row is missing.",
                new Dictionary<string, string> { ["reservationId"] = current.Id.ToString() });

        var releasedQuantity = current.ReleasedQuantity + quantity;
        var fullyReleased = releasedQuantity + current.ConsumedQuantity >= current.Quantity;

        var updatedBalance = balance with
        {
            Reserved = Math.Max(0, Amounts.RoundQuantity(balance.Reserved - quantity)),
            Version = balance.Version + 1,
        };

        InventoryBalances.Set(database, balance, updatedBalance);

        var updated = current with
        {
            ReleasedQuantity = Amounts.RoundQuantity(releasedQuantity),
            ReleasedAt = fullyReleased ? now : current.ReleasedAt,
            ReleaseReason = releaseReason,
            ReleasedBy = actor,
            Version = current.Version + 1,
        };

        database.Entry(current).CurrentValues.SetValues(updated);

        var releasedEventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                current.TenantId,
                releasedEventId,
                "ReservationReleased",
                new
                {
                    eventId = releasedEventId,
                    tenantId = current.TenantId,
                    legalEntityId = current.LegalEntityId,
                    reservationId = current.Id,
                    current.ItemId,
                    quantity,
                    releaseReason,
                    releasedBy = actor,
                    occurredAt = now,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "released",
                "Reservation",
                current.Id,
                current.LegalEntityId,
                new { open = remainingNow, consumed = current.ConsumedQuantity, released = current.ReleasedQuantity },
                new
                {
                    released = quantity,
                    remaining = Amounts.RoundQuantity(remainingNow - quantity),
                    releaseReason,
                    releasedBy = actor,
                    status = fullyReleased ? "released" : "active",
                },
                current.TenantId,
                actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
                releasedBy),
            cancellationToken);
    }

    private static ReservationContract Result(ReservationEntity reservation) => new(
        reservation.Id,
        OpenQuantity(reservation),
        reservation.Uom,
        reservation.ExpiresAt);

    private static ReservationDetail Detail(ReservationEntity reservation) => new(
        reservation.Id,
        reservation.LegalEntityId,
        reservation.ItemId,
        reservation.WarehouseId,
        reservation.StorageLocationId,
        reservation.LotId,
        reservation.SerialId,
        reservation.StockStatus,
        reservation.Quantity,
        reservation.ReleasedQuantity,
        reservation.ConsumedQuantity,
        OpenQuantity(reservation),
        reservation.Uom,
        new DocumentReference(reservation.DemandModule, reservation.DemandType, reservation.DemandId),
        Status(reservation),
        reservation.ExpiresAt,
        reservation.CreatedAt,
        reservation.Version);

    internal static decimal OpenQuantity(ReservationEntity reservation) =>
        Amounts.RoundQuantity(
            reservation.Quantity - reservation.ReleasedQuantity - reservation.ConsumedQuantity);

    internal static string Status(ReservationEntity reservation)
    {
        if (reservation.ReleasedAt is not null)
        {
            return "released";
        }

        return reservation.ConsumedQuantity > 0 && OpenQuantity(reservation) <= 0 ? "consumed" : "active";
    }

    private static ReservationConsumption Replay(
        ReservationConsumptionRecord stored,
        ReservationConsumptionRequest request,
        decimal quantity)
    {
        if (stored.ReservationId != request.ReservationId || stored.Quantity != quantity)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_IDEMPOTENCY_KEY_REUSED,
                "The idempotency key is already bound to a different reservation consumption.",
                new Dictionary<string, string>
                {
                    ["idempotencyKey"] = stored.IdempotencyKey,
                    ["reservationId"] = stored.ReservationId.ToString(),
                    ["quantity"] = stored.Quantity.ToString("0.000000"),
                });
        }

        return new ReservationConsumption(stored.ReservationId, stored.Quantity, stored.RemainingOpenQuantity);
    }

    private static decimal ValidateConsumption(ReservationConsumptionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 200)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An idempotency key is required and may not exceed 200 characters.",
                new Dictionary<string, string> { ["IdempotencyKey"] = "Required, at most 200 characters." });
        }

        var quantity = Amounts.RoundQuantity(request.Quantity);

        if (quantity <= 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_QUANTITY_INVALID,
                "A reservation consumption requires a positive quantity.",
                new Dictionary<string, string> { ["quantity"] = quantity.ToString("0.000000") });
        }

        return quantity;
    }

    private static void Validate(ReservationRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 200)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An idempotency key is required and may not exceed 200 characters.",
                new Dictionary<string, string> { ["IdempotencyKey"] = "Required, at most 200 characters." });
        }

        Format.EnsureIdentifier(request.LegalEntityId, "legalEntityId");
        Format.EnsureIdentifier(request.ItemId, "itemId");
        Format.EnsureIdentifier(request.WarehouseId, "warehouseId");
        Format.EnsureIdentifier(request.StorageLocationId, "storageLocationId");

        if (request.Demand is null || request.Demand.DocumentId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A demand document reference is required.",
                new Dictionary<string, string> { ["demand"] = "Required." });
        }
    }
}
