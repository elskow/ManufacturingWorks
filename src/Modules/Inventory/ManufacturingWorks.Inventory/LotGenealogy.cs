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
    public async Task<IReadOnlyList<GenealogyLink>> Read(
        Guid lotId,
        GenealogyDirection direction,
        CancellationToken cancellationToken)
    {
        var tenantId = InventoryRequestContext.TenantId(httpContextAccessor);
        var rows = await database.LotGenealogy
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .ToListAsync(cancellationToken);

        return Traverse(rows, lotId, direction)
            .Select(x => new GenealogyLink(
                x.InputLotId,
                x.OutputLotId,
                x.ProductionOrderId ?? Guid.Empty,
                x.Quantity,
                x.Uom))
            .ToList();
    }

    internal static List<LotGenealogy> Traverse(
        IReadOnlyList<LotGenealogy> rows,
        Guid lotId,
        GenealogyDirection direction)
    {
        var result = new List<LotGenealogy>();
        var visited = new HashSet<Guid> { lotId };
        var queue = new Queue<Guid>();
        queue.Enqueue(lotId);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var links = direction == GenealogyDirection.Backward
                ? rows.Where(x => x.OutputLotId == current)
                : rows.Where(x => x.InputLotId == current);

            foreach (var link in links)
            {
                if (result.Contains(link))
                {
                    continue;
                }

                result.Add(link);
                var next = direction == GenealogyDirection.Backward ? link.InputLotId : link.OutputLotId;

                if (visited.Add(next))
                {
                    queue.Enqueue(next);
                }
            }
        }

        return result;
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
                "PLATFORM_SETTING_VALUE_INVALID",
                "lotId is required.",
                new Dictionary<string, string> { ["lotId"] = "Required." });
        }

        var parsed = (direction ?? "").Trim().ToLowerInvariant() switch
        {
            "backward" => GenealogyDirection.Backward,
            "forward" => GenealogyDirection.Forward,
            _ => throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "direction must be backward or forward.",
                new Dictionary<string, string> { ["direction"] = "backward or forward." }),
        };

        var tenantId = session.RequiredTenantId;
        var rows = await database.LotGenealogy
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .ToListAsync(cancellationToken);

        var traversed = LotGenealogyReader.Traverse(rows, lotId.Value, parsed);
        var lotIds = traversed
            .SelectMany(x => new[] { x.InputLotId, x.OutputLotId })
            .Append(lotId.Value)
            .Distinct()
            .ToList();

        var lots = await database.Lots
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && lotIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        var nodes = lotIds.Select(id =>
        {
            var link = traversed.FirstOrDefault(x => x.InputLotId == id || x.OutputLotId == id);

            return new LotGenealogyNodeView(
                id,
                lots.GetValueOrDefault(id)?.ItemId ?? Guid.Empty,
                link?.LegalEntityId ?? Guid.Empty,
                InventoryFormat.Quantity(link?.Quantity ?? 0, link?.Uom ?? ""),
                link?.ProductionOrderId,
                DeliveryId(link),
                link?.CreatedAt ?? DateTimeOffset.UtcNow);
        }).ToList();

        var edges = traversed.Select(link => new LotGenealogyEdgeView(
            link.InputLotId,
            link.OutputLotId,
            InventoryFormat.Quantity(link.Quantity, link.Uom),
            link.ProductionOrderId,
            DeliveryId(link),
            link.CreatedAt)).ToList();

        return Results.Ok(new LotGenealogyGraphView(DateTimeOffset.UtcNow, nodes, edges, 0));
    }

    private static Guid? DeliveryId(LotGenealogy? link)
    {
        if (link is null)
        {
            return null;
        }

        return link.SourceModule is "Sales" or "Quality" ? link.SourceId : null;
    }
}
