using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static partial class InspectionPlanEndpoints
{
    internal static async Task<IResult> List(
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        string? sourceType,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        if (legalEntityId is { } scopedLegalEntity)
        {
            await scopeAuthorizer.Demand(QualityPermissions.Read, scopedLegalEntity, cancellationToken);
        }
        else
        {
            session.Demand(QualityPermissions.Read);
        }
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.InspectionPlans
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }
        else
        {
            var candidateIds = await query.Select(x => x.LegalEntityId).Distinct().ToListAsync(cancellationToken);
            var allowedIds = (await scopeAuthorizer.AllowedLegalEntityIds(
                QualityPermissions.Read,
                candidateIds,
                cancellationToken)).ToHashSet();
            query = query.Where(x => allowedIds.Contains(x.LegalEntityId));
        }

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        if (!string.IsNullOrWhiteSpace(sourceType))
        {
            var normalized = QualitySourceTypes.EnsureKnown(sourceType, "QUALITY_PLAN_SOURCE_INVALID");
            query = query.Where(x => x.SourceType == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var revisions = await QualityPlans.RevisionsAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);
        var characteristics = await QualityPlans.CharacteristicsAsync(
            database,
            tenantId,
            revisions.Select(x => x.Id).ToList(),
            cancellationToken);
        var currentRevisionIds = rows.Select(x => x.CurrentRevisionId).Distinct().ToList();
        var pinnedRevisionIds = currentRevisionIds.Count == 0
            ? []
            : await database.Inspections
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && currentRevisionIds.Contains(x.PlanRevisionId))
                .Select(x => x.PlanRevisionId)
                .Distinct()
                .ToListAsync(cancellationToken);
        var pinned = pinnedRevisionIds.ToHashSet();

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<InspectionPlanView>(
            rows.Select(x => QualityPlans.View(x, revisions, characteristics, pinned.Contains(x.CurrentRevisionId))).ToList(),
            page));
    }

}
