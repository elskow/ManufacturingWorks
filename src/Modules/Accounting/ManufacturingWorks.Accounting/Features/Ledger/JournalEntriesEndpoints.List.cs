using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class JournalEntriesEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IUserDirectory users,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? fiscalPeriodId,
        string? status,
        Guid? sourceDocumentId,
        Guid? sourceDeliveryId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = AccountingRequest.JournalCursorValue(request);

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

        var query = database.JournalEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (fiscalPeriodId is { } period)
        {
            query = query.Where(x => x.FiscalPeriodId == period);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!JournalStatuses.All.Contains(status))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status is not a journal status.",
                    new Dictionary<string, string> { ["status"] = "draft or posted." });
            }

            query = query.Where(x => x.Status == status);
        }

        if (sourceDocumentId is { } source)
        {
            query = query.Where(x => x.SourceId == source);
        }

        if (sourceDeliveryId is { } delivery)
        {
            query = query.Where(x => x.SourceDeliveryId == delivery);
        }

        if (cursor is { } after)
        {
            query = query.Where(x =>
                x.CreatedAt > after.CreatedAt
                || (x.CreatedAt == after.CreatedAt && x.Id > after.Id));
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id),
        limit,
        cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0
                ? AccountingRequest.EncodeJournalCursor(rows[^1].CreatedAt, rows[^1].Id)
                : null,
            hasMore);

        var views = await JournalEntryViews.BuildManyAsync(database, users, rows, cancellationToken);

        return Results.Ok(new PageView<JournalEntryView>(views, page));
    }

}
