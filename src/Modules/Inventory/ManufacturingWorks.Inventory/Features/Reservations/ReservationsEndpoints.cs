using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReservationEntity = ManufacturingWorks.Inventory.Reservation;
using ReservationContract = ManufacturingWorks.Contracts.Inventory.Reservation;

namespace ManufacturingWorks.Inventory;

internal static class ReservationsEndpoints
{
    internal static async Task<IResult> Create(
        StockReservations reservations,
        IEnumerable<IReserveDemandSource> demandSources,
        IItemCatalog items,
        ITrackingDirectory tracking,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        IInventorySettingsReader inventorySettings,
        ClaimsPrincipal principal,
        HttpRequest request,
        CreateReservationRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.ReservationManage, body.WarehouseId, cancellationToken);
        var idempotencyKey = request.IdempotencyKey();
        var tenantId = session.RequiredTenantId;
        var quantity = InventoryFormat.ParseQuantity(body.Quantity, "quantity");
        var demand = InventoryFormat.ParseDocument(body.DemandRef, "demandRef");
        var now = DateTimeOffset.UtcNow;

        var existing = await reservations.FindByKeyAsync(tenantId, idempotencyKey, cancellationToken);

        if (existing is not null)
        {
            return Results.Ok(await reservations.ViewAsync(existing.Id, cancellationToken));
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        Format.EnsureIdentifier(body.ItemId, "itemId");
        Format.EnsureIdentifier(body.WarehouseId, "warehouseId");
        Format.EnsureIdentifier(body.StorageLocationId, "storageLocationId");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);

        var snapshot = await items.Get(tenantId, body.ItemId, cancellationToken);
        var resolved = await InventoryTracking.ResolveAsync(
            tracking,
            snapshot,
            body.LotId,
            body.LotCode,
            body.LotExpiresAt,
            body.SerialId,
            body.SerialCode,
            cancellationToken);

        var source = demandSources.FirstOrDefault(candidate =>
            string.Equals(candidate.Module, demand.Module, StringComparison.OrdinalIgnoreCase));

