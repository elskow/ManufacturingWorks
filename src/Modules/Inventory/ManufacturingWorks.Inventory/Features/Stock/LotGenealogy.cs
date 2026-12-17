using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class LotGenealogyReader(
    InventoryDbContext database,
    IHttpContextAccessor httpContextAccessor) : ILotGenealogyReader
{
    private const int MaxDepth = 20;

    public async Task<IReadOnlyList<GenealogyLink>> Read(
        Guid lotId,
        GenealogyDirection direction,
        CancellationToken cancellationToken)
    {
        var tenantId = InventoryRequestContext.TenantId(httpContextAccessor);

        var rows = await TraceAsync(database, tenantId, lotId, direction, cancellationToken);

        return rows
            .Select(x => new GenealogyLink(
                x.InputLotId,
                x.OutputLotId,
                x.ProductionOrderId ?? Guid.Empty,
                x.Quantity,
                x.Uom))
            .ToList();
    }

    internal static async Task<IReadOnlyList<LotGenealogy>> TraceAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid lotId,
        GenealogyDirection direction,
        CancellationToken cancellationToken)
    {
        var edges = new List<LotGenealogy>();
        var traced = new HashSet<Guid>();
        var visitedLots = new HashSet<Guid> { lotId };
        var frontier = new List<Guid> { lotId };

        for (var depth = 0; depth < MaxDepth && frontier.Count > 0; depth++)
        {
            var batch = frontier.ToArray();
            var links = direction == GenealogyDirection.Backward
                ? await database.LotGenealogy
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId && batch.Contains(x.OutputLotId))
                    .OrderBy(x => x.Id)
                    .ToListAsync(cancellationToken)
                : await database.LotGenealogy
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId && batch.Contains(x.InputLotId))
                    .OrderBy(x => x.Id)
                    .ToListAsync(cancellationToken);

            frontier = [];

            foreach (var link in links)
            {
                if (!traced.Add(link.Id))
                {
                    continue;
                }

                edges.Add(link);

                var next = direction == GenealogyDirection.Backward ? link.InputLotId : link.OutputLotId;

                if (visitedLots.Add(next))
                {
                    frontier.Add(next);
                }
            }
        }

        return edges;
    }
}

internal static class LotGenealogyEndpoint
{
    internal static async Task<IResult> Handle(
        InventoryDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? lotId,
        string? direction,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);

        if (lotId is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "lotId is required.",
                new Dictionary<string, string> { ["lotId"] = "Required." });
        }

        var parsed = (direction ?? "").Trim().ToLowerInvariant() switch
        {
            "backward" => GenealogyDirection.Backward,
            "forward" => GenealogyDirection.Forward,
            _ => throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "direction must be backward or forward.",
                new Dictionary<string, string> { ["direction"] = "backward or forward." }),
        };

        var tenantId = session.RequiredTenantId;
        var traversed = await LotGenealogyReader.TraceAsync(database, tenantId, lotId.Value, parsed, cancellationToken);
        var lotIds = traversed
            .SelectMany(x => new[] { x.InputLotId, x.OutputLotId })
            .Append(lotId.Value)
            .Distinct()
            .ToList();

        var lots = await database.Lots
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && lotIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        if (!lots.ContainsKey(lotId.Value))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No lot matches the identifier.",
                new Dictionary<string, string> { ["lotId"] = lotId.Value.ToString() });
        }

        var nodes = lotIds.Select(id =>
        {
            var link = traversed.FirstOrDefault(x => x.InputLotId == id || x.OutputLotId == id);

            return new LotGenealogyNodeView(
                id,
                lots.GetValueOrDefault(id)?.ItemId ?? Guid.Empty,
                link?.LegalEntityId ?? Guid.Empty,
                Format.Quantity(link?.Quantity ?? 0, link?.Uom ?? ""),
                link?.ProductionOrderId,
                DeliveryId(link),
                link?.CreatedAt ?? DateTimeOffset.UtcNow);
        }).ToList();

        var edges = traversed.Select(link => new LotGenealogyEdgeView(
            link.InputLotId,
            link.OutputLotId,
            Format.Quantity(link.Quantity, link.Uom),
            link.ProductionOrderId,
            DeliveryId(link),
            link.CreatedAt)).ToList();

        return Results.Ok(new LotGenealogyGraphView(DateTimeOffset.UtcNow, nodes, edges, 0));
    }

    private static Guid? DeliveryId(LotGenealogy? link)
    {
        if (link is null
            || !string.Equals(link.SourceModule, "Sales", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(link.SourceType, "delivery", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return link.SourceId;
    }
}
