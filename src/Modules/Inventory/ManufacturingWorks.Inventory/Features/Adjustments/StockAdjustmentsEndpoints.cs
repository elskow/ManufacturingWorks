using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

internal static class StockAdjustmentsEndpoints
{
    internal const string Kind = "stock_adjustment";
    internal const string PostKind = "stock_adjustment_post";

    internal static async Task<IResult> Create(
        InventoryDbContext database,
        IItemCatalog items,
        ITrackingDirectory tracking,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        IWarehouseDirectory warehouseDirectory,
        IBusinessPartnerDirectory businessPartners,
        IDocumentNumbering numbering,
        IApprovalWorkflow approvalWorkflow,
        IAccountingPosting accounting,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CreateStockAdjustmentRequest body,
        IUomConverter uomConverter,
        IAttachmentDirectory attachments,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.AdjustManage, body.WarehouseId, cancellationToken);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var idempotencyKey = request.IdempotencyKey();
        var now = DateTimeOffset.UtcNow;
        var fingerprint = InventoryPostingKeys.Fingerprint(body);

        var existing = await InventoryPostingKeys.FindAsync(database, tenantId, Kind, idempotencyKey, cancellationToken);

        if (existing is not null)
        {
            InventoryPostingKeys.EnsureCompatible(existing, fingerprint, idempotencyKey);
            await AdjustmentAccounting.RetryAsync(database, legalEntities, accounting, tenantId, existing.PostingId, cancellationToken);
            return Results.Ok(await ViewAdjustmentAsync(database, legalEntities, tenantId, existing.PostingId, cancellationToken));
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        Format.EnsureIdentifier(body.ItemId, "itemId");
        Format.EnsureIdentifier(body.WarehouseId, "warehouseId");

        if (body.EvidenceAttachmentId is { } evidenceAttachmentId
            && await attachments.Get(tenantId, evidenceAttachmentId, cancellationToken) is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_EVIDENCE_ATTACHMENT_UNKNOWN,
                "The evidence attachment does not exist in this tenant.",
                new Dictionary<string, string> { ["evidenceAttachmentId"] = evidenceAttachmentId.ToString() });
        }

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
        var (ownership, ownerPartyId) = await StockOwnership.ResolveAsync(
            businessPartners,
            tenantId,
            body.Ownership,
            body.OwnerPartyId,
            cancellationToken);
        var storageLocationId = await InventoryLocations.ResolveAsync(
            warehouseDirectory,
            body.LegalEntityId,
            body.WarehouseId,
            body.StorageLocationId,
            cancellationToken);

        var snapshot = await items.Get(tenantId, body.ItemId, cancellationToken);
        var settings = await items.GetCompanySettings(tenantId, body.ItemId, body.LegalEntityId, cancellationToken);
        InventoryItems.EnsureStockManaged(snapshot, settings);

        var baseQuantity = await InventoryItems.BaseQuantityAsync(
            uomConverter,
            tenantId,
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
        var postingId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = Kind,
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = fingerprint,
            PostingId = adjustmentId,
            CreatedAt = now,
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            var actual = await InventoryPostingKeys.FindAsync(database, tenantId, Kind, idempotencyKey, cancellationToken)
                ?? throw new Rejection(RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED, "The adjustment key exists without its adjustment.");
            InventoryPostingKeys.EnsureCompatible(actual, fingerprint, idempotencyKey);
            await AdjustmentAccounting.RetryAsync(database, legalEntities, accounting, tenantId, actual.PostingId, cancellationToken);
            return Results.Ok(await ViewAdjustmentAsync(database, legalEntities, tenantId, actual.PostingId, cancellationToken));
        }