        if (source is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_DEMAND_INVALID,
                "The demand document does not resolve through a registered demand source.",
                new Dictionary<string, string> { ["demandRef"] = "Unknown demand module or document." });
        }

        var resolvedDocuments = await source.Find(
            tenantId,
            body.LegalEntityId,
            [demand.DocumentId],
            cancellationToken);

        if (!resolvedDocuments.TryGetValue(demand.DocumentId, out var resolvedDemand))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_DEMAND_INVALID,
                "The demand document is unknown, belongs to another legal entity, or is not reservable.",
                new Dictionary<string, string>
                {
                    ["demandRef"] = "Must reference a reservable demand document of the legal entity.",
                    ["documentId"] = demand.DocumentId.ToString(),
                });
        }

        if (resolvedDemand.LegalEntityId != body.LegalEntityId
            || !string.Equals(resolvedDemand.Module, demand.Module, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(resolvedDemand.DocumentType, demand.DocumentType, StringComparison.OrdinalIgnoreCase)
            || !resolvedDemand.Reservable)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_DEMAND_INVALID,
                "The demand document is unknown, belongs to another legal entity, or is not reservable.",
                new Dictionary<string, string>
                {
                    ["demandRef"] = "Must reference a reservable demand document of the legal entity.",
                    ["documentId"] = demand.DocumentId.ToString(),
                });
        }

        demand = demand with
        {
            Module = resolvedDemand.Module,
            DocumentType = resolvedDemand.DocumentType,
            DocumentNumber = resolvedDemand.DocumentNumber,
        };

        var settings = await inventorySettings.Get(tenantId, body.LegalEntityId, cancellationToken);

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
                now.AddDays(settings.ReservationExpiryDays),
                resolved.LotId,
                resolved.SerialId,
                body.Ownership,
                body.OwnerPartyId),
            cancellationToken);

        return Results.Created(
            $"/api/v1/reservations/{result.ReservationId}",
            await reservations.ViewAsync(result.ReservationId, cancellationToken));
    }

    internal static async Task<IResult> Get(
        Guid reservationId,
        StockReservations reservations,
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var reservation = await database.Reservations
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == session.RequiredTenantId && x.Id == reservationId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The reservation does not exist.");

        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.ReservationManage, reservation.WarehouseId, cancellationToken);

        return Results.Ok(await reservations.ViewAsync(reservationId, cancellationToken));
    }

    internal static async Task<IResult> List(
        InventoryDbContext database,
        IBusinessPartnerDirectory businessPartners,
        IScopeAuthorizer scopeAuthorizer,
        IEnumerable<IReserveDemandSource> demandSources,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        string? ownership,
        Guid? ownerPartyId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is { } entityId)
        {
            await scopeAuthorizer.Demand(InventoryPermissions.ReservationManage, entityId, cancellationToken);
        }
        else
        {
            session.Demand(InventoryPermissions.ReservationManage);
        }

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

        if (!string.IsNullOrWhiteSpace(ownership) || ownerPartyId is not null)
        {
            var normalized = await StockOwnership.ResolveAsync(
                businessPartners,
                session.RequiredTenantId,
                ownership,
                ownerPartyId,
                cancellationToken);
            query = query.Where(x => x.Ownership == normalized.Ownership);

            if (normalized.OwnerPartyId is { } owner)
            {
                query = query.Where(x => x.OwnerPartyId == owner);
            }
            else
            {
                query = query.Where(x => x.OwnerPartyId == null);
            }
        }

        var limit = request.Limit();
        var cursor = request.Cursor();

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        var demandNumbers = await ResolveDemandNumbersAsync(
            rows,
            demandSources,
            session.RequiredTenantId,
            cancellationToken);

        return Results.Ok(new PageView<ReservationView>(
            rows.Select(row => new ReservationView(
                row.Id,
                row.LegalEntityId,
                row.ItemId,
                row.WarehouseId,
                row.StorageLocationId,
                row.LotId,
                row.SerialId,
                Format.Quantity(row.Quantity, row.Uom),
                Format.Quantity(row.ReleasedQuantity, row.Uom),
                Format.Quantity(row.ConsumedQuantity, row.Uom),
                Format.Quantity(StockReservations.OpenQuantity(row), row.Uom),
                StockReservations.Status(row),
                row.ReleaseReason,
                row.ReleasedBy,
                new DocumentRefView(
                    row.DemandModule,
                    row.DemandType,
                    row.DemandId,
                    demandNumbers.GetValueOrDefault(row.DemandId),
                    null),
                row.ExpiresAt,
                row.CreatedAt,
                row.Version,
                row.Ownership,
                row.OwnerPartyId)).ToList(),
            page));
    }

    internal static async Task<IResult> Demands(
        IEnumerable<IReserveDemandSource> demandSources,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        string? query,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STOCK_KEY_INCOMPLETE,
                "legalEntityId is required for a demand search.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(InventoryPermissions.ReservationManage, legalEntityId.Value, cancellationToken);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var documents = new List<ReservationDemandDocument>();

        foreach (var source in demandSources)
        {
            var found = await source.Search(tenantId, legalEntityId.Value, query, limit, cancellationToken);
            documents.AddRange(found);
        }

        var views = documents
            .OrderBy(document => document.DocumentNumber, StringComparer.OrdinalIgnoreCase)
            .ThenBy(document => document.Module, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(document => new ReservationDemandView(
                document.LegalEntityId,
                document.Module,
                document.DocumentType,
                document.DocumentId,
                document.DocumentNumber,
                document.Status,
                document.Reservable))
            .ToList();

        return Results.Ok(new PageView<ReservationDemandView>(views, new PageMetaView(null, false)));
    }

    private static async Task<Dictionary<Guid, string>> ResolveDemandNumbersAsync(
        IReadOnlyList<Reservation> rows,
        IEnumerable<IReserveDemandSource> demandSources,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var numbers = new Dictionary<Guid, string>();
        var sources = demandSources.ToList();

        foreach (var group in rows.GroupBy(row => new { row.LegalEntityId, row.DemandModule }))
        {
            var source = sources.FirstOrDefault(candidate =>
                string.Equals(candidate.Module, group.Key.DemandModule, StringComparison.OrdinalIgnoreCase));

            if (source is null)
            {
                continue;
            }

            var documents = await source.Find(
                tenantId,
                group.Key.LegalEntityId,
                group.Select(row => row.DemandId).Distinct().ToList(),
                cancellationToken);

            foreach (var document in documents.Values)
            {
                numbers[document.DocumentId] = document.DocumentNumber;
            }
        }

        return numbers;
    }

    internal static async Task<IResult> Release(
        Guid reservationId,
        StockReservations reservations,
        InventoryDbContext database,
        IItemCatalog items,
        IUomConverter uomConverter,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext http,
        ReleaseReservationRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var idempotencyKey = http.Request.IdempotencyKey();
        var tenantId = session.RequiredTenantId;
        var reservation = await reservations.LoadAsync(tenantId, reservationId, cancellationToken);
        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.ReservationManage, reservation.WarehouseId, cancellationToken);

        var posted = await InventoryPostingKeys.FindAsync(
            database,
            tenantId,
            StockReservations.ReleasedKind,
            idempotencyKey,
            cancellationToken);

        if (posted is not null)
        {
            if (posted.PostingId != reservationId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_IDEMPOTENCY_KEY_REUSED,
                    "The idempotency key is already bound to another reservation release.",
                    new Dictionary<string, string> { ["idempotencyKey"] = idempotencyKey });
            }

            http.SetVersionHeader(reservation.Version);
            return Results.Ok(await reservations.ViewAsync(reservationId, cancellationToken));
        }

        http.Request.RequireVersion(reservation.Version);
        var remaining = StockReservations.OpenQuantity(reservation);

        if (remaining <= 0)
        {
            http.SetVersionHeader(reservation.Version);
            return Results.Ok(await reservations.ViewAsync(reservationId, cancellationToken));
        }

        var requested = remaining;

        if (body.Quantity is not null)
        {
            var parsed = InventoryFormat.ParseQuantity(body.Quantity, "quantity");
            var snapshot = await items.Get(tenantId, reservation.ItemId, cancellationToken);
            requested = await InventoryItems.BaseQuantityAsync(
                uomConverter,
                tenantId,
                snapshot,
                parsed.Value,
                parsed.Uom,
                cancellationToken);
        }

        await reservations.ReleaseAsync(
            reservation,
            requested,
            idempotencyKey,
            cancellationToken);

        var current = await reservations.LoadAsync(tenantId, reservationId, cancellationToken);
        http.SetVersionHeader(current.Version);

        return Results.Ok(await reservations.ViewAsync(reservationId, cancellationToken));
    }

    internal static async Task<IResult> Consume(
        Guid reservationId,
        StockReservations reservations,
        IStockMovementPostings stockPostings,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        ConsumeReservationRequest body,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An issue body is required to consume a reservation.",
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        var session = principal.Session();
        var idempotencyKey = request.IdempotencyKey();
        var reservation = await reservations.LoadAsync(session.RequiredTenantId, reservationId, cancellationToken);
        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.ReservationManage, reservation.WarehouseId, cancellationToken);

        Format.EnsureIdentifier(body.WarehouseId, "warehouseId");
        Format.EnsureIdentifier(body.StorageLocationId, "storageLocationId");

        if (string.IsNullOrWhiteSpace(body.Quantity)
            || !decimal.TryParse(body.Quantity, NumberStyles.Number, CultureInfo.InvariantCulture, out var rawQuantity))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_QUANTITY_INVALID,
                "A decimal quantity is required.",
                new Dictionary<string, string> { ["quantity"] = "A decimal quantity is required." });
        }

        var quantity = Amounts.RoundQuantity(rawQuantity);

        if (quantity <= 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_QUANTITY_INVALID,
                "A reservation consumption requires a positive quantity.",
                new Dictionary<string, string> { ["quantity"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture) });
        }

        var uom = string.IsNullOrWhiteSpace(body.Uom) ? reservation.Uom : body.Uom.Trim();

        if (uom.Length > 16)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A unit of measure may not exceed 16 characters.",
                new Dictionary<string, string> { ["uom"] = "At most 16 characters." });
        }

        var source = InventoryFormat.ParseDocument(body.Source, "source");
        var movement = await stockPostings.PostGoodsIssue(
            new StockMovementRequest(
                idempotencyKey,
                reservation.LegalEntityId,
                source,
                [
                    new StockMovementLine(
                        reservation.ItemId,
                        quantity,
                        uom,
                        body.WarehouseId,
                        body.StorageLocationId,
                        null,
                        reservation.LotId,
                        reservation.SerialId,
                        null,
                        null,
                        null,
                        null,
                        reservationId,
                        Ownership: reservation.Ownership,
                        OwnerPartyId: reservation.OwnerPartyId),
                ]),
            cancellationToken);

        return Results.Ok(movement);
    }
}
