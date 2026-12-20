using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> LotGenealogy(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        Guid? lotId,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        var entity = scope.Entity;
        var tenantId = session.RequiredTenantId;

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(
                new LotGenealogyReport(
                    ReportScope.Envelope(tenantId, [entity], "Inventory", ReportScope.AsOfOrFallback(asOf), 0),
                    null,
                    [],
                    [],
                    false,
                    0),
                [entity.LegalEntityId]);
        }

        if (lotId is null || lotId.Value == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "lotId is required.",
                new Dictionary<string, string> { ["lotId"] = "Required." });
        }

        var reportDate = ReportScope.AsOf(asOf, entity.TimeZone);
        var (_, toInstant) = ReportTime.UtcDay(reportDate, entity.TimeZone);

        var lot = await LotAsync(database, tenantId, lotId.Value, toInstant, cancellationToken);

        if (lot is null || lot.CreatedAt >= toInstant)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The lot is outside the session tenant.");
        }

        var parents = await GenealogyAsync(
            database,
            tenantId,
            entity.LegalEntityId,
            lotId.Value,
            true,
            toInstant,
            cancellationToken);
        var children = await GenealogyAsync(
            database,
            tenantId,
            entity.LegalEntityId,
            lotId.Value,
            false,
            toInstant,
            cancellationToken);
        var maxDepth = parents.Concat(children).Select(link => link.Depth).DefaultIfEmpty(0).Max();
        var truncated = maxDepth >= 20;

        return Results.Ok(new LotGenealogyReport(
            ReportScope.Envelope(
                tenantId,
                [entity],
                "Inventory",
                reportDate,
                parents.Count + children.Count),
            new LotGenealogyLot(
                lot.LotId,
                lot.Code,
                lot.ItemId,
                lot.ItemCode,
                lot.ItemName,
                lot.CreatedAt,
                lot.ExpiresAt,
                ReportFormat.Quantity(lot.Quantity, lot.Uom),
                lot.StockStatus,
                lot.SourceModule,
                lot.SourceType,
                lot.SourceId),
            parents,
            children,
            truncated,
            maxDepth));
    }

}
