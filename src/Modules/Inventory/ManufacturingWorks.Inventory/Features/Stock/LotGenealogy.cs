using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal sealed record LotGenealogyTrace(IReadOnlyList<LotGenealogy> Edges, int BoundaryRows);

public sealed class LotGenealogyReader(
    InventoryDbContext database,
    IHttpContextAccessor httpContextAccessor) : ILotGenealogyReader
{
    private const int MaxDepth = 20;

    public async Task<IReadOnlyList<GenealogyLink>> Read(
        Guid lotId,
        Guid legalEntityId,
        GenealogyDirection direction,
        CancellationToken cancellationToken)
    {
        var tenantId = InventoryRequestContext.TenantId(httpContextAccessor);
        var trace = await TraceAsync(database, tenantId, legalEntityId, lotId, direction, cancellationToken);

        return trace.Edges
            .Select(x => new GenealogyLink(
                x.InputLotId,
                x.OutputLotId,
                x.ProductionOrderId ?? Guid.Empty,
                x.Quantity,
                x.Uom))
            .ToList();
    }

    internal static async Task<LotGenealogyTrace> TraceAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid lotId,
        GenealogyDirection direction,
        CancellationToken cancellationToken)
    {
        var edges = new List<LotGenealogy>();
        var traced = new HashSet<Guid>();
        var visitedLots = new HashSet<Guid> { lotId };
        var frontier = new List<Guid> { lotId };
        var boundaryRows = 0;
        var startOwners = (await OwnershipAsync(database, tenantId, [lotId], cancellationToken))
            .GetValueOrDefault(lotId);

        if (startOwners is { Count: > 0 } && !startOwners.Contains(legalEntityId))
        {
            var crossing = direction == GenealogyDirection.Backward
                ? await database.LotGenealogy
                    .AsNoTracking()
                    .CountAsync(x => x.TenantId == tenantId && x.OutputLotId == lotId, cancellationToken)
                : await database.LotGenealogy
                    .AsNoTracking()
                    .CountAsync(x => x.TenantId == tenantId && x.InputLotId == lotId, cancellationToken);

            return new LotGenealogyTrace([], crossing);
        }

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

            var nextIds = links
                .Select(x => direction == GenealogyDirection.Backward ? x.InputLotId : x.OutputLotId)
                .Distinct()
                .ToList();
            var ownership = await OwnershipAsync(database, tenantId, nextIds, cancellationToken);
            frontier = [];

            foreach (var link in links)
            {
                if (!traced.Add(link.Id))
                {
                    continue;
                }

                var next = direction == GenealogyDirection.Backward ? link.InputLotId : link.OutputLotId;
                var nextOwners = ownership.GetValueOrDefault(next);

                if (link.LegalEntityId != legalEntityId
                    || (nextOwners is { Count: > 0 } && !nextOwners.Contains(legalEntityId)))
                {
                    boundaryRows++;
                    continue;
                }

                edges.Add(link);

                if (visitedLots.Add(next))
                {
                    frontier.Add(next);
                }
            }
        }

        return new LotGenealogyTrace(edges, boundaryRows);
    }

    internal static async Task<Guid?> ResolveLegalEntityAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid lotId,
        CancellationToken cancellationToken)
    {
        var ownership = await OwnershipAsync(database, tenantId, [lotId], cancellationToken);
        var owners = ownership.TryGetValue(lotId, out var directOwners)
            ? directOwners
            : [];

        var genealogyOwners = await database.LotGenealogy
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && (x.InputLotId == lotId || x.OutputLotId == lotId))
            .Select(x => x.LegalEntityId)
            .Distinct()
            .ToListAsync(cancellationToken);

        owners.UnionWith(genealogyOwners);

        return owners.Count == 1 ? owners.First() : null;
    }

    private static async Task<Dictionary<Guid, HashSet<Guid>>> OwnershipAsync(
        InventoryDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> lotIds,
        CancellationToken cancellationToken)
    {
        var map = new Dictionary<Guid, HashSet<Guid>>();

        if (lotIds.Count == 0)
        {
            return map;
        }

        var balanceRows = await database.StockBalances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LotId != null && lotIds.Contains(x.LotId.Value))
            .Select(x => new { LotId = x.LotId!.Value, x.LegalEntityId })
            .Distinct()
            .ToListAsync(cancellationToken);
        var ledgerRows = await database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LotId != null && lotIds.Contains(x.LotId.Value))
            .Select(x => new { LotId = x.LotId!.Value, x.LegalEntityId })
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (var row in balanceRows.Concat(ledgerRows))
        {
            if (!map.TryGetValue(row.LotId, out var owners))
            {
                owners = [];
                map[row.LotId] = owners;
            }

            owners.Add(row.LegalEntityId);
        }

        return map;
    }
}

internal static class LotGenealogyEndpoint
{
    internal static async Task<IResult> Handle(
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? lotId,
        string? direction,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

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
        var lotExists = await database.Lots
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Id == lotId.Value, cancellationToken);

        if (!lotExists)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No lot matches the identifier.",
                new Dictionary<string, string> { ["lotId"] = lotId.Value.ToString() });
        }

        var resolvedEntityId = legalEntityId is { } requestedEntity && requestedEntity != Guid.Empty
            ? requestedEntity
            : await LotGenealogyReader.ResolveLegalEntityAsync(database, tenantId, lotId.Value, cancellationToken);

        if (resolvedEntityId is null || resolvedEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required when the lot cannot be resolved to one legal entity.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(InventoryPermissions.StockRead, resolvedEntityId.Value, cancellationToken);

        var trace = await LotGenealogyReader.TraceAsync(
            database,
            tenantId,
            resolvedEntityId.Value,
            lotId.Value,
            parsed,
            cancellationToken);
        var traversed = trace.Edges;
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
                resolvedEntityId.Value,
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

        return Results.Ok(new LotGenealogyGraphView(DateTimeOffset.UtcNow, nodes, edges, trace.BoundaryRows));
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
