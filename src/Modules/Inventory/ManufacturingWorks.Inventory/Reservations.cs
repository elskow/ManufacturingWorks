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
    IServiceProvider services) : IStockReservations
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
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor);
        var now = DateTimeOffset.UtcNow;

        Validate(request);

        var existing = await FindByKeyAsync(tenantId, request.IdempotencyKey, cancellationToken);

        if (existing is not null)
        {
            return Result(existing);
        }

        var snapshot = await items.Get(request.ItemId, cancellationToken);
        var settings = await items.GetCompanySettings(request.ItemId, request.LegalEntityId, cancellationToken);
        InventoryItems.EnsureStockManaged(snapshot, settings);

        var quantity = await InventoryItems.BaseQuantityAsync(
            services.GetService<IUomConverter>(),
            snapshot,
            request.Quantity,
            request.Uom,
            cancellationToken);

        if (quantity <= 0)
        {
            throw new Rejection(
                "INVENTORY_QUANTITY_INVALID",
                "A reservation requires a positive quantity.",
                new Dictionary<string, string> { ["quantity"] = quantity.ToString() });
        }

        var lot = request.LotId is { } lotId
            ? await database.Lots.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == lotId, cancellationToken)
            : null;

        var serial = request.SerialId is { } serialId
            ? await database.SerialNumbers.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == serialId, cancellationToken)
            : null;

        InventoryItems.EnsureTracking(snapshot, quantity, request.LotId, request.SerialId, lot, serial, now);

        if (request.ExpiresAt <= now)
        {
            throw new Rejection(
                "INVENTORY_RESERVATION_EXPIRED",
                "The reservation expiry must be in the future.",
                new Dictionary<string, string> { ["expiresAt"] = request.ExpiresAt.ToString("O") });
        }

        var reservationId = Guid.NewGuid();
        var key = new StockKey(
            request.ItemId,
            request.WarehouseId,
            request.StorageLocationId,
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
                ?? throw new Rejection("INVENTORY_POSTING_REPLAY_FAILED", "The reservation key exists without its reservation.");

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
                "INVENTORY_INSUFFICIENT_AVAILABLE",
                "The reservation exceeds the eligible available quantity.",
                new Dictionary<string, string>
                {
                    ["available"] = available.ToString("0.000000"),
                    ["requested"] = quantity.ToString("0.000000"),
                });
        }

        var updatedBalance = balance with
        {
            Reserved = Valuation.RoundQuantity(balance.Reserved + quantity),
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
            StorageLocationId = request.StorageLocationId,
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
                    request.StorageLocationId,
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

        await InventoryAudit.AppendAsync(
            services,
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
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor);
        var now = DateTimeOffset.UtcNow;
        var quantity = ValidateConsumption(request);

        var stored = await FindConsumptionAsync(tenantId, request.IdempotencyKey, cancellationToken);

        if (stored is not null)
        {
            return Replay(stored, request, quantity);
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var current = await LockReservationAsync(tenantId, request.ReservationId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No reservation matches the identifier.");

        stored = await FindConsumptionAsync(tenantId, request.IdempotencyKey, cancellationToken);

        if (stored is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Replay(stored, request, quantity);
        }

        var open = OpenQuantity(current);

        if (current.ReleasedAt is not null || current.ExpiresAt <= now || open <= 0)
        {
            throw new Rejection(
                "INVENTORY_RESERVATION_NOT_OPEN",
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
                "INVENTORY_RESERVATION_EXCEEDS_OPEN",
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
            tenantId,
            current.LegalEntityId,
            key,
            cancellationToken)
            ?? throw new Rejection(
                "INVENTORY_LEDGER_PROJECTION_MISMATCH",
                "The reservation balance row is missing.",
                new Dictionary<string, string> { ["reservationId"] = current.Id.ToString() });

        var consumed = Valuation.RoundQuantity(current.ConsumedQuantity + quantity);
        var remaining = Valuation.RoundQuantity(current.Quantity - current.ReleasedQuantity - consumed);

        InventoryBalances.Set(
            database,
            balance,
            balance with
            {
                Reserved = Math.Max(0, Valuation.RoundQuantity(balance.Reserved - quantity)),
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
            TenantId = tenantId,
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
                tenantId,
                consumedEventId,
                "ReservationConsumed",
                new
                {
                    eventId = consumedEventId,
                    tenantId,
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

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (InventoryErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            database.ChangeTracker.Clear();

            var replay = await FindConsumptionAsync(tenantId, request.IdempotencyKey, cancellationToken)
                ?? throw new Rejection(
                    "INVENTORY_IDEMPOTENCY_KEY_REUSED",
                    "The idempotency key is already in use.");

            return Replay(replay, request, quantity);
        }

        if (actorUserId != Guid.Empty)
        {
            await InventoryAudit.AppendAsync(
                services,
                new AuditEntry(
                    "consumed",
                    "Reservation",
                    current.Id,
                    current.LegalEntityId,
                    new { open, consumed = current.ConsumedQuantity, released = current.ReleasedQuantity },
                    new { consumed = quantity, remainingOpen = remaining }),
                cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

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
                cancellationToken);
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
            InventoryFormat.Quantity(reservation.Quantity, reservation.Uom),
            InventoryFormat.Quantity(reservation.ReleasedQuantity, reservation.Uom),
            InventoryFormat.Quantity(reservation.ConsumedQuantity, reservation.Uom),
            InventoryFormat.Quantity(OpenQuantity(reservation), reservation.Uom),
            Status(reservation),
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
        ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No reservation matches the identifier.");

    internal async Task ReleaseAsync(
        ReservationEntity reservation,
        decimal quantity,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var session = httpContextAccessor.HttpContext is null ? null : InventoryRequestContext.Session(httpContextAccessor);
        var actorUserId = session?.UserId ?? Guid.Empty;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor);
        var now = DateTimeOffset.UtcNow;
        var remaining = OpenQuantity(reservation);

        if (quantity <= 0 || quantity > remaining)
        {
            throw new Rejection(
                "INVENTORY_RELEASE_EXCEEDS_RESERVATION",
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
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No reservation matches the identifier.");

        if (current.ReleasedAt is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return;
        }

        var remainingNow = current.Quantity - current.ReleasedQuantity - current.ConsumedQuantity;

        if (quantity > remainingNow)
        {
            throw new Rejection(
                "INVENTORY_RELEASE_EXCEEDS_RESERVATION",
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
                "INVENTORY_LEDGER_PROJECTION_MISMATCH",
                "The reservation balance row is missing.",
                new Dictionary<string, string> { ["reservationId"] = current.Id.ToString() });

        var releasedQuantity = current.ReleasedQuantity + quantity;
        var fullyReleased = releasedQuantity + current.ConsumedQuantity >= current.Quantity;

        var updatedBalance = balance with
        {
            Reserved = Math.Max(0, Valuation.RoundQuantity(balance.Reserved - quantity)),
            Version = balance.Version + 1,
        };

        InventoryBalances.Set(database, balance, updatedBalance);

        var updated = current with
        {
            ReleasedQuantity = Valuation.RoundQuantity(releasedQuantity),
            ReleasedAt = fullyReleased ? now : current.ReleasedAt,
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
                    releaseReason = "requested",
                    occurredAt = now,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        if (actorUserId != Guid.Empty)
        {
            await InventoryAudit.AppendAsync(
                services,
                new AuditEntry(
                    "released",
                    "Reservation",
                    current.Id,
                    current.LegalEntityId,
                    new { open = current.Quantity - current.ReleasedQuantity - current.ConsumedQuantity, consumed = current.ConsumedQuantity },
                    new { released = quantity }),
                cancellationToken);
        }
    }

    private static ReservationContract Result(ReservationEntity reservation) => new(
        reservation.Id,
        OpenQuantity(reservation),
        reservation.Uom,
        reservation.ExpiresAt);

    internal static decimal OpenQuantity(ReservationEntity reservation) =>
        Valuation.RoundQuantity(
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
                "INVENTORY_IDEMPOTENCY_KEY_REUSED",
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
                "PLATFORM_SETTING_VALUE_INVALID",
                "An idempotency key is required and may not exceed 200 characters.",
                new Dictionary<string, string> { ["IdempotencyKey"] = "Required, at most 200 characters." });
        }

        var quantity = Valuation.RoundQuantity(request.Quantity);

        if (quantity <= 0)
        {
            throw new Rejection(
                "INVENTORY_QUANTITY_INVALID",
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
                "PLATFORM_SETTING_VALUE_INVALID",
                "An idempotency key is required and may not exceed 200 characters.",
                new Dictionary<string, string> { ["IdempotencyKey"] = "Required, at most 200 characters." });
        }

        InventoryFormat.EnsureIdentifier(request.LegalEntityId, "legalEntityId");
        InventoryFormat.EnsureIdentifier(request.ItemId, "itemId");
        InventoryFormat.EnsureIdentifier(request.WarehouseId, "warehouseId");
        InventoryFormat.EnsureIdentifier(request.StorageLocationId, "storageLocationId");

        if (request.Demand is null || request.Demand.DocumentId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A demand document reference is required.",
                new Dictionary<string, string> { ["demand"] = "Required." });
        }
    }
}

internal static class ReservationsEndpoints
{
    internal static async Task<IResult> Create(
        StockReservations reservations,
        IConfiguration configuration,
        ClaimsPrincipal principal,
        HttpRequest request,
        CreateReservationRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.ReservationManage);
        var idempotencyKey = InventoryRequest.IdempotencyKey(request);
        var tenantId = session.RequiredTenantId;
        var quantity = InventoryFormat.ParseQuantity(body.Quantity, "quantity");
        var demand = InventoryFormat.ParseDocument(body.DemandRef, "demandRef");
        var now = DateTimeOffset.UtcNow;

        var existing = await reservations.FindByKeyAsync(tenantId, idempotencyKey, cancellationToken);

        if (existing is not null)
        {
            return Results.Ok(await reservations.ViewAsync(existing.Id, cancellationToken));
        }

        var expiryDays = InventorySettings.ReservationExpiryDays(configuration);

        var result = await reservations.Reserve(
            new ReservationRequest(
                idempotencyKey,
                body.LegalEntityId,
                body.ItemId,
                body.WarehouseId,
                body.StorageLocationId,
                quantity.Value,
                quantity.Uom,
                demand,
                now.AddDays(expiryDays),
                body.LotId,
                body.SerialId),
            cancellationToken);

        return Results.Created(
            $"/api/v1/reservations/{result.ReservationId}",
            await reservations.ViewAsync(result.ReservationId, cancellationToken));
    }

    internal static async Task<IResult> List(
        InventoryDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.ReservationManage);

        var query = database.Reservations
            .AsNoTracking()
            .Where(x => x.TenantId == session.RequiredTenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        var limit = InventoryRequest.Limit(request);
        var cursor = InventoryRequest.Cursor(request);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await InventoryPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? InventoryRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<ReservationView>(
            rows.Select(row => new ReservationView(
                row.Id,
                row.LegalEntityId,
                row.ItemId,
                row.WarehouseId,
                row.StorageLocationId,
                row.LotId,
                row.SerialId,
                InventoryFormat.Quantity(row.Quantity, row.Uom),
                InventoryFormat.Quantity(row.ReleasedQuantity, row.Uom),
                InventoryFormat.Quantity(row.ConsumedQuantity, row.Uom),
                InventoryFormat.Quantity(StockReservations.OpenQuantity(row), row.Uom),
                StockReservations.Status(row),
                new DocumentRefView(row.DemandModule, row.DemandType, row.DemandId, null, null),
                row.ExpiresAt,
                row.CreatedAt,
                row.Version)).ToList(),
            page));
    }

    internal static async Task<IResult> Release(
        Guid reservationId,
        StockReservations reservations,
        InventoryDbContext database,
        ClaimsPrincipal principal,
        HttpContext http,
        ReleaseReservationRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.ReservationManage);

        var idempotencyKey = InventoryRequest.IdempotencyKey(http.Request);
        var tenantId = session.RequiredTenantId;
        var reservation = await reservations.LoadAsync(tenantId, reservationId, cancellationToken);
        var version = InventoryRequest.RequireVersion(http.Request, reservation.Version);

        var posted = await InventoryPostingKeys.FindAsync(
            database,
            tenantId,
            StockReservations.ReleasedKind,
            idempotencyKey,
            cancellationToken);

        if (posted is not null)
        {
            http.Response.Headers.ETag = version.ToString();
            return Results.Ok(await reservations.ViewAsync(reservationId, cancellationToken));
        }

        var remaining = StockReservations.OpenQuantity(reservation);
        var requested = body.Quantity is null
            ? remaining
            : InventoryFormat.ParseQuantity(body.Quantity, "quantity").Value;

        await reservations.ReleaseAsync(
            reservation,
            requested,
            idempotencyKey,
            cancellationToken);

        var current = await reservations.LoadAsync(tenantId, reservationId, cancellationToken);
        http.Response.Headers.ETag = current.Version.ToString();

        return Results.Ok(await reservations.ViewAsync(reservationId, cancellationToken));
    }

    internal static async Task<IResult> Consume(
        Guid reservationId,
        StockReservations reservations,
        ClaimsPrincipal principal,
        HttpRequest request,
        ConsumeReservationRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.ReservationManage);

        if (string.IsNullOrWhiteSpace(body.Quantity)
            || !decimal.TryParse(body.Quantity, NumberStyles.Number, CultureInfo.InvariantCulture, out var quantity))
        {
            throw new Rejection(
                "INVENTORY_QUANTITY_INVALID",
                "A decimal quantity is required.",
                new Dictionary<string, string> { ["quantity"] = "A decimal quantity is required." });
        }

        return Results.Ok(
            await reservations.Consume(
                new ReservationConsumptionRequest(
                    InventoryRequest.IdempotencyKey(request),
                    reservationId,
                    quantity),
                cancellationToken));
    }
}

public sealed class ReservationExpiryService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ReservationExpiryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(configuration.GetValue<int?>("Inventory:ReservationExpiryMinutes") ?? 5);

        using var timer = new PeriodicTimer(interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var database = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
                var reservations = scope.ServiceProvider.GetRequiredService<StockReservations>();
                var now = DateTimeOffset.UtcNow;

                var tenants = await database.Reservations
                    .AsNoTracking()
                    .Where(x => x.ReleasedAt == null
                        && x.ReleasedQuantity + x.ConsumedQuantity < x.Quantity
                        && x.ExpiresAt <= now)
                    .Select(x => x.TenantId)
                    .Distinct()
                    .ToListAsync(stoppingToken);

                foreach (var tenantId in tenants)
                {
                    await reservations.ReleaseExpiredAsync(tenantId, now, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Reservation expiry sweep failed.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken))
            {
                return;
            }
        }
    }
}
