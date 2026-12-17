using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

internal static class StockAdjustmentsEndpoints
{
    internal const string Kind = "stock_adjustment";

    internal static async Task<IResult> Create(
        InventoryDbContext database,
        IItemCatalog items,
        ITrackingDirectory tracking,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IConfiguration configuration,
        IAccountingPosting accounting,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CreateStockAdjustmentRequest body,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.AdjustManage);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var idempotencyKey = request.IdempotencyKey();
        var now = DateTimeOffset.UtcNow;

        var existing = await InventoryPostingKeys.FindAsync(database, tenantId, Kind, idempotencyKey, cancellationToken);

        if (existing is not null)
        {
            await AdjustmentAccounting.RetryAsync(database, legalEntities, accounting, tenantId, existing.PostingId, cancellationToken);
            return Results.Ok(await ViewAdjustmentAsync(database, legalEntities, tenantId, existing.PostingId, cancellationToken));
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        Format.EnsureIdentifier(body.ItemId, "itemId");
        Format.EnsureIdentifier(body.WarehouseId, "warehouseId");
        Format.EnsureIdentifier(body.StorageLocationId, "storageLocationId");

        var status = StockStatusTransitions.EnsureKnown(body.StockStatus);
        var quantity = InventoryFormat.ParseQuantity(body.QuantityDelta, "quantityDelta");
        var reason = (body.ReasonCode ?? "").Trim();

        if (reason.Length is 0 or > 48)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A reason code is required and may not exceed 48 characters.",
                new Dictionary<string, string> { ["reasonCode"] = "Required, at most 48 characters." });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);

        var snapshot = await items.Get(body.ItemId, cancellationToken);
        var settings = await items.GetCompanySettings(body.ItemId, body.LegalEntityId, cancellationToken);
        InventoryItems.EnsureStockManaged(snapshot, settings);

        var baseQuantity = await InventoryItems.BaseQuantityAsync(
            uomConverter,
            snapshot,
            quantity.Value,
            quantity.Uom,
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

        InventoryItems.EnsureTracking(snapshot, Math.Abs(baseQuantity), resolved.LotId, resolved.SerialId, lot, serial, now);

        var adjustmentId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = Kind,
            IdempotencyKey = idempotencyKey,
            PostingId = adjustmentId,
            CreatedAt = now,
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            var actual = await InventoryPostingKeys.FindAsync(database, tenantId, Kind, idempotencyKey, cancellationToken)
                ?? throw new Rejection(RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED, "The adjustment key exists without its adjustment.");
            await AdjustmentAccounting.RetryAsync(database, legalEntities, accounting, tenantId, actual.PostingId, cancellationToken);
            return Results.Ok(await ViewAdjustmentAsync(database, legalEntities, tenantId, actual.PostingId, cancellationToken));
        }

        var number = (await numbering.Allocate(
            new DocumentNumberRequest("Inventory", "stock_adjustment", body.LegalEntityId),
            cancellationToken)).Value;

        var outcome = await AdjustmentPoster.PostAsync(
            database,
            new AdjustmentInstruction(
                adjustmentId,
                body.LegalEntityId,
                body.ItemId,
                body.WarehouseId,
                body.StorageLocationId,
                resolved.LotId,
                resolved.SerialId,
                status,
                baseQuantity,
                snapshot.BaseUom,
                reason,
                body.EvidenceAttachmentId,
                body.ApprovalInstanceId,
                body.ReversalOf,
                idempotencyKey),
            tenantId,
            actorUserId,
            correlationId,
            number,
            now,
            session.Holds(InventoryPermissions.AdjustApprove),
            InventorySettings.AdjustmentApprovalThreshold(configuration),
            entity.BaseCurrency,
            cancellationToken);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "posted",
                "StockAdjustment",
                outcome.Header.Id,
                body.LegalEntityId,
                null,
                new
                {
                    outcome.Header.Number,
                    outcome.Header.QuantityDelta,
                    outcome.Header.ValueDelta,
                    outcome.Header.ReasonCode,
                    outcome.Header.ApprovalInstanceId,
                }),
            cancellationToken);

        if (outcome.Header.ValueDelta == 0)
        {
            await InventoryAccounting.MarkPostedAsync(database, outcome.Posting, outcome.Outbox, cancellationToken);
        }
        else
        {
            await AdjustmentAccounting.PostAsync(accounting, database, entity, outcome, cancellationToken);
        }

        return Results.Created(
            $"/api/v1/stock-adjustments/{outcome.Header.Id}",
            View(outcome.Header, outcome.Line, entity.BaseCurrency));
    }

    internal static async Task<IResult> List(
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.StockAdjustments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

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

        var adjustmentIds = rows.Select(x => x.Id).ToList();
        var lines = await database.StockAdjustmentLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && adjustmentIds.Contains(x.AdjustmentId))
            .ToDictionaryAsync(x => x.AdjustmentId, cancellationToken);

        var entityIds = rows.Select(x => x.LegalEntityId).Distinct().ToArray();
        var entities = await legalEntities.GetMany(entityIds, cancellationToken);
        var views = new List<StockAdjustmentView>(rows.Count);

        foreach (var header in rows)
        {
            views.Add(View(header, lines[header.Id], entities[header.LegalEntityId].BaseCurrency));
        }

        return Results.Ok(new PageView<StockAdjustmentView>(views, page));
    }

    internal static async Task<IResult> Get(
        Guid stockAdjustmentId,
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);

        return Results.Ok(await ViewAdjustmentAsync(
            database,
            legalEntities,
            session.RequiredTenantId,
            stockAdjustmentId,
            cancellationToken));
    }

    internal static async Task<StockAdjustmentView> ViewAdjustmentAsync(
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        Guid tenantId,
        Guid adjustmentId,
        CancellationToken cancellationToken)
    {
        var header = await database.StockAdjustments
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == adjustmentId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No stock adjustment matches the identifier.");

        var line = await database.StockAdjustmentLines
            .AsNoTracking()
            .FirstAsync(x => x.TenantId == tenantId && x.AdjustmentId == adjustmentId, cancellationToken);

        var entity = await legalEntities.Get(header.LegalEntityId, cancellationToken);

        return View(header, line, entity.BaseCurrency);
    }

    internal static StockAdjustmentView View(
        StockAdjustment header,
        StockAdjustmentLine line,
        string currency) => new(
        header.Id,
        header.Number,
        header.LegalEntityId,
        line.ItemId,
        line.WarehouseId,
        line.StorageLocationId,
        line.LotId,
        line.SerialId,
        line.StockStatus,
        Format.Quantity(line.QuantityDelta, line.Uom),
        Format.Money(line.ValueDelta, currency),
        header.ReasonCode,
        header.EvidenceAttachmentId,
        header.ApprovalInstanceId,
        line.ReversalOfEntryId,
        header.PostedAt,
        header.ActorUserId,
        line.PostingId);
}
