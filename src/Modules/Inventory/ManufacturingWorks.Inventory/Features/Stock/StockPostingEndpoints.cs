using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class StockPostingEndpoints
{
    private static readonly HashSet<string> AccountingStatuses = new(StringComparer.Ordinal)
    {
        InventoryAccounting.Pending,
        InventoryAccounting.Posted,
        InventoryAccounting.Failed,
        InventoryAccounting.NotRequired,
        "not_applicable"
    };

    internal static async Task<IResult> List(
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        string? sourceModule,
        string? sourceType,
        Guid? sourceId,
        string? accountingStatus,
        string? documentNumber,
        CancellationToken cancellationToken)
    {
        if (legalEntityId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STOCK_KEY_INCOMPLETE,
                "legalEntityId is required for a stock posting query.",
                "legalEntityId",
                "Required.");
        }

        var session = principal.Session();
        await InventoryScope.DemandAsync(
            scopeAuthorizer,
            session,
            InventoryPermissions.StockRead,
            legalEntityId,
            cancellationToken);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = InventoryRequest.LedgerCursorValue(request);

        var query = database.StockPostings
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId.Value);

        if (!string.IsNullOrWhiteSpace(sourceModule))
        {
            var module = sourceModule.Trim();
            query = query.Where(x => x.SourceModule == module);
        }

        if (!string.IsNullOrWhiteSpace(sourceType))
        {
            var type = sourceType.Trim();
            query = query.Where(x => x.SourceType == type);
        }

        if (sourceId is { } id)
        {
            query = query.Where(x => x.SourceId == id);
        }

        if (!string.IsNullOrWhiteSpace(accountingStatus))
        {
            var status = accountingStatus.Trim().ToLowerInvariant();
            if (!AccountingStatuses.Contains(status))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Unknown accounting status.",
                    "accountingStatus",
                    "pending, posted, failed, not_required, or not_applicable.");
            }

            query = query.Where(x => x.AccountingStatus == status);
        }

        if (!string.IsNullOrWhiteSpace(documentNumber))
        {
            var number = documentNumber.Trim();
            query = query.Where(x => x.DocumentNumber == number);
        }

        if (cursor is { } after)
        {
            query = query.Where(x =>
                x.PostedAt < after.PostedAt
                || (x.PostedAt == after.PostedAt && x.Id < after.Id));
        }

        var projected = query
            .OrderByDescending(x => x.PostedAt)
            .ThenByDescending(x => x.Id)
            .Select(x => new StockPostingAccountingStatus(
                x.Id,
                x.LegalEntityId,
                x.DocumentNumber,
                x.SourceModule,
                x.SourceType,
                x.SourceId,
                x.AccountingStatus,
                x.JournalEntryId,
                x.JournalEntryNumber,
                x.AccountingCode,
                x.PostedAt,
                x.VarianceValue,
                x.VarianceAccountingEventType,
                x.VarianceAccountingStatus,
                x.VarianceJournalEntryId,
                x.VarianceJournalEntryNumber,
                x.VarianceAccountingCode));

        var (rows, hasMore) = await Paging.PageAsync(projected, limit, cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0
                ? InventoryRequest.EncodeLedgerCursor(rows[^1].PostedAt, rows[^1].PostingId)
                : null,
            hasMore);

        return Results.Ok(new PageView<StockPostingAccountingStatus>(rows, page));
    }

    internal static async Task<IResult> Get(
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        Guid postingId,
        CancellationToken cancellationToken)
    {
        var tenantId = principal.Session().RequiredTenantId;
        var posting = await database.StockPostings
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == postingId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No stock posting matches the identifier.");

        await scopeAuthorizer.Demand(InventoryPermissions.StockRead, posting.LegalEntityId, cancellationToken);
        return Results.Ok(StockPostingStatusReader.View(posting));
    }

    internal static async Task<IResult> Retry(
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAccountingPosting accounting,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid postingId,
        CancellationToken cancellationToken)
    {
        _ = request.IdempotencyKey();
        var tenantId = principal.Session().RequiredTenantId;
        var posting = await database.StockPostings
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == postingId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No stock posting matches the identifier.");

        await scopeAuthorizer.Demand(InventoryPermissions.StockPost, posting.LegalEntityId, cancellationToken);

        if (posting.AccountingStatus is InventoryAccounting.Pending or InventoryAccounting.Failed)
        {
            await AccountingRetryService.RetryAsync(
                database,
                accounting,
                legalEntities,
                tenantId,
                postingId,
                cancellationToken);
        }

        var updated = await database.StockPostings
            .AsNoTracking()
            .FirstAsync(x => x.TenantId == tenantId && x.Id == postingId, cancellationToken);

        return Results.Ok(StockPostingStatusReader.View(updated));
    }
}