        var number = (await numbering.Allocate(
            new DocumentNumberRequest("Inventory", "stock_adjustment", body.LegalEntityId),
            cancellationToken)).Value;
        var instruction = new AdjustmentInstruction(
            adjustmentId,
            postingId,
            body.LegalEntityId,
            body.ItemId,
            body.WarehouseId,
            storageLocationId,
            resolved.LotId,
            resolved.SerialId,
            status,
            baseQuantity,
            snapshot.BaseUom,
            reason,
            body.EvidenceAttachmentId,
            body.ReversalOf,
            idempotencyKey,
            ownership,
            ownerPartyId);
        var preview = await AdjustmentPoster.PrepareAsync(database, instruction, tenantId, now, cancellationToken);

        if (preview.Computation.RequiresApproval)
        {
            var approval = await approvalWorkflow.OpenRequired(
                "stock_adjustment",
                body.LegalEntityId,
                adjustmentId,
                Math.Abs(preview.Computation.ValueDelta),
                entity.BaseCurrency,
                DateOnly.FromDateTime(now.UtcDateTime),
                cancellationToken);
            var (pendingHeader, pendingLine) = AdjustmentPoster.BuildPending(
                instruction,
                preview,
                tenantId,
                actorUserId,
                correlationId,
                number,
                now,
                approval.InstanceId);
            database.StockAdjustments.Add(pendingHeader);
            database.StockAdjustmentLines.Add(pendingLine);

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            await auditTrail.Append(
                new AuditEntry(
                    "pending_approval",
                    "StockAdjustment",
                    pendingHeader.Id,
                    body.LegalEntityId,
                    null,
                    new
                    {
                        pendingHeader.Number,
                        pendingHeader.QuantityDelta,
                        pendingHeader.ValueDelta,
                        pendingHeader.ReasonCode,
                        pendingHeader.ApprovalInstanceId,
                    }),
                cancellationToken);

            return Results.Created(
                $"/api/v1/stock-adjustments/{pendingHeader.Id}",
                View(pendingHeader, pendingLine, entity.BaseCurrency));
        }

        var outcome = await AdjustmentPoster.PostAsync(
            database,
            instruction,
            tenantId,
            actorUserId,
            correlationId,
            number,
            now,
            entity.BaseCurrency,
            null,
            null,
            null,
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
        else if (string.Equals(outcome.Line.Ownership, StockOwnership.Owned, StringComparison.Ordinal))
        {
            await AdjustmentAccounting.PostAsync(accounting, database, entity, outcome, cancellationToken);
        }

        return Results.Created(
            $"/api/v1/stock-adjustments/{outcome.Header.Id}",
            View(outcome.Header, outcome.Line, entity.BaseCurrency));
    }

    internal static async Task<IResult> Post(
        Guid stockAdjustmentId,
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        IApprovalWorkflow approvalWorkflow,
        IAccountingPosting accounting,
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

        var (header, line) = await LoadAsync(database, tenantId, stockAdjustmentId, cancellationToken);
        await scopeAuthorizer.Demand(InventoryPermissions.AdjustApprove, header.LegalEntityId, cancellationToken);

        var existingKey = await InventoryPostingKeys.FindAsync(database, tenantId, PostKind, idempotencyKey, cancellationToken);

        if (existingKey is not null)
        {
            if (existingKey.PostingId != stockAdjustmentId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_IDEMPOTENCY_KEY_REUSED,
                    "The idempotency key is already bound to another stock adjustment posting.",
                    new Dictionary<string, string> { ["idempotencyKey"] = idempotencyKey });
            }

            await AdjustmentAccounting.RetryAsync(database, legalEntities, accounting, tenantId, stockAdjustmentId, cancellationToken);
            http.SetVersionHeader(header.Version);
            return Results.Ok(await ViewAdjustmentAsync(database, legalEntities, tenantId, stockAdjustmentId, cancellationToken));
        }

        if (string.Equals(header.Status, AdjustmentStatuses.Posted, StringComparison.Ordinal))
        {
            await AdjustmentAccounting.RetryAsync(database, legalEntities, accounting, tenantId, stockAdjustmentId, cancellationToken);
            http.SetVersionHeader(header.Version);
            return Results.Ok(View(header, line, (await legalEntities.Get(header.LegalEntityId, cancellationToken)).BaseCurrency));
        }

