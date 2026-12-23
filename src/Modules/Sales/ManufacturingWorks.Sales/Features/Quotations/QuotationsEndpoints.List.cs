using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static partial class QuotationsEndpoints
{
    internal static async Task<IResult> List(
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? customerId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is { } entityId)
        {
            await scopeAuthorizer.Demand(SalesPermissions.Read, entityId, cancellationToken);
        }
        else
        {
            session.Demand(SalesPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.Quotations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }
        else
        {
            var candidateEntityIds = await query
                .Select(x => x.LegalEntityId)
                .Distinct()
                .ToListAsync(cancellationToken);
            var allowedEntityIds = await scopeAuthorizer.AllowedLegalEntityIds(
                SalesPermissions.Read,
                candidateEntityIds,
                cancellationToken);
            query = query.Where(x => allowedEntityIds.Contains(x.LegalEntityId));
        }

        if (customerId is { } customer)
        {
            query = query.Where(x => x.CustomerId == customer);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(x => x.Status == status.Trim());

            if (status.Trim() is not (QuotationStatuses.Draft or QuotationStatuses.Confirmed or QuotationStatuses.Accepted or QuotationStatuses.Rejected))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status is not a quotation status.",
                    new Dictionary<string, string> { ["status"] = "draft, confirmed, accepted, or rejected." });
            }
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var revisionIds = rows.Select(x => x.CurrentRevisionId).Distinct().ToList();
        var revisions = revisionIds.Count == 0
            ? []
            : await database.QuotationRevisions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && revisionIds.Contains(x.Id))
                .ToListAsync(cancellationToken);
        var lineRows = revisionIds.Count == 0
            ? []
            : await database.QuotationRevisionLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && revisionIds.Contains(x.RevisionId))
                .ToListAsync(cancellationToken);
        var byRevision = revisions.ToDictionary(x => x.Id);
        var linesByRevision = lineRows.GroupBy(x => x.RevisionId).ToDictionary(x => x.Key, x => x.ToList());
        var views = rows
            .Select(row =>
            {
                if (!byRevision.TryGetValue(row.CurrentRevisionId, out var revision))
                {
                    throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation revision matches the identifier.");
                }

                return QuotationQueries.View(row, revision, linesByRevision.GetValueOrDefault(revision.Id, []));
            })
            .ToList();

        return Results.Ok(new PageView<QuotationView>(
            views,
            new PageMetaView(
                hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
                hasMore)));
    }
}
