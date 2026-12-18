using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class FiscalPeriodsEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = AccountingRequest.PeriodCursorValue(request);

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

        var query = database.FiscalPeriods
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (from is { } start)
        {
            query = query.Where(x => x.Year > start.Year || (x.Year == start.Year && x.Month >= start.Month));
        }

        if (to is { } end)
        {
            query = query.Where(x => x.Year < end.Year || (x.Year == end.Year && x.Month <= end.Month));
        }

        if (cursor is { } after)
        {
            query = query.Where(x =>
                x.Year > after.Year
                || (x.Year == after.Year && x.Month > after.Month)
                || (x.Year == after.Year && x.Month == after.Month && x.Id > after.Id));
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Id),
        limit,
        cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0
                ? AccountingRequest.EncodePeriodCursor(rows[^1].Year, rows[^1].Month, rows[^1].Id)
                : null,
            hasMore);

        return Results.Ok(new PageView<FiscalPeriodView>(rows.Select(View).ToList(), page));
    }

}
