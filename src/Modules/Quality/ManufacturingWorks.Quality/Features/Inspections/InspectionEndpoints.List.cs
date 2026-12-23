using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static partial class InspectionEndpoints
{
    internal static async Task<IResult> List(
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IUomConverter uomConverter,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        Guid? lotId,
        Guid? sourceDocumentId,
        DateOnly? fromDate,
        DateOnly? toDate,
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
        var (from, to) = Range(fromDate, toDate);

        var query = database.Inspections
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

        if (lotId is { } lot)
        {
            query = query.Where(x => x.LotId == lot);
        }

        if (sourceDocumentId is { } document)
        {
            query = query.Where(x => x.SourceDocumentId == document);
        }

        if (from is { } start)
        {
            var startAt = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.OpenedAt >= startAt);
        }

        if (to is { } end)
        {
            var endAt = new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.OpenedAt < endAt);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var inspectionIds = rows.Select(x => x.Id).ToList();
        var results = await InspectionViews.ResultsAsync(
            database,
            tenantId,
            inspectionIds,
            cancellationToken);
        var amendments = await InspectionViews.AmendmentsAsync(
            database,
            tenantId,
            inspectionIds,
            cancellationToken);
        var equipmentCodes = await InspectionViews.EquipmentCodesAsync(
            database,
            tenantId,
            results,
            cancellationToken);
        var characteristicCounts = await InspectionViews.CharacteristicCountsAsync(
            database,
            tenantId,
            rows.Select(x => x.PlanRevisionId).Distinct().ToList(),
            cancellationToken);
        var releaseContexts = await InspectionViews.ReleaseContextAsync(tenantId, rows, items, uomConverter, cancellationToken);
        var fullyReleased = releaseContexts
            .Where(x => x.Value.FullyReleased)
            .Select(x => x.Key)
            .ToHashSet();
        var releases = await InspectionViews.ReleasesAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            fullyReleased,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<InspectionView>(
            rows.Select(x => InspectionViews.View(
                x,
                results,
                characteristicCounts.GetValueOrDefault(x.PlanRevisionId),
                releases.GetValueOrDefault(x.Id),
                releaseContexts.GetValueOrDefault(x.Id)?.BaseUom,
                equipmentCodes,
                amendments.Where(amendment => amendment.InspectionId == x.Id).ToList())).ToList(),
            page));
    }
}
