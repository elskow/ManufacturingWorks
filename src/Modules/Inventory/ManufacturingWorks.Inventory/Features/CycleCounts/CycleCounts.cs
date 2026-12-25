using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class CycleCounts
{
    internal const string CreateKind = "cycle_count";
    internal const string PostKind = "cycle_count_post";

    internal static async Task<IResult> Create(
        InventoryDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        IWarehouseDirectory warehouseDirectory,
        ITrackingDirectory tracking,
        IBusinessPartnerDirectory businessPartners,
        IDocumentNumbering numbering,
        IApprovalWorkflow approvalWorkflow,
        IAccountingPosting accounting,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CreateCycleCountRequest body,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.AdjustManage, body.WarehouseId, cancellationToken);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var idempotencyKey = request.IdempotencyKey();
        var now = DateTimeOffset.UtcNow;

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        Format.EnsureIdentifier(body.WarehouseId, "warehouseId");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);
        var storageLocationId = await InventoryLocations.ResolveAsync(
            warehouseDirectory,
            body.LegalEntityId,
            body.WarehouseId,
            body.StorageLocationId,
            cancellationToken);

        if (body.Lines is null || body.Lines.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_POSTING_EMPTY,
                "A cycle count requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line is required." });
        }

        var fingerprint = InventoryPostingKeys.Fingerprint(body);
        var existing = await InventoryPostingKeys.FindAsync(database, tenantId, CreateKind, idempotencyKey, cancellationToken);

        if (existing is not null)
        {
            InventoryPostingKeys.EnsureCompatible(existing, fingerprint, idempotencyKey);
            await RetryAccountingAsync(database, legalEntities, accounting, tenantId, existing.PostingId, cancellationToken);
            return Results.Ok(await ViewAsync(database, tenantId, existing.PostingId, cancellationToken));
        }

        var countId = Guid.NewGuid();
        var number = (await numbering.Allocate(
            new DocumentNumberRequest("Inventory", "cycle_count", body.LegalEntityId),
            cancellationToken)).Value;

        var resolved = new List<CycleCountLine>(body.Lines.Count);
        var keys = new HashSet<StockKey>();
        var snapshots = await InventoryItems.SnapshotsAsync(
            items,
            tenantId,
            body.Lines.Select(x => x.ItemId),
            cancellationToken);
        var settings = await InventoryItems.SettingsAsync(
            items,
            tenantId,
            body.Lines.Select(x => x.ItemId),
            body.LegalEntityId,
            cancellationToken);

        foreach (var line in body.Lines)
        {
            var status = StockStatusTransitions.EnsureKnown(line.StockStatus);
            var snapshot = snapshots[line.ItemId];
            var company = settings[line.ItemId];
            InventoryItems.EnsureStockManaged(snapshot, company);

            var counted = InventoryFormat.ParseQuantity(line.CountedQuantity, "countedQuantity");
            var quantity = await InventoryItems.BaseQuantityAsync(
                uomConverter,
                tenantId,
                snapshot,
                counted.Value,
                counted.Uom,
                cancellationToken);

            if (quantity < 0)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_QUANTITY_INVALID,
                    "A counted quantity cannot be negative.",
                    new Dictionary<string, string> { ["countedQuantity"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture) });
            }

            var (ownership, ownerPartyId) = await StockOwnership.ResolveAsync(
                businessPartners,
                tenantId,
                line.Ownership,
                line.OwnerPartyId,
                cancellationToken);

            var resolvedTracking = await InventoryTracking.ResolveAsync(
                tracking,
                snapshot,
                line.LotId,
                line.LotCode,
                line.LotExpiresAt,
                line.SerialId,
                line.SerialCode,
                cancellationToken);

            var lot = resolvedTracking.LotId is { } resolvedLotId
                ? await database.Lots.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == resolvedLotId, cancellationToken)
                : null;

            var serial = resolvedTracking.SerialId is { } resolvedSerialId
                ? await database.SerialNumbers.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == resolvedSerialId, cancellationToken)
                : null;

            InventoryItems.EnsureTracking(
                snapshot,
                quantity == 0m ? 1m : quantity,
                resolvedTracking.LotId,
                resolvedTracking.SerialId,
                lot,
                serial,
                now);

            var key = new StockKey(line.ItemId, body.WarehouseId, storageLocationId, resolvedTracking.LotId, resolvedTracking.SerialId, status, ownership, ownerPartyId);

            if (!keys.Add(key))
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_CYCLE_COUNT_DUPLICATE_KEY,
                    "A cycle count may contain one line per stock key.",
                    new Dictionary<string, string> { ["itemId"] = line.ItemId.ToString() });
            }

            resolved.Add(new CycleCountLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                CycleCountId = countId,
                ItemId = line.ItemId,
                LotId = resolvedTracking.LotId,
                SerialId = resolvedTracking.SerialId,
                StockStatus = status,
                Ownership = ownership,
                OwnerPartyId = ownerPartyId,
                CountedQuantity = quantity,
                Uom = snapshot.BaseUom
            });
        }

        var itemIds = resolved.Select(x => x.ItemId).Distinct().ToArray();
        var balances = await database.StockBalances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == body.LegalEntityId
                && x.WarehouseId == body.WarehouseId
                && x.StorageLocationId == storageLocationId
                && itemIds.Contains(x.ItemId))
            .Select(x => new
            {
                x.ItemId,
                x.WarehouseId,
                x.StorageLocationId,
                x.LotId,
                x.SerialId,
                x.StockStatus,
                x.Ownership,
                x.OwnerPartyId,
                x.Quantity
            })
            .ToListAsync(cancellationToken);

        var projectedByKey = balances.ToDictionary(
            x => new StockKey(x.ItemId, x.WarehouseId, x.StorageLocationId, x.LotId, x.SerialId, x.StockStatus, x.Ownership, x.OwnerPartyId),
            x => x.Quantity);

        for (var index = 0; index < resolved.Count; index++)
        {
            var line = resolved[index];
            var key = new StockKey(
                line.ItemId,
                body.WarehouseId,
                storageLocationId,
                line.LotId,
                line.SerialId,
                line.StockStatus,
                line.Ownership,
                line.OwnerPartyId);
            var projected = projectedByKey.GetValueOrDefault(key);

            resolved[index] = line with
            {
                ProjectedQuantity = projected,
                DifferenceQuantity = Amounts.RoundQuantity(line.CountedQuantity - projected)
            };
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = CreateKind,
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = fingerprint,
            PostingId = countId,
            CreatedAt = now
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            var actual = await InventoryPostingKeys.FindAsync(database, tenantId, CreateKind, idempotencyKey, cancellationToken)
                ?? throw new Rejection(RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED, "The cycle count key exists without its document.");
            InventoryPostingKeys.EnsureCompatible(actual, fingerprint, idempotencyKey);
            await RetryAccountingAsync(database, legalEntities, accounting, tenantId, actual.PostingId, cancellationToken);
            return Results.Ok(await ViewAsync(database, tenantId, actual.PostingId, cancellationToken));
        }

        var drafts = new List<PendingAdjustmentDraft>();
        var orderedLines = resolved
            .OrderBy(x => x.ItemId)
            .ThenBy(x => x.LotId?.ToString("N") ?? "", StringComparer.Ordinal)
            .ThenBy(x => x.SerialId?.ToString("N") ?? "", StringComparer.Ordinal)
            .ThenBy(x => x.StockStatus, StringComparer.Ordinal)
            .ThenBy(x => x.Ownership, StringComparer.Ordinal)
            .ThenBy(x => x.OwnerPartyId?.ToString("N") ?? "", StringComparer.Ordinal)
            .ThenBy(x => x.Id)
            .ToList();

        foreach (var line in orderedLines)
        {
            var key = new StockKey(
                line.ItemId,
                body.WarehouseId,
                storageLocationId,
                line.LotId,
                line.SerialId,
                line.StockStatus,
                line.Ownership,
                line.OwnerPartyId);
            var current = await EnsureReconciledAsync(database, tenantId, body.LegalEntityId, key, cancellationToken);

            if (current != line.ProjectedQuantity)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LEDGER_PROJECTION_MISMATCH,
                    "The projected quantity changed since the count was recorded.",
                    new Dictionary<string, string>
                    {
                        ["itemId"] = line.ItemId.ToString(),
                        ["recorded"] = line.ProjectedQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["current"] = current.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            if (line.DifferenceQuantity == 0)
            {
                continue;
            }

            var adjustmentId = Guid.NewGuid();
            var instruction = new AdjustmentInstruction(
                adjustmentId,
                Guid.NewGuid(),
                body.LegalEntityId,
                line.ItemId,
                body.WarehouseId,
                storageLocationId,
                line.LotId,
                line.SerialId,
                line.StockStatus,
                line.DifferenceQuantity,
                line.Uom,
                "cycle_count",
                null,
                null,
                $"cycle:{countId:N}:{line.Id:N}",
                line.Ownership,
                line.OwnerPartyId);
            var preview = await AdjustmentPoster.PrepareAsync(database, instruction, tenantId, now, cancellationToken);
            drafts.Add(new PendingAdjustmentDraft(line.Id, instruction, preview));
        }

        if (drafts.Any(x => x.Preview.Computation.RequiresApproval))
        {
            var totalValue = drafts.Sum(x => Math.Abs(x.Preview.Computation.ValueDelta));
            var approval = await approvalWorkflow.OpenRequired(
                "cycle_count",
                body.LegalEntityId,
                countId,
                totalValue,
                entity.BaseCurrency,
                DateOnly.FromDateTime(now.UtcDateTime),
                cancellationToken);
            var pending = new CycleCount
            {
                Id = countId,
                TenantId = tenantId,
                LegalEntityId = body.LegalEntityId,
                Number = number,
                WarehouseId = body.WarehouseId,
                StorageLocationId = storageLocationId,
                Status = AdjustmentStatuses.PendingApproval,
                ApprovalInstanceId = approval.InstanceId,
                CountedAt = (body.CountedAt ?? now).ToUniversalTime(),
                CreatedAt = now,
                Version = 1,
                ActorUserId = actorUserId,
                IdempotencyKey = idempotencyKey,
                CorrelationId = correlationId
            };

            database.CycleCounts.Add(pending);
            database.CycleCountLines.AddRange(resolved);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            await auditTrail.Append(
                new AuditEntry(
                    "pending_approval",
                    "CycleCount",
                    countId,
                    body.LegalEntityId,
                    null,
                    new { number, lines = resolved.Count, approvalInstanceId = approval.InstanceId, totalValue }),
                cancellationToken);

            return Results.Created($"/api/v1/cycle-counts/{countId}", View(pending, resolved));
        }

        var outcomes = new List<AdjustmentOutcome>();
        var lineById = resolved.ToDictionary(x => x.Id);

        foreach (var draft in drafts)
        {
            var adjustmentNumber = (await numbering.Allocate(
                new DocumentNumberRequest("Inventory", "stock_adjustment", body.LegalEntityId),
                cancellationToken)).Value;
            var outcome = await AdjustmentPoster.PostAsync(
                database,
                draft.Instruction,
                tenantId,
                actorUserId,
                correlationId,
                adjustmentNumber,
                now,
                entity.BaseCurrency,
                null,
                null,
                null,
                cancellationToken);
            outcomes.Add(outcome);
            var line = lineById[draft.LineId];
            lineById[draft.LineId] = line with { AdjustmentId = outcome.Header.Id };
        }

        var postedCount = new CycleCount
        {
            Id = countId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            Number = number,
            WarehouseId = body.WarehouseId,
            StorageLocationId = storageLocationId,
            Status = AdjustmentStatuses.Posted,
            ApprovalInstanceId = null,
            CountedAt = (body.CountedAt ?? now).ToUniversalTime(),
            CreatedAt = now,
            PostedAt = now,
            Version = 1,
            ActorUserId = actorUserId,
            IdempotencyKey = idempotencyKey,
            CorrelationId = correlationId
        };
        var finalLines = resolved
            .Select(line => lineById[line.Id])
            .ToList();

        database.CycleCounts.Add(postedCount);
        database.CycleCountLines.AddRange(finalLines);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        foreach (var outcome in outcomes)
        {
            if (outcome.Header.ValueDelta == 0)
            {
                await InventoryAccounting.MarkPostedAsync(database, outcome.Posting, outcome.Outbox, cancellationToken);
            }
            else if (string.Equals(outcome.Line.Ownership, StockOwnership.Owned, StringComparison.Ordinal))
            {
                await AdjustmentAccounting.PostAsync(accounting, database, entity, outcome, cancellationToken);
            }
        }

        await auditTrail.Append(
            new AuditEntry("posted", "CycleCount", countId, body.LegalEntityId, null, new { number, lines = finalLines.Count }),
            cancellationToken);

        return Results.Created($"/api/v1/cycle-counts/{countId}", View(postedCount, finalLines));
    }

    internal static async Task<IResult> Post(
        Guid cycleCountId,
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        IDocumentNumbering numbering,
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

        var initial = await database.CycleCounts
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == cycleCountId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No cycle count matches the identifier.");

        await scopeAuthorizer.Demand(InventoryPermissions.AdjustApprove, initial.LegalEntityId, cancellationToken);

        var existing = await InventoryPostingKeys.FindAsync(database, tenantId, PostKind, idempotencyKey, cancellationToken);

        if (existing is not null)
        {
            if (existing.PostingId != cycleCountId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_IDEMPOTENCY_KEY_REUSED,
                    "The idempotency key is already bound to another cycle count posting.",
                    new Dictionary<string, string> { ["idempotencyKey"] = idempotencyKey });
            }

            await RetryAccountingAsync(database, legalEntities, accounting, tenantId, cycleCountId, cancellationToken);
            http.SetVersionHeader(initial.Version);
            return Results.Ok(await ViewAsync(database, tenantId, cycleCountId, cancellationToken));
        }

        if (string.Equals(initial.Status, AdjustmentStatuses.Posted, StringComparison.Ordinal))
        {
            await RetryAccountingAsync(database, legalEntities, accounting, tenantId, cycleCountId, cancellationToken);
            http.SetVersionHeader(initial.Version);
            return Results.Ok(await ViewAsync(database, tenantId, cycleCountId, cancellationToken));
        }

        if (!string.Equals(initial.Status, AdjustmentStatuses.PendingApproval, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED,
                $"The cycle count is {initial.Status} and cannot be posted.",
                new Dictionary<string, string> { ["status"] = initial.Status });
        }

        var version = http.Request.RequireVersion(initial.Version);

        if (initial.ApprovalInstanceId is not { } approvalInstanceId || approvalInstanceId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED,
                "The cycle count has no approval instance.",
                new Dictionary<string, string> { ["approvalInstanceId"] = "Required." });
        }

        var approval = await approvalWorkflow.Get(approvalInstanceId, cancellationToken);

        if (string.Equals(approval.Status, "pending", StringComparison.Ordinal))
        {
            approval = await approvalWorkflow.Approve(approvalInstanceId, null, cancellationToken);
        }

        if (string.Equals(approval.Status, "pending", StringComparison.Ordinal))
        {
            http.SetVersionHeader(initial.Version);
            return Results.Ok(await ViewAsync(database, tenantId, cycleCountId, cancellationToken));
        }

        if (string.Equals(approval.Status, "rejected", StringComparison.Ordinal))
        {
            await MarkRejectedAsync(database, tenantId, cycleCountId, cancellationToken);
            throw new Rejection(
                RejectionCodes.INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED,
                "The cycle count approval was rejected.",
                new Dictionary<string, string> { ["approvalInstanceId"] = approvalInstanceId.ToString() });
        }

        if (!string.Equals(approval.Status, "approved", StringComparison.Ordinal)
            || approval.DecidedByUserId is not { } decidingUserId
            || decidingUserId == approval.RequestedByUserId
            || decidingUserId == initial.ActorUserId)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_SELF_APPROVAL_FORBIDDEN,
                "The approval must be decided by a user other than the requestor.");
        }

        var entity = await legalEntities.Get(initial.LegalEntityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var count = await database.CycleCounts
            .FromSqlInterpolated(
                $"""
                SELECT * FROM inventory.cycle_counts
                WHERE tenant_id = {tenantId} AND id = {cycleCountId}
                FOR UPDATE
                """)
            .AsTracking()
            .SingleAsync(cancellationToken);

        if (!string.Equals(count.Status, AdjustmentStatuses.PendingApproval, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(cancellationToken);

            if (string.Equals(count.Status, AdjustmentStatuses.Posted, StringComparison.Ordinal))
            {
                await RetryAccountingAsync(database, legalEntities, accounting, tenantId, cycleCountId, cancellationToken);
                http.SetVersionHeader(count.Version);
                return Results.Ok(await ViewAsync(database, tenantId, cycleCountId, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED,
                $"The cycle count is {count.Status} and cannot be posted.",
                new Dictionary<string, string> { ["status"] = count.Status });
        }

        if (count.Version != version)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {count.Version}.",
                new Dictionary<string, string> { ["version"] = count.Version.ToString() });
        }

        var postingKey = new PostingKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Kind = PostKind,
            IdempotencyKey = idempotencyKey,
            PostingId = cycleCountId,
            CreatedAt = now
        };

        if (!await InventoryPostingKeys.TryReserveAsync(database, postingKey, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            await RetryAccountingAsync(database, legalEntities, accounting, tenantId, cycleCountId, cancellationToken);
            http.SetVersionHeader(count.Version);
            return Results.Ok(await ViewAsync(database, tenantId, cycleCountId, cancellationToken));
        }

        var lines = await database.CycleCountLines
            .Where(x => x.TenantId == tenantId && x.CycleCountId == cycleCountId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var outcomes = new List<AdjustmentOutcome>();
        var orderedLines = lines
            .OrderBy(x => x.ItemId)
            .ThenBy(x => x.LotId?.ToString("N") ?? "", StringComparer.Ordinal)
            .ThenBy(x => x.SerialId?.ToString("N") ?? "", StringComparer.Ordinal)
            .ThenBy(x => x.StockStatus, StringComparer.Ordinal)
            .ThenBy(x => x.Ownership, StringComparer.Ordinal)
            .ThenBy(x => x.OwnerPartyId?.ToString("N") ?? "", StringComparer.Ordinal)
            .ThenBy(x => x.Id)
            .ToList();

        foreach (var line in orderedLines)
        {
            var key = new StockKey(
                line.ItemId,
                count.WarehouseId,
                count.StorageLocationId,
                line.LotId,
                line.SerialId,
                line.StockStatus,
                line.Ownership,
                line.OwnerPartyId);
            var current = await EnsureReconciledAsync(database, tenantId, count.LegalEntityId, key, cancellationToken);

            if (current != line.ProjectedQuantity)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LEDGER_PROJECTION_MISMATCH,
                    "The projected quantity changed since the count was recorded.",
                    new Dictionary<string, string>
                    {
                        ["itemId"] = line.ItemId.ToString(),
                        ["recorded"] = line.ProjectedQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["current"] = current.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            if (line.DifferenceQuantity == 0)
            {
                continue;
            }

            var adjustmentId = Guid.NewGuid();
            var adjustmentNumber = (await numbering.Allocate(
                new DocumentNumberRequest("Inventory", "stock_adjustment", count.LegalEntityId),
                cancellationToken)).Value;
            var instruction = new AdjustmentInstruction(
                adjustmentId,
                Guid.NewGuid(),
                count.LegalEntityId,
                line.ItemId,
                count.WarehouseId,
                count.StorageLocationId,
                line.LotId,
                line.SerialId,
                line.StockStatus,
                line.DifferenceQuantity,
                line.Uom,
                "cycle_count",
                null,
                null,
                $"cycle:{cycleCountId:N}:{line.Id:N}",
                line.Ownership,
                line.OwnerPartyId);
            var outcome = await AdjustmentPoster.PostAsync(
                database,
                instruction,
                tenantId,
                actorUserId,
                correlationId,
                adjustmentNumber,
                now,
                entity.BaseCurrency,
                null,
                null,
                count.ApprovalInstanceId,
                cancellationToken);

            outcomes.Add(outcome);
            database.Entry(line).CurrentValues.SetValues(line with { AdjustmentId = outcome.Header.Id });
        }

        var updated = count with
        {
            Status = AdjustmentStatuses.Posted,
            PostedAt = now,
            Version = version + 1
        };

        database.Entry(count).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        foreach (var outcome in outcomes)
        {
            if (outcome.Header.ValueDelta == 0)
            {
                await InventoryAccounting.MarkPostedAsync(database, outcome.Posting, outcome.Outbox, cancellationToken);
            }
            else if (string.Equals(outcome.Line.Ownership, StockOwnership.Owned, StringComparison.Ordinal))
            {
                await AdjustmentAccounting.PostAsync(accounting, database, entity, outcome, cancellationToken);
            }
        }

        await auditTrail.Append(
            new AuditEntry(
                "posted",
                "CycleCount",
                cycleCountId,
                count.LegalEntityId,
                initial,
                updated),
            cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(await ViewAsync(database, tenantId, cycleCountId, cancellationToken));
    }

    internal static async Task<IResult> List(
        InventoryDbContext database,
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

        var query = database.CycleCounts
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

        var countIds = rows.Select(x => x.Id).ToList();
        var allLines = await database.CycleCountLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && countIds.Contains(x.CycleCountId))
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var linesByCount = allLines
            .GroupBy(x => x.CycleCountId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<CycleCountLine>)g.ToList());

        return Results.Ok(new PageView<CycleCountView>(
            rows.Select(count => View(count, linesByCount.GetValueOrDefault(count.Id) ?? [])).ToList(),
            page));
    }

    private static async Task MarkRejectedAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid cycleCountId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var locked = await database.CycleCounts
            .FromSqlInterpolated(
                $"""
                SELECT * FROM inventory.cycle_counts
                WHERE tenant_id = {tenantId} AND id = {cycleCountId}
                FOR UPDATE
                """)
            .AsTracking()
            .SingleOrDefaultAsync(cancellationToken);

        if (locked is not null && string.Equals(locked.Status, AdjustmentStatuses.PendingApproval, StringComparison.Ordinal))
        {
            database.Entry(locked).CurrentValues.SetValues(locked with
            {
                Status = AdjustmentStatuses.Rejected,
                Version = locked.Version + 1
            });
            await database.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task<decimal> EnsureReconciledAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        StockKey key,
        CancellationToken cancellationToken)
    {
        var balance = await InventoryBalances.LockExistingOneAsync(
            database,
            tenantId,
            legalEntityId,
            key,
            cancellationToken);

        var ledgerQuantity = await database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.ItemId == key.ItemId
                && x.WarehouseId == key.WarehouseId
                && x.StorageLocationId == key.StorageLocationId
                && x.StockStatus == key.StockStatus
                && x.Ownership == key.Ownership
                && x.OwnerPartyId == key.OwnerPartyId
                && x.LotId == key.LotId
                && x.SerialId == key.SerialId)
            .Select(x => (decimal?)x.Quantity)
            .SumAsync(cancellationToken) ?? 0;

        var ledgerValue = await database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.ItemId == key.ItemId
                && x.WarehouseId == key.WarehouseId
                && x.StorageLocationId == key.StorageLocationId
                && x.StockStatus == key.StockStatus
                && x.Ownership == key.Ownership
                && x.OwnerPartyId == key.OwnerPartyId
                && x.LotId == key.LotId
                && x.SerialId == key.SerialId)
            .Select(x => (decimal?)x.Value)
            .SumAsync(cancellationToken) ?? 0;

        if (balance is null)
        {
            if (ledgerQuantity != 0 || ledgerValue != 0)
            {
                throw Mismatch(key, ledgerQuantity, 0);
            }

            return 0;
        }

        if (Amounts.RoundQuantity(ledgerQuantity) != balance.Quantity || Valuation.RoundValue(ledgerValue) != balance.Value)
        {
            throw Mismatch(key, ledgerQuantity, balance.Quantity);
        }

        return balance.Quantity;
    }

    private static Rejection Mismatch(StockKey key, decimal ledgerQuantity, decimal projectedQuantity) => new(
        RejectionCodes.INVENTORY_LEDGER_PROJECTION_MISMATCH,
        "The balance projection does not match the stock ledger.",
        new Dictionary<string, string>
        {
            ["itemId"] = key.ItemId.ToString(),
            ["warehouseId"] = key.WarehouseId.ToString(),
            ["ledgerQuantity"] = ledgerQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
            ["projectedQuantity"] = projectedQuantity.ToString("0.000000", CultureInfo.InvariantCulture)
        });

    private static async Task RetryAccountingAsync(
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        IAccountingPosting accounting,
        Guid tenantId,
        Guid cycleCountId,
        CancellationToken cancellationToken)
    {
        var adjustmentIds = await database.CycleCountLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CycleCountId == cycleCountId && x.AdjustmentId != null)
            .OrderBy(x => x.Id)
            .Select(x => x.AdjustmentId!.Value)
            .ToListAsync(cancellationToken);

        foreach (var adjustmentId in adjustmentIds)
        {
            await AdjustmentAccounting.RetryAsync(
                database,
                legalEntities,
                accounting,
                tenantId,
                adjustmentId,
                cancellationToken);
        }
    }

    private static async Task<CycleCountView> ViewAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid cycleCountId,
        CancellationToken cancellationToken)
    {
        var count = await database.CycleCounts
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == cycleCountId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No cycle count matches the identifier.");

        var lines = await database.CycleCountLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CycleCountId == cycleCountId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

        return View(count, lines);
    }

    private static CycleCountView View(CycleCount count, IReadOnlyList<CycleCountLine> lines) => new(
        count.Id,
        count.Number,
        count.LegalEntityId,
        count.WarehouseId,
        count.StorageLocationId,
        string.Equals(count.Status, "counted", StringComparison.Ordinal) ? AdjustmentStatuses.PendingApproval : count.Status,
        count.ApprovalInstanceId,
        count.CountedAt,
        lines.Select(line => new CycleCountLineView(
            line.ItemId,
            line.LotId,
            line.SerialId,
            line.StockStatus,
            Format.Quantity(line.ProjectedQuantity, line.Uom),
            Format.Quantity(line.CountedQuantity, line.Uom),
            Format.Quantity(line.DifferenceQuantity, line.Uom),
            line.AdjustmentId,
            line.Ownership,
            line.OwnerPartyId)).ToList(),
        count.Version);

    private sealed record PendingAdjustmentDraft(
        Guid LineId,
        AdjustmentInstruction Instruction,
        AdjustmentPreview Preview);
}
