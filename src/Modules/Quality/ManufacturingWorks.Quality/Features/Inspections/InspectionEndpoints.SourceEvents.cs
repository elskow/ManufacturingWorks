using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static partial class InspectionEndpoints
{
    internal static async Task<IResult> ListSourceEvents(
        Guid legalEntityId,
        Guid itemId,
        string? sourceType,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IQualitySourceEventReader sourceEvents,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        await scopeAuthorizer.Demand(QualityPermissions.Read, legalEntityId, cancellationToken);
        var tenantId = session.RequiredTenantId;

        Format.EnsureIdentifier(legalEntityId, "legalEntityId");
        Format.EnsureIdentifier(itemId, "itemId");
        var normalizedSourceType = QualitySourceTypes.EnsureKnown(sourceType, "QUALITY_SOURCE_INVALID");
        var events = await sourceEvents.List(
            legalEntityId,
            itemId,
            QualitySourceTypes.ToContract(normalizedSourceType),
            cancellationToken);

        var eventIds = events.Select(x => x.EventId.ToString()).ToList();
        var existing = eventIds.Count == 0
            ? []
            : await database.Inspections
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.SourceType == normalizedSourceType
                    && eventIds.Contains(x.SourceEventId))
                .OrderBy(x => x.OpenedAt)
                .ThenBy(x => x.Id)
                .Select(x => new { x.SourceEventId, x.Id, x.InspectionNumber })
                .ToListAsync(cancellationToken);
        var byEvent = existing
            .GroupBy(x => x.SourceEventId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);

        var items = events
            .Select(sourceEvent =>
            {
                byEvent.TryGetValue(sourceEvent.EventId.ToString(), out var match);

                return new InspectionSourceEventView(
                    sourceEvent.EventId,
                    normalizedSourceType,
                    sourceEvent.SourceDocumentId,
                    sourceEvent.DocumentNumber,
                    sourceEvent.ItemId,
                    sourceEvent.LotId,
                    sourceEvent.LotCode,
                    Format.Quantity(sourceEvent.Quantity, sourceEvent.Uom),
                    sourceEvent.OccurredAt,
                    match?.Id,
                    match?.InspectionNumber);
            })
            .ToList();

        return Results.Ok(new PageView<InspectionSourceEventView>(
            items,
            new PageMetaView(null, false)));
    }
}
