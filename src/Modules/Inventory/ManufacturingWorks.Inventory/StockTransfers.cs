using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

internal sealed record TransferDocument(StockTransfer Header, StockTransferLine Line);

internal static class StockTransfers
{
    internal const string CreateKind = "stock_transfer";
    internal const string ReceiveKind = "stock_transfer_receipt";

    internal static async Task<IResult> Create(
        InventoryDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IConfiguration configuration,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CreateStockTransferRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.TransferManage);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor);
        var idempotencyKey = InventoryRequest.IdempotencyKey(request);
        var parsedQuantity = InventoryFormat.ParseQuantity(body.Quantity, "quantity");
        var quantity = parsedQuantity.Value;
        var now = DateTimeOffset.UtcNow;

        InventoryFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        InventoryFormat.EnsureIdentifier(body.ItemId, "itemId");
        InventoryFormat.EnsureIdentifier(body.FromWarehouseId, "fromWarehouseId");
        InventoryFormat.EnsureIdentifier(body.FromStorageLocationId, "fromStorageLocationId");
        InventoryFormat.EnsureIdentifier(body.ToWarehouseId, "toWarehouseId");
        InventoryFormat.EnsureIdentifier(body.ToStorageLocationId, "toStorageLocationId");

        if (body.FromWarehouseId == body.ToWarehouseId && body.FromStorageLocationId == body.ToStorageLocationId)
        {
            throw new Rejection(
                "INVENTORY_TRANSFER_INVALID",
                "A transfer requires a different source or destination.",
                new Dictionary<string, string> { ["toStorageLocationId"] = body.ToStorageLocationId.ToString() });
        }

        if (quantity <= 0)
        {
            throw new Rejection(
                "INVENTORY_QUANTITY_INVALID",
                "A transfer requires a positive quantity.",
                new Dictionary<string, string> { ["quantity"] = quantity.ToString("0.000000") });
        }

        if (body.FromStorageLocationId == body.ToStorageLocationId && body.FromWarehouseId != body.ToWarehouseId)
        {
            throw new Rejection(
                "INVENTORY_LOCATION_WAREHOUSE_MISMATCH",
                "One storage location cannot belong to two warehouses.",
                new Dictionary<string, string> { ["storageLocationId"] = body.FromStorageLocationId.ToString() });
        }

        var existingKey = await InventoryPostingKeys.FindAsync(
            database,
            tenantId,
            CreateKind,
            idempotencyKey,
            cancellationToken);

        if (existingKey is not null)
        {
            var replay = await LoadAsync(database, tenantId, existingKey.PostingId, cancellationToken);
            return Results.Ok(View(replay));
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);

        var snapshot = await items.Get(body.ItemId, cancellationToken);
        var settings = await items.GetCompanySettings(body.ItemId, body.LegalEntityId, cancellationToken);
        InventoryItems.EnsureStockManaged(snapshot, settings);

        var baseQuantity = await InventoryItems.BaseQuantityAsync(
            services.GetService<IUomConverter>(),
            snapshot,
            quantity,
            parsedQuantity.Uom,
            cancellationToken);

        var lot = body.LotId is { } lotId
            ? await database.Lots.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == lotId, cancellationToken)
            : null;

        var serial = body.SerialId is { } serialId
            ? await database.SerialNumbers.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == serialId, cancellationToken)
            : null;

        InventoryItems.EnsureTracking(snapshot, baseQuantity, body.LotId, body.SerialId, lot, serial, now);

        var transferId = Guid.NewGuid();
        var issuePostingId = Guid.NewGuid();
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
            PostingId = transferId,
            CreatedAt = now,
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            var actual = await InventoryPostingKeys.FindAsync(database, tenantId, CreateKind, idempotencyKey, cancellationToken)
                ?? throw new Rejection("INVENTORY_POSTING_REPLAY_FAILED", "The transfer key exists without its transfer.");
            var replay = await LoadAsync(database, tenantId, actual.PostingId, cancellationToken);
            return Results.Ok(View(replay));
        }

        var sourceKey = new StockKey(
            body.ItemId,
            body.FromWarehouseId,
            body.FromStorageLocationId,
            body.LotId,
            body.SerialId,
            StockStatuses.Available);

        var transitKey = sourceKey with { StockStatus = StockStatuses.InTransit };

        await InventoryBalances.UpsertAsync(database, tenantId, body.LegalEntityId, sourceKey, cancellationToken);
        await InventoryBalances.UpsertAsync(database, tenantId, body.LegalEntityId, transitKey, cancellationToken);

        var rows = await InventoryBalances.LockGroupAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.ItemId,
            body.FromWarehouseId,
            body.LotId,
            cancellationToken);

        var source = InventoryBalances.Find(rows, sourceKey);
        var transit = InventoryBalances.Find(rows, transitKey);
        var available = source.Quantity - source.Reserved;

        if (available < baseQuantity)
        {
            throw new Rejection(
                "INVENTORY_INSUFFICIENT_AVAILABLE",
                "The transfer exceeds the eligible available quantity.",
                new Dictionary<string, string>
                {
                    ["available"] = available.ToString("0.000000"),
                    ["requested"] = baseQuantity.ToString("0.000000"),
                });
        }

        var unitCost = Valuation.CurrentUnitCost(rows);
        var value = Valuation.IssueValue(baseQuantity, unitCost);

        var updatedSource = source with
        {
            Quantity = Valuation.RoundQuantity(source.Quantity - baseQuantity),
            Value = Math.Max(0, Valuation.RoundMoney(source.Value - value)),
            AverageCost = source.Quantity == baseQuantity ? 0 : unitCost,
            Version = source.Version + 1,
        };

        var updatedTransit = transit with
        {
            Quantity = Valuation.RoundQuantity(transit.Quantity + baseQuantity),
            Value = Valuation.RoundMoney(transit.Value + value),
            AverageCost = transit.Quantity + baseQuantity == 0
                ? 0
                : Valuation.MovingAverage(transit.Quantity, transit.Value, baseQuantity, value),
            Version = transit.Version + 1,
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
            FromStorageLocationId = body.FromStorageLocationId,
            ToWarehouseId = body.ToWarehouseId,
            ToStorageLocationId = body.ToStorageLocationId,
            IssuedAt = now,
            ShippedAt = now,
            PlannedArrivalAt = now.AddDays(InventorySettings.TransitTimeoutDays(configuration)),
            Version = 1,
            IdempotencyKey = idempotencyKey,
            CreatedAt = now,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
        };

        var line = new StockTransferLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            TransferId = transferId,
            ItemId = body.ItemId,
            LotId = body.LotId,
            SerialId = body.SerialId,
            Quantity = baseQuantity,
            Uom = snapshot.BaseUom,
            UnitCost = unitCost,
            Value = value,
            IssuePostingId = issuePostingId,
        };

        var entries = new[]
        {
            Entry(tenantId, body.LegalEntityId, issuePostingId, transferId, reference, body.ItemId,
                body.FromWarehouseId, body.FromStorageLocationId, body.LotId, body.SerialId,
                StockStatuses.Available, -baseQuantity, unitCost, -value, entity.BaseCurrency,
                actorUserId, eventId, correlationId, now),
            Entry(tenantId, body.LegalEntityId, issuePostingId, transferId, reference, body.ItemId,
                body.FromWarehouseId, body.FromStorageLocationId, body.LotId, body.SerialId,
                StockStatuses.InTransit, baseQuantity, unitCost, value, entity.BaseCurrency,
                actorUserId, eventId, correlationId, now),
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
            IdempotencyKey = idempotencyKey,
        };

        database.StockTransfers.Add(transfer);
        database.StockTransferLines.Add(line);
        database.StockLedgerEntries.AddRange(entries);
        database.StockPostings.Add(posting);
        Outbox.Add(
            database,
            Outbox.Create(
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
                    body.LotId,
                    body.SerialId,
                    fromWarehouseId = body.FromWarehouseId,
                    toWarehouseId = body.ToWarehouseId,
                    quantity = baseQuantity,
                    unitCost,
                    value,
                    occurredAt = now,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await InventoryAudit.AppendAsync(
            services,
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

    internal static async Task<IResult> Receive(
        Guid stockTransferId,
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.TransferManage);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor);
        var idempotencyKey = InventoryRequest.IdempotencyKey(http.Request);
        var now = DateTimeOffset.UtcNow;

        var document = await LoadAsync(database, tenantId, stockTransferId, cancellationToken);
        var version = InventoryRequest.RequireVersion(http.Request, document.Header.Version);

        var existingKey = await InventoryPostingKeys.FindAsync(
            database,
            tenantId,
            ReceiveKind,
            idempotencyKey,
            cancellationToken);

        if (existingKey is not null)
        {
            http.Response.Headers.ETag = version.ToString();
            return Results.Ok(View(document));
        }

        if (document.Header.Status != "in_transit")
        {
            throw new Rejection(
                "INVENTORY_TRANSFER_ALREADY_RECEIVED",
                "The transfer has already been received.",
                new Dictionary<string, string> { ["stockTransferId"] = stockTransferId.ToString() });
        }

        var entity = await legalEntities.Get(document.Header.LegalEntityId, cancellationToken);
        var sourceKey = new StockKey(
            document.Line.ItemId,
            document.Header.FromWarehouseId,
            document.Header.FromStorageLocationId,
            document.Line.LotId,
            document.Line.SerialId,
            StockStatuses.InTransit);

        var destinationKey = new StockKey(
            document.Line.ItemId,
            document.Header.ToWarehouseId,
            document.Header.ToStorageLocationId,
            document.Line.LotId,
            document.Line.SerialId,
            StockStatuses.Available);

        var receiptPostingId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = ReceiveKind,
            IdempotencyKey = idempotencyKey,
            PostingId = stockTransferId,
            CreatedAt = now,
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            http.Response.Headers.ETag = version.ToString();
            return Results.Ok(View(document));
        }

        await InventoryBalances.UpsertAsync(database, tenantId, document.Header.LegalEntityId, sourceKey, cancellationToken);
        await InventoryBalances.UpsertAsync(database, tenantId, document.Header.LegalEntityId, destinationKey, cancellationToken);

        var lockedGroups = new Dictionary<Guid, List<StockBalance>>();

        foreach (var warehouseId in new[] { document.Header.FromWarehouseId, document.Header.ToWarehouseId }
                     .Distinct()
                     .OrderBy(x => x))
        {
            lockedGroups[warehouseId] = await InventoryBalances.LockGroupAsync(
                database,
                tenantId,
                document.Header.LegalEntityId,
                document.Line.ItemId,
                warehouseId,
                document.Line.LotId,
                cancellationToken);
        }

        var sourceRows = lockedGroups[document.Header.FromWarehouseId];
        var transit = InventoryBalances.Find(sourceRows, sourceKey);

        if (transit.Quantity < document.Line.Quantity)
        {
            throw new Rejection(
                "INVENTORY_INSUFFICIENT_ON_HAND",
                "The in-transit source quantity no longer covers the transfer.",
                new Dictionary<string, string>
                {
                    ["inTransit"] = transit.Quantity.ToString("0.000000"),
                    ["requested"] = document.Line.Quantity.ToString("0.000000"),
                });
        }

        var destinationRows = lockedGroups[document.Header.ToWarehouseId];
        var destination = InventoryBalances.Find(destinationRows, destinationKey);
        var unitCost = document.Line.UnitCost;
        var value = document.Line.Value;

        var updatedTransit = transit with
        {
            Quantity = Valuation.RoundQuantity(transit.Quantity - document.Line.Quantity),
            Value = Math.Max(0, Valuation.RoundMoney(transit.Value - value)),
            AverageCost = transit.Quantity == document.Line.Quantity ? 0 : transit.AverageCost,
            Version = transit.Version + 1,
        };

        var destinationQuantity = Valuation.BasisQuantity(destinationRows);
        var destinationValue = Valuation.BasisValue(destinationRows);
        var updatedDestination = destination with
        {
            Quantity = Valuation.RoundQuantity(destination.Quantity + document.Line.Quantity),
            Value = Valuation.RoundMoney(destination.Value + value),
            AverageCost = Valuation.MovingAverage(destinationQuantity, destinationValue, document.Line.Quantity, value),
            Version = destination.Version + 1,
        };

        InventoryBalances.Set(database, transit, updatedTransit);
        InventoryBalances.Set(database, destination, updatedDestination);

        var eventId = Guid.NewGuid();
        var entries = new[]
        {
            Entry(tenantId, document.Header.LegalEntityId, receiptPostingId, stockTransferId, document.Header.Reference,
                document.Line.ItemId, document.Header.FromWarehouseId, document.Header.FromStorageLocationId,
                document.Line.LotId, document.Line.SerialId, StockStatuses.InTransit,
                -document.Line.Quantity, unitCost, -value, entity.BaseCurrency, actorUserId, eventId, correlationId, now),
            Entry(tenantId, document.Header.LegalEntityId, receiptPostingId, stockTransferId, document.Header.Reference,
                document.Line.ItemId, document.Header.ToWarehouseId, document.Header.ToStorageLocationId,
                document.Line.LotId, document.Line.SerialId, StockStatuses.Available,
                document.Line.Quantity, unitCost, value, entity.BaseCurrency, actorUserId, eventId, correlationId, now),
        };

        var updatedHeader = document.Header with
        {
            Status = "received",
            ReceivedAt = now,
            Version = version + 1,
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
            IdempotencyKey = idempotencyKey,
        });

        Outbox.Add(
            database,
            Outbox.Create(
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
                    quantity = document.Line.Quantity,
                    unitCost,
                    value,
                    occurredAt = now,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await InventoryAudit.AppendAsync(
            services,
            new AuditEntry(
                "received",
                "StockTransfer",
                stockTransferId,
                document.Header.LegalEntityId,
                document.Header,
                updatedHeader),
            cancellationToken);

        http.Response.Headers.ETag = updatedHeader.Version.ToString();

        return Results.Ok(View(new TransferDocument(updatedHeader, updatedLine)));
    }

    internal static async Task<IResult> List(
        InventoryDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        bool? overdue,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var query = database.StockTransfers
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (overdue == true)
        {
            query = query.Where(x => x.Status == "in_transit" && x.PlannedArrivalAt < now);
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

        var transferIds = rows.Select(x => x.Id).ToList();
        var lines = await database.StockTransferLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && transferIds.Contains(x.TransferId))
            .ToDictionaryAsync(x => x.TransferId, cancellationToken);

        return Results.Ok(new PageView<StockTransferView>(
            rows.Select(header => View(new TransferDocument(header, lines[header.Id]))).ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid stockTransferId,
        InventoryDbContext database,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);
        var document = await LoadAsync(database, session.RequiredTenantId, stockTransferId, cancellationToken);

        http.Response.Headers.ETag = document.Header.Version.ToString();

        return Results.Ok(View(document));
    }

    internal static async Task<TransferDocument> LoadAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid transferId,
        CancellationToken cancellationToken)
    {
        var header = await database.StockTransfers
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == transferId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No stock transfer matches the identifier.");

        var line = await database.StockTransferLines
            .AsNoTracking()
            .FirstAsync(x => x.TenantId == tenantId && x.TransferId == transferId, cancellationToken);

        return new TransferDocument(header, line);
    }

    internal static StockTransferView View(TransferDocument document) => new(
        document.Header.Id,
        document.Header.Reference,
        document.Header.LegalEntityId,
        document.Line.ItemId,
        document.Line.LotId,
        document.Line.SerialId,
        InventoryFormat.Quantity(document.Line.Quantity, document.Line.Uom),
        "available",
        document.Header.FromWarehouseId,
        document.Header.FromStorageLocationId,
        document.Header.ToWarehouseId,
        document.Header.ToStorageLocationId,
        document.Header.IssuedAt,
        document.Header.ReceivedAt,
        document.Line.IssuePostingId,
        document.Line.ReceiptPostingId,
        document.Header.Version);

    private static StockLedgerEntry Entry(
        Guid tenantId,
        Guid legalEntityId,
        Guid postingId,
        Guid transferId,
        string reference,
        Guid itemId,
        Guid warehouseId,
        Guid storageLocationId,
        Guid? lotId,
        Guid? serialId,
        string status,
        decimal quantity,
        decimal unitCost,
        decimal value,
        string currency,
        Guid actorUserId,
        Guid eventId,
        string correlationId,
        DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        LegalEntityId = legalEntityId,
        PostingId = postingId,
        ItemId = itemId,
        WarehouseId = warehouseId,
        StorageLocationId = storageLocationId,
        LotId = lotId,
        SerialId = serialId,
        StockStatus = status,
        Quantity = quantity,
        UnitCost = unitCost,
        Value = value,
        Currency = currency,
        SourceModule = "Inventory",
        SourceType = "stock_transfer",
        SourceId = transferId,
        DocumentNumber = reference,
        ActorUserId = actorUserId,
        EventId = eventId,
        CorrelationId = correlationId,
        PostedAt = now,
    };
}