        if (!string.Equals(header.Status, AdjustmentStatuses.PendingApproval, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED,
                $"The stock adjustment is {header.Status} and cannot be posted.",
                new Dictionary<string, string> { ["status"] = header.Status });
        }

        var version = http.Request.RequireVersion(header.Version);

        if (header.ApprovalInstanceId is not { } approvalInstanceId || approvalInstanceId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED,
                "The stock adjustment has no approval instance.",
                new Dictionary<string, string> { ["approvalInstanceId"] = "Required." });
        }

        var approval = await approvalWorkflow.Get(approvalInstanceId, cancellationToken);

        if (string.Equals(approval.Status, "pending", StringComparison.Ordinal))
        {
            approval = await approvalWorkflow.Approve(approvalInstanceId, null, cancellationToken);
        }

        if (string.Equals(approval.Status, "pending", StringComparison.Ordinal))
        {
            http.SetVersionHeader(header.Version);
            return Results.Ok(await ViewAdjustmentAsync(database, legalEntities, tenantId, stockAdjustmentId, cancellationToken));
        }

        if (string.Equals(approval.Status, "rejected", StringComparison.Ordinal))
        {
            await RejectPendingAsync(database, tenantId, stockAdjustmentId, cancellationToken);
            throw new Rejection(
                RejectionCodes.INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED,
                "The stock adjustment approval was rejected.",
                new Dictionary<string, string> { ["approvalInstanceId"] = approvalInstanceId.ToString() });
        }

        if (!string.Equals(approval.Status, "approved", StringComparison.Ordinal)
            || approval.DecidedByUserId is not { } decidingUserId
            || decidingUserId == approval.RequestedByUserId
            || decidingUserId == header.ActorUserId)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_SELF_APPROVAL_FORBIDDEN,
                "The approval must be decided by a user other than the requestor.");
        }

        var entity = await legalEntities.Get(header.LegalEntityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var lockedHeader = await database.StockAdjustments
            .FromSqlInterpolated(
                $"""
                SELECT * FROM inventory.stock_adjustments
                WHERE tenant_id = {tenantId} AND id = {stockAdjustmentId}
                FOR UPDATE
                """)
            .AsTracking()
            .SingleAsync(cancellationToken);

        if (!string.Equals(lockedHeader.Status, AdjustmentStatuses.PendingApproval, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(cancellationToken);

            if (string.Equals(lockedHeader.Status, AdjustmentStatuses.Posted, StringComparison.Ordinal))
            {
                await AdjustmentAccounting.RetryAsync(database, legalEntities, accounting, tenantId, stockAdjustmentId, cancellationToken);
                http.SetVersionHeader(lockedHeader.Version);
                return Results.Ok(await ViewAdjustmentAsync(database, legalEntities, tenantId, stockAdjustmentId, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED,
                $"The stock adjustment is {lockedHeader.Status} and cannot be posted.",
                new Dictionary<string, string> { ["status"] = lockedHeader.Status });
        }

        if (lockedHeader.Version != version)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {lockedHeader.Version}.",
                new Dictionary<string, string> { ["version"] = lockedHeader.Version.ToString() });
        }

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = PostKind,
            IdempotencyKey = idempotencyKey,
            PostingId = stockAdjustmentId,
            CreatedAt = now,
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            await AdjustmentAccounting.RetryAsync(database, legalEntities, accounting, tenantId, stockAdjustmentId, cancellationToken);
            http.SetVersionHeader(lockedHeader.Version);
            return Results.Ok(await ViewAdjustmentAsync(database, legalEntities, tenantId, stockAdjustmentId, cancellationToken));
        }

        var lockedLine = await database.StockAdjustmentLines
            .FirstAsync(x => x.TenantId == tenantId && x.AdjustmentId == stockAdjustmentId, cancellationToken);
        var instruction = new AdjustmentInstruction(
            lockedHeader.Id,
            lockedLine.PostingId,
            lockedHeader.LegalEntityId,
            lockedLine.ItemId,
            lockedLine.WarehouseId,
            lockedLine.StorageLocationId,
            lockedLine.LotId,
            lockedLine.SerialId,
            lockedLine.StockStatus,
            lockedLine.QuantityDelta,
            lockedLine.Uom,
            lockedHeader.ReasonCode,
            lockedHeader.EvidenceAttachmentId,
            lockedLine.ReversalOfEntryId,
            lockedHeader.IdempotencyKey,
            lockedLine.Ownership,
            lockedLine.OwnerPartyId);
        var outcome = await AdjustmentPoster.PostAsync(
            database,
            instruction,
            tenantId,
            actorUserId,
            correlationId,
            lockedHeader.Number,
            now,
            entity.BaseCurrency,
            lockedHeader,
            lockedLine,
            lockedHeader.ApprovalInstanceId,
            cancellationToken);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "posted",
                "StockAdjustment",
                outcome.Header.Id,
                lockedHeader.LegalEntityId,
                header,
                outcome.Header),
            cancellationToken);

        if (outcome.Header.ValueDelta == 0)
        {
            await InventoryAccounting.MarkPostedAsync(database, outcome.Posting, outcome.Outbox, cancellationToken);
        }
        else if (string.Equals(outcome.Line.Ownership, StockOwnership.Owned, StringComparison.Ordinal))
        {
            await AdjustmentAccounting.PostAsync(accounting, database, entity, outcome, cancellationToken);
        }

        http.SetVersionHeader(outcome.Header.Version);

        return Results.Ok(View(outcome.Header, outcome.Line, entity.BaseCurrency));
    }

    internal static async Task<IResult> List(
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is { } entityId)
        {
            await scopeAuthorizer.Demand(InventoryPermissions.StockRead, entityId, cancellationToken);
        }
        else
        {
            session.Demand(InventoryPermissions.StockRead);
        }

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
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var (header, line) = await LoadAsync(database, session.RequiredTenantId, stockAdjustmentId, cancellationToken);
        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.StockRead, line.WarehouseId, cancellationToken);
        var entity = await legalEntities.Get(header.LegalEntityId, cancellationToken);

        return Results.Ok(View(header, line, entity.BaseCurrency));
    }

    internal static async Task<StockAdjustmentView> ViewAdjustmentAsync(
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        Guid tenantId,
        Guid adjustmentId,
        CancellationToken cancellationToken)
    {
        var (header, line) = await LoadAsync(database, tenantId, adjustmentId, cancellationToken);
        var entity = await legalEntities.Get(header.LegalEntityId, cancellationToken);

        return View(header, line, entity.BaseCurrency);
    }

    private static async Task RejectPendingAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid adjustmentId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var locked = await database.StockAdjustments
            .FromSqlInterpolated(
                $"""
                SELECT * FROM inventory.stock_adjustments
                WHERE tenant_id = {tenantId} AND id = {adjustmentId}
                FOR UPDATE
                """)
            .AsTracking()
            .SingleOrDefaultAsync(cancellationToken);

        if (locked is not null && string.Equals(locked.Status, AdjustmentStatuses.PendingApproval, StringComparison.Ordinal))
        {
            database.Entry(locked).CurrentValues.SetValues(locked with
            {
                Status = AdjustmentStatuses.Rejected,
                Version = locked.Version + 1,
            });
            await database.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task<(StockAdjustment Header, StockAdjustmentLine Line)> LoadAsync(
        InventoryDbContext database,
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

        return (header, line);
    }

    internal static StockAdjustmentView View(
        StockAdjustment header,
        StockAdjustmentLine line,
        string currency) => new(
        header.Id,
        header.Number,
        header.Status,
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
        line.PostingId,
        header.Version,
        line.Ownership,
        line.OwnerPartyId);
}
