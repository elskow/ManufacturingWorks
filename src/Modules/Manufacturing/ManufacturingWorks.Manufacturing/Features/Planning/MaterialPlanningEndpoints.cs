using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.Contracts.Sales;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static partial class MaterialPlanningEndpoints
{
    private sealed record RawDemand(Guid ItemId, decimal Quantity, string Uom, DateOnly NeedDate, string? Source);

    private sealed record RawSupply(Guid ItemId, decimal Quantity, string Uom, DateOnly DueDate, string? Source);

    private sealed record DemandEntry(Guid ItemId, decimal Quantity, DateOnly NeedDate, string Source);

    private sealed record SupplyEntry(Guid ItemId, decimal Quantity, DateOnly DueDate, string Source);

    private sealed class DemandAccumulator(DateOnly needDate)
    {
        internal decimal Quantity { get; private set; }

        internal DateOnly NeedDate { get; private set; } = needDate;

        internal HashSet<string> Pegs { get; } = new(StringComparer.Ordinal);

        internal void Add(decimal quantity, DateOnly needDate, IEnumerable<string> sources)
        {
            Quantity = Amounts.RoundQuantity(Quantity + quantity);

            if (needDate < NeedDate)
            {
                NeedDate = needDate;
            }

            foreach (var source in sources)
            {
                if (!string.IsNullOrWhiteSpace(source))
                {
                    Pegs.Add(source);
                }
            }
        }
    }

    private sealed class SupplyAccumulator
    {
        internal decimal Quantity { get; private set; }

        internal HashSet<string> Pegs { get; } = new(StringComparer.Ordinal);

        internal void Add(decimal quantity, string? source)
        {
            Quantity = Amounts.RoundQuantity(Quantity + quantity);

            if (!string.IsNullOrWhiteSpace(source))
            {
                Pegs.Add(source);
            }
        }
    }

    internal static async Task<IResult> Create(
        CreateMaterialPlanRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IStockAvailabilityReader availability,
        ISalesDemandReader salesDemand,
        IProcurementSupplyReader procurementSupply,
        IPurchaseRequisitionSuggester purchaseSuggester,
        IStockReservations reservations,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        IHttpContextAccessor httpContextAccessor,
        HttpContext context,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        if (body.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(ManufacturingPermissions.PlanningRun, body.LegalEntityId, cancellationToken);

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ManufacturingFormat.EnsureActive(entity);

        var today = Format.BusinessDate(entity.TimeZone, now);
        DateOnly horizonStart;
        DateOnly horizonEnd;

        if (body.HorizonStart is null && body.HorizonEnd is null)
        {
            horizonStart = today;
            horizonEnd = today.AddDays(89);
        }
        else if (body.HorizonEnd is null)
        {
            horizonStart = Format.EnsureDate(body.HorizonStart, "horizonStart");
            horizonEnd = horizonStart.AddDays(89);
        }
        else if (body.HorizonStart is null)
        {
            horizonEnd = Format.EnsureDate(body.HorizonEnd, "horizonEnd");
            horizonStart = horizonEnd.AddDays(-89);
        }
        else
        {
            horizonStart = Format.EnsureDate(body.HorizonStart, "horizonStart");
            horizonEnd = Format.EnsureDate(body.HorizonEnd, "horizonEnd");
        }

        if (horizonEnd < horizonStart)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "horizonEnd may not precede horizonStart.",
                new Dictionary<string, string> { ["horizonEnd"] = "On or after horizonStart." });
        }

        var runKey = Format.Text(body.RunKey, "runKey", 64, true);
        var existing = await database.MaterialPlans
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.RunKey == runKey,
                cancellationToken);

        if (existing is not null)
        {
            if (existing.HorizonStart == horizonStart && existing.HorizonEnd == horizonEnd)
            {
                return Results.Ok(await MaterialPlanQueries.ViewAsync(database, tenantId, existing.Id, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.MANUFACTURING_PLANNING_RUN_CONFLICT,
                "The run key was already used with a different horizon.",
                new Dictionary<string, string> { ["runKey"] = runKey });
        }

        var rawDemand = new List<RawDemand>();
        var rawSupply = new List<RawSupply>();

        if (body.Demand is { Count: > 0 })
        {
            for (var index = 0; index < body.Demand.Count; index++)
            {
                var line = body.Demand[index];
                await ManufacturingItems.EnsureItemAsync(items, tenantId, line.ItemId, cancellationToken);
                var quantity = ManufacturingFormat.ParseQuantity(line.Quantity, $"demand.{index}.quantity");
                var needDate = line.NeedDate ?? horizonStart;

                if (needDate > horizonEnd)
                {
                    continue;
                }

                if (needDate < horizonStart)
                {
                    needDate = horizonStart;
                }

                var source = Format.Text(line.SourceReference, $"demand.{index}.sourceReference", 128, false);
                rawDemand.Add(new RawDemand(
                    line.ItemId,
                    quantity.Value,
                    quantity.Uom,
                    needDate,
                    source.Length == 0 ? null : source));
            }
        }

        var salesLines = await salesDemand.ReadDemand(
            tenantId,
            body.LegalEntityId,
            horizonStart,
            horizonEnd,
            cancellationToken);

        foreach (var line in salesLines)
        {
            if (line.Quantity <= 0m || line.RequiredDate > horizonEnd)
            {
                continue;
            }

            var needDate = line.RequiredDate < horizonStart ? horizonStart : line.RequiredDate;
            rawDemand.Add(new RawDemand(line.ItemId, line.Quantity, line.Uom, needDate, line.DocumentNumber));
        }

        var openOrders = await database.ProductionOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == body.LegalEntityId
                && (x.Status == ProductionOrderStatuses.Planned
                    || x.Status == ProductionOrderStatuses.Released
                    || x.Status == ProductionOrderStatuses.InProgress
                    || x.Status == ProductionOrderStatuses.OnHold))
            .ToListAsync(cancellationToken);

        var openOrderIds = openOrders.Select(x => x.Id).ToList();
        var openMaterials = openOrderIds.Count == 0
            ? new List<ProductionOrderMaterial>()
            : await database.ProductionOrderMaterials
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && openOrderIds.Contains(x.ProductionOrderId))
                .ToListAsync(cancellationToken);
        var openMaterialItemIds = openMaterials.Select(x => x.ItemId).Distinct().ToList();
        var openMaterialItems = openMaterialItemIds.Count == 0
            ? new Dictionary<Guid, ItemSnapshot>()
            : (await items.GetMany(tenantId, openMaterialItemIds, cancellationToken))
                .ToDictionary(x => x.ItemId);

        var activeByOrder = (await reservations.GetActiveByDemands(
                tenantId,
                openOrders.Where(x => x.PlannedStart <= horizonEnd)
                    .Select(ProductionStockResolution.OrderDemand)
                    .ToList(),
                cancellationToken))
            .GroupBy(x => x.Demand.DocumentId)
            .ToDictionary(
                group => group.Key,
                group => group.GroupBy(x => x.ReservationId).ToDictionary(x => x.Key, x => x.First()));

        foreach (var order in openOrders)
        {
            if (order.PlannedStart <= horizonEnd)
            {
                var needDate = order.PlannedStart < horizonStart ? horizonStart : order.PlannedStart;

                foreach (var material in openMaterials.Where(x => x.ProductionOrderId == order.Id))
                {
                    var remaining = Amounts.RoundQuantity(material.RequiredQuantity - material.IssuedQuantity);

                    if (remaining <= 0m)
                    {
                        continue;
                    }

                    var demandQuantity = remaining;
                    var demandUom = material.Uom;

                    if (material.ReservationId is { } reservationId
                        && activeByOrder.TryGetValue(order.Id, out var activeReservations)
                        && activeReservations.TryGetValue(reservationId, out var reservation))
                    {
                        var item = openMaterialItems.GetValueOrDefault(material.ItemId)
                            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The item does not exist.");
                        var remainingBase = await ManufacturingItems.BaseQuantityAsync(
                            uomConverter,
                            tenantId,
                            item,
                            remaining,
                            material.Uom,
                            cancellationToken);
                        var reservedBase = await ManufacturingItems.BaseQuantityAsync(
                            uomConverter,
                            tenantId,
                            item,
                            reservation.RemainingQuantity,
                            reservation.Uom,
                            cancellationToken);
                        demandQuantity = Amounts.RoundQuantity(Math.Max(0m, remainingBase - reservedBase));
                        demandUom = item.BaseUom;
                    }

                    if (demandQuantity <= 0m)
                    {
                        continue;
                    }

                    rawDemand.Add(new RawDemand(
                        material.ItemId,
                        demandQuantity,
                        demandUom,
                        needDate,
                        order.OrderNumber));
                }
            }

            if (order.PlannedFinish <= horizonEnd)
            {
                var remaining = Amounts.RoundQuantity(order.PlannedQuantity - order.OutputQuantity);

                if (remaining > 0m)
                {
                    var dueDate = order.PlannedFinish < horizonStart ? horizonStart : order.PlannedFinish;
                    rawSupply.Add(new RawSupply(
                        order.OutputItemId,
                        remaining,
                        order.Uom,
                        dueDate,
                        order.OrderNumber));
                }
            }
        }

        var purchaseLines = await procurementSupply.ReadSupply(
            tenantId,
            body.LegalEntityId,
            horizonStart,
            horizonEnd,
            cancellationToken);

        foreach (var line in purchaseLines)
        {
            if (line.Quantity <= 0m || line.PromisedDate > horizonEnd)
            {
                continue;
            }

            var dueDate = line.PromisedDate < horizonStart ? horizonStart : line.PromisedDate;
            rawSupply.Add(new RawSupply(line.ItemId, line.Quantity, line.Uom, dueDate, line.DocumentNumber));
        }

        if (body.Supply is { Count: > 0 })
        {
            for (var index = 0; index < body.Supply.Count; index++)
            {
                var line = body.Supply[index];
                await ManufacturingItems.EnsureItemAsync(items, tenantId, line.ItemId, cancellationToken);
                var quantity = ManufacturingFormat.ParseQuantity(line.Quantity, $"supply.{index}.quantity");
                var dueDate = line.DueDate ?? horizonStart;

                if (dueDate > horizonEnd)
                {
                    continue;
                }

                if (dueDate < horizonStart)
                {
                    dueDate = horizonStart;
                }

                var source = Format.Text(line.SourceReference, $"supply.{index}.sourceReference", 128, false);
                rawSupply.Add(new RawSupply(
                    line.ItemId,
                    quantity.Value,
                    quantity.Uom,
                    dueDate,
                    source.Length == 0 ? null : source));
            }
        }

        var allItemIds = new HashSet<Guid>(
            rawDemand.Select(line => line.ItemId).Concat(rawSupply.Select(line => line.ItemId)));
        var definitionsByItem = new Dictionary<Guid, ProductionDefinition>();
        var activeRevisionByDefinition = new Dictionary<Guid, ProductionDefinitionRevision>();
        var inputLinesByRevision = new Dictionary<Guid, List<BomLine>>();
        var componentEdges = new Dictionary<Guid, HashSet<Guid>>();
        var pendingItems = new Queue<Guid>(allItemIds);

        while (pendingItems.Count > 0)
        {
            var batch = new List<Guid>();

            while (pendingItems.Count > 0 && batch.Count < 200)
            {
                batch.Add(pendingItems.Dequeue());
            }

            var definitions = await database.ProductionDefinitions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && batch.Contains(x.ItemId)
                    && (x.LegalEntityId == null || x.LegalEntityId == body.LegalEntityId))
                .OrderBy(x => x.CreatedAt)
                .ToListAsync(cancellationToken);
            var chosenDefinitions = new List<ProductionDefinition>();

            foreach (var itemId in batch)
            {
                var definition = definitions
                    .Where(x => x.ItemId == itemId)
                    .OrderByDescending(x => string.Equals(x.Status, DefinitionStatuses.Active, StringComparison.Ordinal))
                    .ThenByDescending(x => x.LegalEntityId is not null)
                    .ThenBy(x => x.CreatedAt)
                    .FirstOrDefault();

                if (definition is null)
                {
                    continue;
                }

                definitionsByItem[itemId] = definition;
                chosenDefinitions.Add(definition);
            }

            var definitionIds = chosenDefinitions.Select(x => x.Id).Distinct().ToList();
            var revisions = definitionIds.Count == 0
                ? new List<ProductionDefinitionRevision>()
                : await database.ProductionDefinitionRevisions
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId
                        && definitionIds.Contains(x.DefinitionId)
                        && x.Status == RevisionStatuses.Active)
                    .OrderBy(x => x.EffectiveFrom)
                    .ToListAsync(cancellationToken);

            foreach (var definition in chosenDefinitions)
            {
                var revision = revisions
                    .Where(x => x.DefinitionId == definition.Id)
                    .OrderByDescending(x => x.EffectiveFrom)
                    .FirstOrDefault();

                if (revision is not null)
                {
                    activeRevisionByDefinition[definition.Id] = revision;
                }
            }

            var revisionIds = activeRevisionByDefinition.Values
                .Where(revision => chosenDefinitions.Any(x => x.Id == revision.DefinitionId))
                .Select(x => x.Id)
                .Distinct()
                .ToList();
            var lines = revisionIds.Count == 0
                ? new List<BomLine>()
                : await database.BomLines
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId
                        && revisionIds.Contains(x.RevisionId)
                        && x.LineType == DefinitionLineTypes.Input)
                    .OrderBy(x => x.LineNumber)
                    .ToListAsync(cancellationToken);

            foreach (var group in lines.GroupBy(x => x.RevisionId))
            {
                inputLinesByRevision[group.Key] = group.ToList();
            }

            foreach (var definition in chosenDefinitions)
            {
                if (!string.Equals(definition.Status, DefinitionStatuses.Active, StringComparison.Ordinal)
                    || !activeRevisionByDefinition.TryGetValue(definition.Id, out var revision))
                {
                    continue;
                }

                var edges = new HashSet<Guid>();

                foreach (var line in inputLinesByRevision.GetValueOrDefault(revision.Id) ?? [])
                {
                    edges.Add(line.ItemId);

                    if (allItemIds.Add(line.ItemId))
                    {
                        pendingItems.Enqueue(line.ItemId);
                    }
                }

                componentEdges[definition.ItemId] = edges;
            }
        }

        var itemIdList = allItemIds.OrderBy(x => x).ToList();
        var itemSnapshots = await items.GetMany(tenantId, itemIdList, cancellationToken);
        var itemById = itemSnapshots.ToDictionary(x => x.ItemId);

        foreach (var itemId in itemIdList)
        {
            if (!itemById.ContainsKey(itemId))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No item matches the identifier.",
                    new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
            }
        }

        var demandEntries = new List<DemandEntry>(rawDemand.Count);

        foreach (var raw in rawDemand)
        {
            var item = itemById[raw.ItemId];
            var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                uomConverter,
                tenantId,
                item,
                raw.Quantity,
                raw.Uom,
                cancellationToken);

            if (baseQuantity <= 0m)
            {
                continue;
            }

            demandEntries.Add(new DemandEntry(raw.ItemId, baseQuantity, raw.NeedDate, raw.Source ?? ""));
        }

        var supplyEntries = new List<SupplyEntry>(rawSupply.Count);

        foreach (var raw in rawSupply)
        {
            var item = itemById[raw.ItemId];
            var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                uomConverter,
                tenantId,
                item,
                raw.Quantity,
                raw.Uom,
                cancellationToken);

            if (baseQuantity <= 0m)
            {
                continue;
            }

            supplyEntries.Add(new SupplyEntry(raw.ItemId, baseQuantity, raw.DueDate, raw.Source ?? ""));
        }

        var safetyByItem = new Dictionary<Guid, decimal>();
        var minimumByItem = new Dictionary<Guid, decimal?>();
        var multipleByItem = new Dictionary<Guid, decimal?>();

        try
        {
            var settingsRows = await items.GetCompanySettingsMany(tenantId, itemIdList, body.LegalEntityId, cancellationToken);

            foreach (var settings in settingsRows)
            {
                safetyByItem[settings.ItemId] = settings.SafetyStockQuantity ?? 0m;
                minimumByItem[settings.ItemId] = settings.MinimumOrderQuantity;
                multipleByItem[settings.ItemId] = settings.LotMultipleQuantity;
            }
        }
        catch (Rejection rejection) when (rejection.Code == RejectionCodes.MASTERDATA_ITEM_SETTINGS_MISSING)
        {
            foreach (var settingsItemId in itemIdList)
            {
                try
                {
                    var settingsRows = await items.GetCompanySettingsMany(tenantId, [settingsItemId], body.LegalEntityId, cancellationToken);

                    foreach (var settings in settingsRows)
                    {
                        safetyByItem[settings.ItemId] = settings.SafetyStockQuantity ?? 0m;
                        minimumByItem[settings.ItemId] = settings.MinimumOrderQuantity;
                        multipleByItem[settings.ItemId] = settings.LotMultipleQuantity;
                    }
                }
                catch (Rejection missing) when (missing.Code == RejectionCodes.MASTERDATA_ITEM_SETTINGS_MISSING)
                {
                }
            }
        }

        var availabilityRows = await availability.GetMany(body.LegalEntityId, itemIdList, cancellationToken);
        var onHand = availabilityRows
            .GroupBy(x => x.ItemId)
            .ToDictionary(x => x.Key, x => Amounts.RoundQuantity(x.Sum(row => row.Available)));

        var firstBucket = MaterialPlanQueries.FirstBucketStart(horizonStart);
        var bucketStarts = new List<DateOnly>();

        for (var start = firstBucket; start <= horizonEnd; start = start.AddDays(7))
        {
            bucketStarts.Add(start);
        }

        if (bucketStarts.Count == 0)
        {
            bucketStarts.Add(firstBucket);
        }

        var demandBuckets = new Dictionary<(int Bucket, Guid ItemId), DemandAccumulator>();

        foreach (var entry in demandEntries)
        {
            AddDemand(
                demandBuckets,
                BucketIndex(entry.NeedDate, bucketStarts),
                entry.ItemId,
                entry.Quantity,
                entry.NeedDate,
                string.IsNullOrWhiteSpace(entry.Source) ? Enumerable.Empty<string>() : new[] { entry.Source });
        }

        var supplyBuckets = new Dictionary<(int Bucket, Guid ItemId), SupplyAccumulator>();

        foreach (var entry in supplyEntries.Where(line => line.DueDate <= horizonEnd))
        {
            var key = (BucketIndex(entry.DueDate, bucketStarts), entry.ItemId);

            if (!supplyBuckets.TryGetValue(key, out var accumulator))
            {
                accumulator = new SupplyAccumulator();
                supplyBuckets[key] = accumulator;
            }

            accumulator.Add(entry.Quantity, entry.Source);
        }

        var indegree = itemIdList.ToDictionary(x => x, _ => 0);

        foreach (var children in componentEdges.Values)
        {
            foreach (var child in children)
            {
                if (indegree.ContainsKey(child))
                {
                    indegree[child]++;
                }
            }
        }

        var ready = new SortedSet<Guid>(itemIdList.Where(id => indegree[id] == 0));
        var topologicalOrder = new List<Guid>(itemIdList.Count);
        var placed = new HashSet<Guid>();
        var warnings = new HashSet<string>(StringComparer.Ordinal);

        while (ready.Count > 0)
        {
            var itemId = ready.Min;
            ready.Remove(itemId);
            topologicalOrder.Add(itemId);
            placed.Add(itemId);

            foreach (var child in componentEdges.GetValueOrDefault(itemId) ?? [])
            {
                if (!indegree.ContainsKey(child))
                {
                    continue;
                }

                indegree[child]--;

                if (indegree[child] == 0)
                {
                    ready.Add(child);
                }
            }
        }

        if (topologicalOrder.Count < itemIdList.Count)
        {
            warnings.Add(RejectionCodes.MANUFACTURING_BOM_CYCLE_INVALID);

            foreach (var itemId in itemIdList.Where(id => !placed.Contains(id)))
            {
                topologicalOrder.Add(itemId);
            }
        }

        var supplyByBucket = supplyBuckets
            .GroupBy(x => x.Key.Bucket)
            .ToDictionary(
                group => group.Key,
                group => group.ToDictionary(x => x.Key.ItemId, x => x.Value));
        var carry = itemIdList.ToDictionary(
            itemId => itemId,
            itemId => Amounts.RoundQuantity(onHand.GetValueOrDefault(itemId)));
        var planId = Guid.NewGuid();
        var planLines = new List<MaterialPlanLine>();
        var plannedOrders = new List<PlannedOrder>();
        var purchaseOrders = new List<PlannedOrder>();

        for (var bucketIndex = 0; bucketIndex < bucketStarts.Count; bucketIndex++)
        {
            var bucketStart = bucketStarts[bucketIndex];
            var bucketEnd = bucketStart.AddDays(6);
            var available = new Dictionary<Guid, decimal>(carry);

            if (supplyByBucket.TryGetValue(bucketIndex, out var bucketSupplies))
            {
                foreach (var (itemId, supply) in bucketSupplies)
                {
                    available[itemId] = Amounts.RoundQuantity(
                        available.GetValueOrDefault(itemId) + supply.Quantity);
                }
            }

            foreach (var itemId in topologicalOrder)
            {
                var safetyStock = safetyByItem.GetValueOrDefault(itemId);
                var hasDemand = demandBuckets.TryGetValue((bucketIndex, itemId), out var demandAccumulator);

                if (!hasDemand && !(bucketIndex == 0 && safetyStock > 0m))
                {
                    continue;
                }

                if (demandAccumulator is null)
                {
                    demandAccumulator = new DemandAccumulator(bucketStart);
                    demandAccumulator.Add(0m, bucketStart, ["safety_stock"]);
                }

                var demandQuantity = Amounts.RoundQuantity(demandAccumulator.Quantity);

                if (demandQuantity <= 0m && safetyStock <= 0m)
                {
                    continue;
                }

                var supplyQuantity = Amounts.RoundQuantity(available.GetValueOrDefault(itemId));
                var net = MrpNetting.NetRequirement(demandQuantity, supplyQuantity, safetyStock);
                var plannedQuantity = MrpNetting.LotSize(net, minimumByItem.GetValueOrDefault(itemId), multipleByItem.GetValueOrDefault(itemId));
                available[itemId] = Amounts.RoundQuantity(Math.Max(0m, supplyQuantity - demandQuantity));
                var demandPegs = demandAccumulator.Pegs
                    .OrderBy(peg => peg, StringComparer.Ordinal)
                    .ToList();
                var supplyPegs = supplyByBucket.TryGetValue(bucketIndex, out var supplies)
                    && supplies.TryGetValue(itemId, out var supplyAccumulator)
                    ? supplyAccumulator.Pegs.OrderBy(peg => peg, StringComparer.Ordinal).ToList()
                    : new List<string>();
                var peggedDemand = JoinPegs(demandPegs);
                var action = MaterialPlanActions.None;
                PlannedOrder? plannedOrder = null;

                if (net > 0m)
                {
                    if (definitionsByItem.TryGetValue(itemId, out var definition))
                    {
                        if (!string.Equals(definition.Status, DefinitionStatuses.Active, StringComparison.Ordinal)
                            || !activeRevisionByDefinition.TryGetValue(definition.Id, out var revision))
                        {
                            warnings.Add(RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE);
                        }
                        else if (!RevisionEffectivity.IsEffective(revision, demandAccumulator.NeedDate))
                        {
                            warnings.Add(ManufacturingRejectionCodes.RevisionNotEffective);
                        }
                        else if (definition.FacilityId is not { } facilityId || facilityId == Guid.Empty)
                        {
                            warnings.Add("MANUFACTURING_FACILITY_MISSING");
                        }
                        else
                        {
                            action = MaterialPlanActions.Produce;
                            plannedOrder = new PlannedOrder
                            {
                                Id = Guid.NewGuid(),
                                TenantId = tenantId,
                                MaterialPlanId = planId,
                                LegalEntityId = body.LegalEntityId,
                                ItemId = itemId,
                                Quantity = plannedQuantity,
                                Uom = itemById[itemId].BaseUom,
                                NeedDate = demandAccumulator.NeedDate,
                                PeggedDemandDocument = peggedDemand,
                                Action = action,
                                Status = PlannedOrderStatuses.Planned,
                                ProductionModel = definition.ProductionModel,
                                ProductionOrderId = null,
                                DefinitionId = definition.Id,
                                DefinitionRevisionId = revision.Id,
                                FacilityId = facilityId,
                                PlannedStart = bucketStart,
                                PlannedFinish = bucketEnd,
                                Version = 1,
                                CreatedBy = session.UserId,
                                CreatedAt = now,
                                UpdatedAt = now
                            };
                            plannedOrders.Add(plannedOrder);

                            foreach (var componentLine in inputLinesByRevision.GetValueOrDefault(revision.Id) ?? [])
                            {
                                var componentQuantity = Amounts.RoundQuantity(
                                    plannedQuantity
                                    * componentLine.QuantityPerParent
                                    * (1m + componentLine.ScrapFactor / 100m));

                                if (componentQuantity <= 0m)
                                {
                                    continue;
                                }

                                AddDemand(
                                    demandBuckets,
                                    bucketIndex,
                                    componentLine.ItemId,
                                    componentQuantity,
                                    demandAccumulator.NeedDate,
                                    demandPegs);
                            }
                        }
                    }
                    else
                    {
                        action = MaterialPlanActions.Purchase;
                        plannedOrder = new PlannedOrder
                        {
                            Id = Guid.NewGuid(),
                            TenantId = tenantId,
                            MaterialPlanId = planId,
                            LegalEntityId = body.LegalEntityId,
                            ItemId = itemId,
                            Quantity = plannedQuantity,
                            Uom = itemById[itemId].BaseUom,
                            NeedDate = demandAccumulator.NeedDate,
                            PeggedDemandDocument = peggedDemand,
                            Action = action,
                            Status = PlannedOrderStatuses.Planned,
                            ProductionModel = "",
                            ProductionOrderId = null,
                            DefinitionId = null,
                            DefinitionRevisionId = null,
                            FacilityId = null,
                            PlannedStart = null,
                            PlannedFinish = null,
                            Version = 1,
                            CreatedBy = session.UserId,
                            CreatedAt = now,
                            UpdatedAt = now
                        };
                        plannedOrders.Add(plannedOrder);
                        purchaseOrders.Add(plannedOrder);
                    }
                }

                planLines.Add(new MaterialPlanLine
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    PlanId = planId,
                    ItemId = itemId,
                    BucketStart = bucketStart,
                    BucketEnd = bucketEnd,
                    DemandQuantity = demandQuantity,
                    SupplyQuantity = supplyQuantity,
                    NetRequirement = net,
                    Uom = itemById[itemId].BaseUom,
                    Action = action,
                    ProductionOrderId = null,
                    PlannedOrderId = plannedOrder?.Id,
                    SourceReference = peggedDemand,
                    DemandPegs = demandPegs.ToArray(),
                    SupplyPegs = supplyPegs.ToArray(),
                    NeedDate = demandAccumulator.NeedDate
                });
            }

            carry = available;
        }

        var plan = new MaterialPlan
        {
            Id = planId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            RunKey = runKey,
            HorizonStart = horizonStart,
            HorizonEnd = horizonEnd,
            Status = "completed",
            PlannedOrderCount = plannedOrders.Count,
            PurchaseSuggestionCount = purchaseOrders.Count,
            PurchaseSuggestionStatus = purchaseOrders.Count == 0
                ? PurchaseSuggestionStatuses.Completed
                : PurchaseSuggestionStatuses.Pending,
            PurchaseSuggestionFailureCode = null,
            PurchaseSuggestionFailureMessage = null,
            WarningCodes = warnings.OrderBy(code => code, StringComparer.Ordinal).ToArray(),
            CreatedBy = session.UserId,
            StartedAt = now,
            CompletedAt = now
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.MaterialPlans.Add(plan);
        database.MaterialPlanLines.AddRange(planLines);
        database.PlannedOrders.AddRange(plannedOrders);

        var planEventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                planEventId,
                "MaterialPlanCompleted",
                new
                {
                    eventId = planEventId,
                    tenantId,
                    occurredAt = now,
                    planId = plan.Id,
                    legalEntityId = plan.LegalEntityId,
                    runKey = plan.RunKey,
                    plan.HorizonStart,
                    plan.HorizonEnd,
                    bucketCount = bucketStarts.Count,
                    plannedOrderCount = plannedOrders.Count,
                    purchaseSuggestionCount = purchaseOrders.Count,
                    warningCodes = plan.WarningCodes,
                    plannedOrders = plannedOrders.Select(order => new
                    {
                        plannedOrderId = order.Id,
                        order.ItemId,
                        order.Quantity,
                        order.Uom,
                        order.NeedDate,
                        order.PeggedDemandDocument,
                        order.Action,
                        order.Status,
                        order.ProductionModel,
                        order.DefinitionRevisionId,
                        definitionRevisionIds = PlannedOrderQueries.DefinitionRevisionIds(order)
                    })
                },
                now,
                correlationId));

        foreach (var order in purchaseOrders)
        {
            var eventId = Guid.NewGuid();

            OutboxWriter<OutboxMessage>.Add(
                database,
                OutboxWriter<OutboxMessage>.Create(
                    tenantId,
                    eventId,
                    "PurchaseRequisitionSuggested",
                    new
                    {
                        eventId,
                        tenantId,
                        occurredAt = now,
                        legalEntityId = body.LegalEntityId,
                        materialPlanId = plan.Id,
                        suggestionId = order.Id,
                        plannedOrderId = order.Id,
                        order.ItemId,
                        quantity = order.Quantity,
                        uom = order.Uom,
                        needDate = order.NeedDate,
                        sourceDemandReference = order.PeggedDemandDocument,
                        planningRunKey = runKey
                    },
                    now,
                    correlationId));
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var concurrent = await database.MaterialPlans
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId
                        && x.LegalEntityId == body.LegalEntityId
                        && x.RunKey == runKey,
                    cancellationToken);

            if (concurrent is null
                || concurrent.HorizonStart != horizonStart
                || concurrent.HorizonEnd != horizonEnd)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_PLANNING_RUN_CONFLICT,
                    "A concurrent run used the same key with a different horizon.",
                    new Dictionary<string, string> { ["runKey"] = runKey });
            }

            return Results.Ok(await MaterialPlanQueries.ViewAsync(database, tenantId, concurrent.Id, cancellationToken));
        }

        if (purchaseOrders.Count > 0)
        {
            var suggestionRequest = BuildSuggestionRequest(
                tenantId,
                body.LegalEntityId,
                session.UserId,
                plan,
                purchaseOrders);

            try
            {
                await purchaseSuggester.Suggest(suggestionRequest, cancellationToken);
                plan = await UpdateSuggestionOutcomeAsync(
                    database,
                    tenantId,
                    plan,
                    PurchaseSuggestionStatuses.Completed,
                    null,
                    null,
                    cancellationToken);
            }
            catch (Rejection rejection)
            {
                plan = await UpdateSuggestionOutcomeAsync(
                    database,
                    tenantId,
                    plan,
                    PurchaseSuggestionStatuses.Failed,
                    Truncate(rejection.Code, 64),
                    Truncate(rejection.Message, 500),
                    cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                plan = await UpdateSuggestionOutcomeAsync(
                    database,
                    tenantId,
                    plan,
                    PurchaseSuggestionStatuses.Failed,
                    PurchaseSuggestionStatuses.UnavailableCode,
                    "Procurement did not accept the purchase suggestion.",
                    cancellationToken);
            }
        }

        await auditTrail.Append(
            new AuditEntry("planned", "MaterialPlan", plan.Id, plan.LegalEntityId, null, new
            {
                plan.RunKey,
                plan.HorizonStart,
                plan.HorizonEnd,
                plannedOrderCount = plannedOrders.Count,
                purchaseSuggestionCount = purchaseOrders.Count,
                plan.PurchaseSuggestionStatus,
                plan.PurchaseSuggestionFailureCode,
                warningCodes = plan.WarningCodes
            }),
            cancellationToken);

        context.SetVersionHeader(1);
        return Results.Created(
            $"/api/v1/material-plans/{plan.Id}",
            MaterialPlanQueries.View(plan, planLines, plannedOrders));
    }

    internal static async Task<IResult> RetryPurchaseSuggestions(
        Guid materialPlanId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IPurchaseRequisitionSuggester purchaseSuggester,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var plan = await MaterialPlanQueries.FindAsync(database, tenantId, materialPlanId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No material plan matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.PlanningRun, plan.LegalEntityId, cancellationToken);


        var plannedOrders = await PlannedOrderQueries.ListAsync(database, tenantId, materialPlanId, cancellationToken);
        var purchaseOrders = plannedOrders
            .Where(order => order.Action == MaterialPlanActions.Purchase
                && order.Status == PlannedOrderStatuses.Planned)
            .ToList();

        if (purchaseOrders.Count == 0)
        {
            if (!string.Equals(plan.PurchaseSuggestionStatus, PurchaseSuggestionStatuses.Completed, StringComparison.Ordinal))
            {
                plan = await UpdateSuggestionOutcomeAsync(
                    database,
                    tenantId,
                    plan,
                    PurchaseSuggestionStatuses.Completed,
                    null,
                    null,
                    cancellationToken);
            }

            return Results.Ok(await MaterialPlanQueries.ViewAsync(database, tenantId, materialPlanId, cancellationToken));
        }

        var suggestionRequest = BuildSuggestionRequest(
            tenantId,
            plan.LegalEntityId,
            session.UserId,
            plan,
            purchaseOrders);
        var status = PurchaseSuggestionStatuses.Completed;
        string? failureCode = null;
        string? failureMessage = null;

        try
        {
            await purchaseSuggester.Suggest(suggestionRequest, cancellationToken);
        }
        catch (Rejection rejection)
        {
            status = PurchaseSuggestionStatuses.Failed;
            failureCode = Truncate(rejection.Code, 64);
            failureMessage = Truncate(rejection.Message, 500);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            status = PurchaseSuggestionStatuses.Failed;
            failureCode = PurchaseSuggestionStatuses.UnavailableCode;
            failureMessage = "Procurement did not accept the purchase suggestion.";
        }

        plan = await UpdateSuggestionOutcomeAsync(
            database,
            tenantId,
            plan,
            status,
            failureCode,
            failureMessage,
            cancellationToken);

        await auditTrail.Append(
            new AuditEntry("purchase_suggestions_retried", "MaterialPlan", plan.Id, plan.LegalEntityId, null, new
            {
                plan.PurchaseSuggestionStatus,
                plan.PurchaseSuggestionFailureCode,
                suggestionCount = purchaseOrders.Count
            }),
            cancellationToken);

        return Results.Ok(await MaterialPlanQueries.ViewAsync(database, tenantId, materialPlanId, cancellationToken));
    }

    internal static async Task<IResult> Get(
        Guid materialPlanId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var plan = await MaterialPlanQueries.FindAsync(
            database,
            session.RequiredTenantId,
            materialPlanId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No material plan matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.Read, plan.LegalEntityId, cancellationToken);

        return Results.Ok(await MaterialPlanQueries.ViewAsync(
            database,
            session.RequiredTenantId,
            plan.Id,
            cancellationToken));
    }

    private static PurchaseSuggestionRequest BuildSuggestionRequest(
        Guid tenantId,
        Guid legalEntityId,
        Guid requestedByUserId,
        MaterialPlan plan,
        IReadOnlyCollection<PlannedOrder> purchaseOrders) =>
        new(
            tenantId,
            legalEntityId,
            requestedByUserId,
            plan.Id,
            plan.RunKey,
            purchaseOrders
                .OrderBy(order => order.NeedDate)
                .ThenBy(order => order.ItemId)
                .ThenBy(order => order.Id)
                .Select(order => new PlannedPurchaseSuggestion(
                    order.Id,
                    order.ItemId,
                    order.Quantity,
                    order.Uom,
                    order.NeedDate,
                    order.PeggedDemandDocument,
                    PurchaseSuggestionKey(plan.Id, order.Id)))
                .ToList());

    private static string PurchaseSuggestionKey(Guid planId, Guid plannedOrderId) =>
        $"mrp:{planId:N}:{plannedOrderId:N}";

    private static async Task<MaterialPlan> UpdateSuggestionOutcomeAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        MaterialPlan plan,
        string status,
        string? failureCode,
        string? failureMessage,
        CancellationToken cancellationToken)
    {
        var updated = plan with
        {
            PurchaseSuggestionStatus = status,
            PurchaseSuggestionFailureCode = failureCode,
            PurchaseSuggestionFailureMessage = failureMessage
        };
        var tracked = await database.MaterialPlans
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == plan.Id, cancellationToken);

        if (tracked is not null)
        {
            database.Entry(tracked).CurrentValues.SetValues(updated);
            await database.SaveChangesAsync(cancellationToken);
        }

        return updated;
    }

    private static void AddDemand(
        Dictionary<(int Bucket, Guid ItemId), DemandAccumulator> demandBuckets,
        int bucketIndex,
        Guid itemId,
        decimal quantity,
        DateOnly needDate,
        IEnumerable<string> sources)
    {
        if (quantity <= 0m)
        {
            return;
        }

        var key = (bucketIndex, itemId);

        if (!demandBuckets.TryGetValue(key, out var accumulator))
        {
            accumulator = new DemandAccumulator(needDate);
            demandBuckets[key] = accumulator;
        }

        accumulator.Add(quantity, needDate, sources);
    }

    private static string? JoinPegs(IEnumerable<string> pegs)
    {
        var text = string.Join(
            ", ",
            pegs.Where(peg => !string.IsNullOrWhiteSpace(peg))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(peg => peg, StringComparer.Ordinal));

        return text.Length == 0 ? null : Truncate(text, 128);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static int BucketIndex(DateOnly date, IReadOnlyList<DateOnly> bucketStarts)
    {
        var index = 0;

        for (var candidate = 0; candidate < bucketStarts.Count; candidate++)
        {
            if (bucketStarts[candidate] <= date)
            {
                index = candidate;
                continue;
            }

            break;
        }

        return index;
    }
}
