using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal sealed record SetStandardCostRequest(MoneyPayload? UnitCost);

internal static class StandardCostEndpoints
{
    internal static async Task<IResult> List(
        InventoryDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        CancellationToken cancellationToken)
    {
        if (legalEntityId is not { } entityId || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STOCK_KEY_INCOMPLETE,
                "legalEntityId is required for standard cost queries.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(InventoryPermissions.StockRead, entityId, cancellationToken);
        var entity = await legalEntities.Get(entityId, cancellationToken);
        var tenantId = principal.Session().RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.StandardCosts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entityId);

        if (itemId is { } requestedItem && requestedItem != Guid.Empty)
        {
            query = query.Where(x => x.ItemId == requestedItem);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.ItemId > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.ItemId),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].ItemId) : null,
            hasMore);

        if (rows.Count == 0)
        {
            return Results.Ok(new PageView<InventoryStandardCostView>([], page));
        }

        var snapshots = (await items.GetMany(
                tenantId,
                rows.Select(x => x.ItemId).Distinct().ToArray(),
                cancellationToken))
            .ToDictionary(x => x.ItemId);
        var pendingItems = (await database.StockPostings
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.LegalEntityId == entityId
                    && x.Kind == InventoryAccounting.StandardCostRevaluationKind
                    && x.SourceId != Guid.Empty
                    && (x.AccountingStatus == InventoryAccounting.Pending || x.AccountingStatus == InventoryAccounting.Failed))
                .Select(x => x.SourceId)
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToHashSet();

        return Results.Ok(new PageView<InventoryStandardCostView>(
            rows.Select(row => View(row, snapshots.GetValueOrDefault(row.ItemId), entity.BaseCurrency, pendingItems.Contains(row.ItemId))).ToList(),
            page));
    }

    internal static async Task<IResult> Set(
        Guid itemId,
        Guid? legalEntityId,
        SetStandardCostRequest? body,
        InventoryDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        IAccountingPosting accounting,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        if (legalEntityId is not { } entityId || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STOCK_KEY_INCOMPLETE,
                "legalEntityId is required for standard costs.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        if (itemId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "itemId is required for standard costs.",
                new Dictionary<string, string> { ["itemId"] = "Required." });
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        await scopeAuthorizer.Demand(InventoryPermissions.AdjustManage, entityId, cancellationToken);
        var entity = await legalEntities.Get(entityId, cancellationToken);
        InventoryFormat.EnsureActive(entity);
        var item = await items.Get(tenantId, itemId, cancellationToken);
        var companySettings = await items.GetCompanySettings(tenantId, itemId, entityId, cancellationToken);
        InventoryItems.EnsureStockManaged(item, companySettings);

        var unitCost = ParseUnitCost(body, entity.BaseCurrency);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var existing = await database.StandardCosts
            .FromSqlInterpolated(
                $"""
                SELECT * FROM inventory.standard_costs
                WHERE tenant_id = {tenantId}
                  AND legal_entity_id = {entityId}
                  AND item_id = {itemId}
                FOR UPDATE
                """)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);

        if (existing is not null)
        {
            http.Request.RequireVersion(existing.Version);

            if (existing.UnitCost == unitCost)
            {
                await transaction.CommitAsync(cancellationToken);
                return Ok(http, existing, item, entity.BaseCurrency, await RevaluationPendingAsync(
                    database,
                    tenantId,
                    entityId,
                    itemId,
                    cancellationToken));
            }
        }

        var valuationMethod = await InventorySettingLookup.ValuationMethodAsync(
            database,
            tenantId,
            entityId,
            cancellationToken);
        var revalue = existing is not null
            && InventoryValuationMethods.IsStandardCost(valuationMethod)
            && existing.UnitCost != unitCost;
        var updated = existing is null
            ? new StandardCost
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = entityId,
                ItemId = itemId,
                UnitCost = unitCost,
                Version = 1,
                UpdatedByUserId = session.UserId,
                CreatedAt = now,
                UpdatedAt = now,
            }
            : existing with
            {
                UnitCost = unitCost,
                Version = existing.Version + 1,
                UpdatedByUserId = session.UserId,
                UpdatedAt = now,
            };

        if (existing is null)
        {
            database.StandardCosts.Add(updated);
        }
        else
        {
            database.Entry(existing).CurrentValues.SetValues(updated);
        }

        StockPosting? posting = null;
        var ownedDelta = 0m;

        if (revalue)
        {
            (ownedDelta, posting) = await RevalueAsync(
                database,
                tenantId,
                entity,
                item,
                updated,
                session.UserId,
                correlationId,
                now,
                cancellationToken);
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The standard cost was updated by another request.",
                new Dictionary<string, string>
                {
                    ["itemId"] = itemId.ToString(),
                    ["version"] = (existing?.Version ?? 0).ToString(CultureInfo.InvariantCulture),
                });
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The standard cost was updated by another request.",
                new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "updated",
                "StandardCost",
                updated.Id,
                entityId,
                existing is null
                    ? null
                    : new { existing.UnitCost, existing.Version },
                new
                {
                    updated.UnitCost,
                    updated.Version,
                    revaluationDelta = ownedDelta,
                    revaluationPostingId = posting?.Id,
                }),
            cancellationToken);

        if (posting is not null && ownedDelta != 0m)
        {
            try
            {
                await InventoryAccounting.PostAsync(
                    accounting,
                    database,
                    entity,
                    posting,
                    posting.AccountingEventType,
                    InventoryAccounting.StockPostingDocumentType,
                    posting.Id,
                    InventoryAccounting.StockPostingKey(posting.Id),
                    InventoryAccounting.PostingAmountCode,
                    posting.TotalValue,
                    null,
                    cancellationToken);
            }
            catch (Rejection rejection) when (rejection.Code == RejectionCodes.INVENTORY_ACCOUNTING_PENDING)
            {
            }
        }

        var pending = await RevaluationPendingAsync(database, tenantId, entityId, itemId, cancellationToken);
        return Ok(http, updated, item, entity.BaseCurrency, pending);
    }

    private static async Task<(decimal OwnedDelta, StockPosting? Posting)> RevalueAsync(
        InventoryDbContext database,
        Guid tenantId,
        LegalEntitySnapshot entity,
        ItemSnapshot item,
        StandardCost updated,
        Guid actorUserId,
        string correlationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var balances = await database.StockBalances
            .FromSqlInterpolated(
                $"""
                SELECT * FROM inventory.stock_balances
                WHERE tenant_id = {tenantId}
                  AND legal_entity_id = {entity.LegalEntityId}
                  AND item_id = {updated.ItemId}
                ORDER BY id
                FOR UPDATE
                """)
            .AsTracking()
            .ToListAsync(cancellationToken);

        var deltas = new Dictionary<(string Ownership, Guid? OwnerPartyId), decimal>();
        var revaluationEntries = new List<(StockBalance Balance, decimal Delta)>();

        foreach (var balance in balances)
        {
            if (!InventoryValuationMethods.IsValuedStockStatus(balance.StockStatus))
            {
                continue;
            }

            var value = Valuation.RoundValue(balance.Quantity * updated.UnitCost);
            var delta = Valuation.RoundValue(value - balance.Value);

            if (delta != 0m || balance.AverageCost != (balance.Quantity == 0 ? 0 : updated.UnitCost))
            {
                database.Entry(balance).CurrentValues.SetValues(balance with
                {
                    Value = value,
                    AverageCost = balance.Quantity == 0 ? 0 : updated.UnitCost,
                    Version = balance.Version + 1,
                });
            }

            deltas[(balance.Ownership, balance.OwnerPartyId)] =
                deltas.GetValueOrDefault((balance.Ownership, balance.OwnerPartyId)) + delta;

            if (delta != 0m)
            {
                revaluationEntries.Add((balance, delta));
            }
        }

        var valuations = await database.StockValuations
            .FromSqlInterpolated(
                $"""
                SELECT * FROM inventory.stock_valuations
                WHERE tenant_id = {tenantId}
                  AND legal_entity_id = {entity.LegalEntityId}
                  AND item_id = {updated.ItemId}
                ORDER BY id
                FOR UPDATE
                """)
            .AsTracking()
            .ToListAsync(cancellationToken);

        var ownedDelta = 0m;

        foreach (var valuation in valuations)
        {
            var key = (valuation.Ownership, valuation.OwnerPartyId);
            var delta = deltas.TryGetValue(key, out var balanceDelta)
                ? Valuation.RoundValue(balanceDelta)
                : Valuation.RoundValue(
                    (valuation.Quantity == 0 ? 0 : Valuation.RoundValue(valuation.Quantity * updated.UnitCost))
                    - valuation.Value);
            var valueAfter = Valuation.RoundValue(valuation.Value + delta);
            var updatedValuation = valuation with
            {
                Value = valueAfter,
                AverageCost = valuation.Quantity == 0 ? 0 : updated.UnitCost,
                Version = valuation.Version + 1,
                UpdatedAt = now,
            };

            database.Entry(valuation).CurrentValues.SetValues(updatedValuation);
            InventoryValuations.EnqueueChanged(
                database,
                tenantId,
                valuation,
                updatedValuation,
                $"standard-cost:{updated.Id:N}:v{updated.Version}",
                now,
                correlationId);

            if (string.Equals(valuation.Ownership, StockOwnership.Owned, StringComparison.Ordinal))
            {
                ownedDelta = Valuation.RoundValue(ownedDelta + delta);
            }
        }

        decimal totalOwnedDelta = ownedDelta;

        if (revaluationEntries.Count == 0 && totalOwnedDelta == 0m)
        {
            return (0m, null);
        }

        var postingId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var documentNumber = RevaluationNumber(item.Code, updated.Version);
        var accountingRequired = totalOwnedDelta != 0m;
        var posting = new StockPosting
        {
            Id = postingId,
            TenantId = tenantId,
            LegalEntityId = entity.LegalEntityId,
            Kind = InventoryAccounting.StandardCostRevaluationKind,
            DocumentNumber = documentNumber,
            SourceModule = "Inventory",
            SourceType = "standard_cost_revaluation",
            SourceId = updated.ItemId,
            TotalValue = Math.Abs(totalOwnedDelta),
            Currency = entity.BaseCurrency,
            PostedAt = now,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
            IdempotencyKey = $"standard-cost:{updated.Id:N}:v{updated.Version}",
            AccountingEventType = accountingRequired
                ? InventoryAccounting.StandardCostRevaluationEventType(totalOwnedDelta)
                : InventoryAccounting.NotRequired,
            AccountingStatus = accountingRequired
                ? InventoryAccounting.Pending
                : InventoryAccounting.NotRequired,
            VarianceValue = 0m,
            VarianceAccountingStatus = InventoryAccounting.NotRequired,
        };
        database.StockPostings.Add(posting);

        foreach (var (balance, delta) in revaluationEntries)
        {
            database.StockLedgerEntries.Add(new StockLedgerEntry
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = entity.LegalEntityId,
                PostingId = postingId,
                ItemId = balance.ItemId,
                WarehouseId = balance.WarehouseId,
                StorageLocationId = balance.StorageLocationId,
                LotId = balance.LotId,
                SerialId = balance.SerialId,
                StockStatus = balance.StockStatus,
                Ownership = balance.Ownership,
                OwnerPartyId = balance.OwnerPartyId,
                Quantity = 0m,
                UnitCost = updated.UnitCost,
                Value = delta,
                Currency = entity.BaseCurrency,
                SourceModule = "Inventory",
                SourceType = "standard_cost_revaluation",
                SourceId = updated.ItemId,
                DocumentNumber = documentNumber,
                ActorUserId = actorUserId,
                EventId = eventId,
                CorrelationId = correlationId,
                PostedAt = now,
            });
        }

        return (totalOwnedDelta, posting);
    }

    private static decimal ParseUnitCost(SetStandardCostRequest? body, string baseCurrency)
    {
        if (body?.UnitCost is null
            || !decimal.TryParse(
                body.UnitCost.Amount,
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out var raw)
            || raw < 0m)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A non-negative unitCost amount is required.",
                new Dictionary<string, string> { ["unitCost"] = "A non-negative decimal amount is required." });
        }

        if (!string.IsNullOrWhiteSpace(body.UnitCost.Currency)
            && !string.Equals(body.UnitCost.Currency.Trim(), baseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Standard costs are expressed in the legal entity base currency.",
                new Dictionary<string, string> { ["unitCost.currency"] = baseCurrency });
        }

        var unitCost = Valuation.RoundValue(raw);

        if (unitCost > 99_999_999_999_999.9999m)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "unitCost exceeds the supported precision.",
                new Dictionary<string, string> { ["unitCost"] = "Too large." });
        }

        return unitCost;
    }

    private static IResult Ok(
        HttpContext http,
        StandardCost cost,
        ItemSnapshot item,
        string currency,
        bool revaluationPending)
    {
        http.SetVersionHeader(cost.Version);
        return Results.Ok(View(cost, item, currency, revaluationPending));
    }

    private static InventoryStandardCostView View(
        StandardCost cost,
        ItemSnapshot? item,
        string currency,
        bool revaluationPending) =>
        new(
            cost.Id,
            cost.LegalEntityId,
            cost.ItemId,
            item?.Code ?? "",
            item?.Name ?? "",
            item?.BaseUom ?? "",
            Format.Money(cost.UnitCost, currency),
            cost.Version,
            cost.UpdatedAt,
            revaluationPending);

    private static Task<bool> RevaluationPendingAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid itemId,
        CancellationToken cancellationToken) =>
        database.StockPostings
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && x.Kind == InventoryAccounting.StandardCostRevaluationKind
                    && x.SourceId == itemId
                    && (x.AccountingStatus == InventoryAccounting.Pending || x.AccountingStatus == InventoryAccounting.Failed),
                cancellationToken);

    private static string RevaluationNumber(string itemCode, int version)
    {
        var code = string.IsNullOrWhiteSpace(itemCode) ? "ITEM" : itemCode.Trim();
        var room = 64 - "STD--v".Length - version.ToString(CultureInfo.InvariantCulture).Length;
        var trimmed = code.Length > room ? code[..room] : code;
        return $"STD-{trimmed}-v{version}";
    }
}
