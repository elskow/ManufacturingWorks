using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Manufacturing;

internal static class MaterialPlanQueries
{
    internal static Task<MaterialPlan?> FindAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid planId,
        CancellationToken cancellationToken) =>
        database.MaterialPlans
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == planId, cancellationToken);

    internal static Task<List<MaterialPlanLine>> LinesAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid planId,
        CancellationToken cancellationToken) =>
        database.MaterialPlanLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PlanId == planId)
            .OrderBy(x => x.BucketStart)
            .ThenBy(x => x.ItemId)
            .ToListAsync(cancellationToken);

    internal static int BucketCount(DateOnly horizonStart, DateOnly horizonEnd)
    {
        var first = FirstBucketStart(horizonStart);
        var count = 0;

        for (var start = first; start <= horizonEnd; start = start.AddDays(7))
        {
            count++;
        }

        return count;
    }

    internal static DateOnly FirstBucketStart(DateOnly date)
    {
        var offset = ((int)DayOfWeek.Monday - (int)date.DayOfWeek + 7) % 7;
        return date.AddDays(offset);
    }

    internal static MaterialPlanView View(MaterialPlan plan, IEnumerable<MaterialPlanLine> lines) => new(
        plan.Id,
        plan.LegalEntityId,
        plan.RunKey,
        plan.HorizonStart,
        plan.HorizonEnd,
        BucketCount(plan.HorizonStart, plan.HorizonEnd),
        plan.Status,
        plan.PlannedOrderCount,
        plan.PurchaseSuggestionCount,
        plan.WarningCodes,
        plan.StartedAt,
        plan.CompletedAt,
        lines
            .OrderBy(x => x.BucketStart)
            .ThenBy(x => x.ItemId)
            .Select(line => new MaterialPlanLineView(
                line.Id,
                line.ItemId,
                line.BucketStart,
                line.BucketEnd,
                ManufacturingFormat.Quantity(line.DemandQuantity, line.Uom),
                ManufacturingFormat.Quantity(line.SupplyQuantity, line.Uom),
                ManufacturingFormat.Quantity(line.NetRequirement, line.Uom),
                line.Action,
                line.ProductionOrderId,
                line.SourceReference,
                line.NeedDate))
            .ToList());

    internal static async Task<MaterialPlanView> ViewAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid planId,
        CancellationToken cancellationToken)
    {
        var plan = await FindAsync(database, tenantId, planId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No material plan matches the identifier.");

        var lines = await LinesAsync(database, tenantId, planId, cancellationToken);
        return View(plan, lines);
    }
}

internal static class MaterialPlanningEndpoints
{
    private sealed record DemandEntry(Guid ItemId, decimal Quantity, DateOnly NeedDate, string Source);

    private sealed record SupplyEntry(Guid ItemId, decimal Quantity, DateOnly DueDate, string Source);

    internal static async Task<IResult> Create(
        CreateMaterialPlanRequest body,
        ManufacturingDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IServiceProvider services,
        ClaimsPrincipal principal,
        IHttpContextAccessor httpContextAccessor,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.OrderManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor);

        if (body.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var runKey = ManufacturingFormat.Text(body.RunKey, "runKey", 64, true);
        var horizonStart = ManufacturingFormat.EnsureDate(body.HorizonStart, "horizonStart");
        var horizonEnd = ManufacturingFormat.EnsureDate(body.HorizonEnd, "horizonEnd");

        if (horizonEnd < horizonStart)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "horizonEnd may not precede horizonStart.",
                new Dictionary<string, string> { ["horizonEnd"] = "On or after horizonStart." });
        }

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
                "MANUFACTURING_PLANNING_RUN_CONFLICT",
                "The run key was already used with a different horizon.",
                new Dictionary<string, string> { ["runKey"] = runKey });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ManufacturingFormat.EnsureActive(entity);

        var converter = services.GetService<IUomConverter>();
        var demand = new List<DemandEntry>();

        if (body.Demand is { Count: > 0 })
        {
            for (var index = 0; index < body.Demand.Count; index++)
            {
                var line = body.Demand[index];
                var item = await ManufacturingItems.EnsureItemAsync(items, line.ItemId, cancellationToken);
                var quantity = ManufacturingFormat.ParseQuantity(line.Quantity, $"demand.{index}.quantity");
                var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                    converter,
                    item,
                    quantity.Value,
                    quantity.Uom,
                    cancellationToken);
                var needDate = line.NeedDate ?? horizonStart;

                if (needDate > horizonEnd)
                {
                    continue;
                }

                demand.Add(new DemandEntry(
                    item.ItemId,
                    baseQuantity,
                    needDate < horizonStart ? horizonStart : needDate,
                    ManufacturingFormat.Text(line.SourceReference, $"demand.{index}.sourceReference", 128, false)));
            }
        }

        var supply = new List<SupplyEntry>();

        if (body.Supply is { Count: > 0 })
        {
            for (var index = 0; index < body.Supply.Count; index++)
            {
                var line = body.Supply[index];
                var item = await ManufacturingItems.EnsureItemAsync(items, line.ItemId, cancellationToken);
                var quantity = ManufacturingFormat.ParseQuantity(line.Quantity, $"supply.{index}.quantity");
                var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                    converter,
                    item,
                    quantity.Value,
                    quantity.Uom,
                    cancellationToken);
                var dueDate = line.DueDate ?? horizonStart;

                supply.Add(new SupplyEntry(
                    item.ItemId,
                    baseQuantity,
                    dueDate < horizonStart ? horizonStart : dueDate,
                    ManufacturingFormat.Text(line.SourceReference, $"supply.{index}.sourceReference", 128, false)));
            }
        }

        var openOrders = await database.ProductionOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == body.LegalEntityId
                && (x.Status == ProductionOrderStatuses.Planned
                    || x.Status == ProductionOrderStatuses.Released
                    || x.Status == ProductionOrderStatuses.InProgress))
            .ToListAsync(cancellationToken);

        var openOrderIds = openOrders.Select(x => x.Id).ToList();

        var openMaterials = openOrderIds.Count == 0
            ? []
            : await database.ProductionOrderMaterials
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && openOrderIds.Contains(x.ProductionOrderId))
                .ToListAsync(cancellationToken);

        foreach (var order in openOrders)
        {
            if (order.PlannedStart <= horizonEnd)
            {
                foreach (var material in openMaterials.Where(x => x.ProductionOrderId == order.Id))
                {
                    var remaining = ManufacturingFormat.RoundQuantity(
                        material.RequiredQuantity - material.ConsumedQuantity);

                    if (remaining <= 0)
                    {
                        continue;
                    }

                    demand.Add(new DemandEntry(
                        material.ItemId,
                        remaining,
                        order.PlannedStart < horizonStart ? horizonStart : order.PlannedStart,
                        order.OrderNumber));
                }
            }

            if (order.PlannedFinish <= horizonEnd)
            {
                var remaining = ManufacturingFormat.RoundQuantity(order.PlannedQuantity - order.OutputQuantity);

                if (remaining > 0)
                {
                    supply.Add(new SupplyEntry(
                        order.OutputItemId,
                        remaining,
                        order.PlannedFinish < horizonStart ? horizonStart : order.PlannedFinish,
                        order.OrderNumber));
                }
            }
        }

        var firstBucket = MaterialPlanQueries.FirstBucketStart(horizonStart);
        var bucketStarts = new List<DateOnly>();

        for (var start = firstBucket; start <= horizonEnd; start = start.AddDays(7))
        {
            bucketStarts.Add(start);
        }

        var demandByBucket = demand
            .GroupBy(x => x.ItemId)
            .ToDictionary(
                x => x.Key,
                x => x
                    .GroupBy(line => BucketIndex(line.NeedDate, bucketStarts))
                    .ToDictionary(
                        bucket => bucket.Key,
                        bucket => new
                        {
                            Quantity = ManufacturingFormat.RoundQuantity(bucket.Sum(line => line.Quantity)),
                            Source = Truncate(
                                string.Join(
                                    ", ",
                                    bucket
                                        .Select(line => line.Source)
                                        .Where(source => source.Length > 0)
                                        .Distinct()),
                                128),
                        }));

        var supplyByBucket = supply
            .Where(x => x.DueDate <= horizonEnd)
            .GroupBy(x => x.ItemId)
            .ToDictionary(
                x => x.Key,
                x => x
                    .GroupBy(line => BucketIndex(line.DueDate, bucketStarts))
                    .ToDictionary(
                        bucket => bucket.Key,
                        bucket => ManufacturingFormat.RoundQuantity(bucket.Sum(line => line.Quantity))));

        var itemIds = demand.Select(x => x.ItemId)
            .Concat(supply.Select(x => x.ItemId))
            .Distinct()
            .ToList();

        var onHand = new Dictionary<Guid, decimal>();
        var warnings = new List<string>();
        var availability = services.GetService<IStockAvailabilityReader>();

        if (availability is null && itemIds.Count > 0)
        {
            warnings.Add("MANUFACTURING_INVENTORY_UNAVAILABLE");
        }

        if (availability is not null)
        {
            foreach (var itemId in itemIds)
            {
                var rows = await availability.Get(
                    new StockAvailabilityQuery(body.LegalEntityId, itemId),
                    cancellationToken);

                onHand[itemId] = ManufacturingFormat.RoundQuantity(rows.Sum(x => x.Available));
            }
        }

        var definitions = await database.ProductionDefinitions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && itemIds.Contains(x.ItemId)
                && (x.LegalEntityId == null || x.LegalEntityId == body.LegalEntityId)
                && x.Status == DefinitionStatuses.Active)
            .ToListAsync(cancellationToken);

        var definitionIds = definitions.Select(x => x.Id).ToList();

        var activeRevisions = definitionIds.Count == 0
            ? []
            : await database.ProductionDefinitionRevisions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && definitionIds.Contains(x.DefinitionId)
                    && x.Status == RevisionStatuses.Active)
                .ToListAsync(cancellationToken);

        var planId = Guid.NewGuid();
        var planLines = new List<MaterialPlanLine>();
        var plannedOrders = new List<ProductionOrder>();
        var plannedOrderCount = 0;
        var purchaseSuggestionCount = 0;

        var ordered = demand
            .Select(x => x.ItemId)
            .Concat(supply.Select(x => x.ItemId))
            .Distinct()
            .OrderBy(x => x)
            .ToList();

        foreach (var itemId in ordered)
        {
            var itemBaseUom = (await items.Get(itemId, cancellationToken)).BaseUom;

            var buckets = demandByBucket.GetValueOrDefault(itemId);
            var itemSupply = supplyByBucket.GetValueOrDefault(itemId);
            var carry = onHand.GetValueOrDefault(itemId);

            for (var index = 0; index < bucketStarts.Count; index++)
            {
                var bucketStart = bucketStarts[index];
                var bucketEnd = bucketStart.AddDays(6);
                var demandEntry = buckets?.GetValueOrDefault(index);
                var demandQuantity = demandEntry?.Quantity ?? 0m;
                var supplyQuantity = ManufacturingFormat.RoundQuantity(
                    carry + (itemSupply?.GetValueOrDefault(index) ?? 0m));

                if (demandQuantity <= 0)
                {
                    carry = supplyQuantity;
                    continue;
                }

                var net = ManufacturingFormat.RoundQuantity(Math.Max(0m, demandQuantity - supplyQuantity));
                carry = ManufacturingFormat.RoundQuantity(Math.Max(0m, supplyQuantity - demandQuantity));

                if (net <= 0)
                {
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
                        NetRequirement = 0,
                        Uom = itemBaseUom,
                        Action = MaterialPlanActions.None,
                        ProductionOrderId = null,
                        SourceReference = demandEntry?.Source,
                        NeedDate = bucketEnd,
                    });

                    continue;
                }

                var definition = definitions
                    .Where(x => x.ItemId == itemId)
                    .OrderByDescending(x => x.LegalEntityId is not null)
                    .FirstOrDefault();

                if (definition is null)
                {
                    var suggestionId = Guid.NewGuid();

                    Outbox.Add(
                        database,
                        Outbox.Create(
                            tenantId,
                            suggestionId,
                            "PurchaseRequisitionSuggested",
                            new
                            {
                                eventId = suggestionId,
                                tenantId,
                                occurredAt = now,
                                legalEntityId = body.LegalEntityId,
                                suggestionId,
                                itemId,
                                quantity = net,
                                uom = itemBaseUom,
                                needDate = bucketEnd,
                                sourceDemandReference = demandEntry?.Source,
                                planningRunKey = runKey,
                            },
                            now,
                            correlationId));

                    purchaseSuggestionCount++;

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
                        Uom = itemBaseUom,
                        Action = MaterialPlanActions.Purchase,
                        ProductionOrderId = null,
                        SourceReference = demandEntry?.Source,
                        NeedDate = bucketEnd,
                    });

                    continue;
                }

                var revision = activeRevisions
                    .Where(x => x.DefinitionId == definition.Id)
                    .OrderByDescending(x => x.EffectiveFrom)
                    .FirstOrDefault();

                if (revision is null)
                {
                    if (!warnings.Contains("MANUFACTURING_REVISION_NOT_ACTIVE", StringComparer.Ordinal))
                    {
                        warnings.Add("MANUFACTURING_REVISION_NOT_ACTIVE");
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
                        Uom = itemBaseUom,
                        Action = MaterialPlanActions.None,
                        ProductionOrderId = null,
                        SourceReference = demandEntry?.Source,
                        NeedDate = bucketEnd,
                    });

                    continue;
                }

                if (definition.FacilityId is not { } facilityId || facilityId == Guid.Empty)
                {
                    if (!warnings.Contains("MANUFACTURING_FACILITY_MISSING", StringComparer.Ordinal))
                    {
                        warnings.Add("MANUFACTURING_FACILITY_MISSING");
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
                        Uom = itemBaseUom,
                        Action = MaterialPlanActions.None,
                        ProductionOrderId = null,
                        SourceReference = demandEntry?.Source,
                        NeedDate = bucketEnd,
                    });

                    continue;
                }

                var allocated = await numbering.Allocate(
                    new DocumentNumberRequest("Manufacturing", "production_order", body.LegalEntityId),
                    cancellationToken);

                var plannedOrder = new ProductionOrder
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    Version = 1,
                    OrderNumber = allocated.Value,
                    LegalEntityId = body.LegalEntityId,
                    FacilityId = facilityId,
                    OutputItemId = itemId,
                    PlannedQuantity = net,
                    Uom = itemBaseUom,
                    ProductionModel = definition.ProductionModel,
                    DefinitionId = definition.Id,
                    DefinitionRevisionId = revision.Id,
                    RevisionCode = revision.RevisionCode,
                    DefinitionSnapshot = null,
                    Status = ProductionOrderStatuses.Planned,
                    PlannedStart = bucketStart,
                    PlannedFinish = bucketEnd,
                    OutputQuantity = 0,
                    ScrapQuantity = 0,
                    LossQuantity = 0,
                    Yield = null,
                    ParentProductionOrderId = null,
                    ParentLotId = null,
                    OutputLotId = null,
                    CancellationReason = null,
                    MaterialPlanId = planId,
                    MaterialValue = 0,
                    LaborValue = 0,
                    MachineValue = 0,
                    OverheadValue = 0,
                    WipValue = 0,
                    VarianceValue = null,
                    Currency = entity.BaseCurrency,
                    PostingReference = null,
                    ReleasedAt = null,
                    CompletedAt = null,
                    ClosedAt = null,
                    CreatedBy = session.UserId,
                    CreatedAt = now,
                    UpdatedAt = now,
                };

                plannedOrders.Add(plannedOrder);
                plannedOrderCount++;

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
                    Uom = itemBaseUom,
                    Action = MaterialPlanActions.Produce,
                    ProductionOrderId = plannedOrder.Id,
                    SourceReference = demandEntry?.Source,
                    NeedDate = bucketEnd,
                });
            }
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
            PlannedOrderCount = plannedOrderCount,
            PurchaseSuggestionCount = purchaseSuggestionCount,
            WarningCodes = warnings.Distinct(StringComparer.Ordinal).ToArray(),
            CreatedBy = session.UserId,
            StartedAt = now,
            CompletedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.MaterialPlans.Add(plan);
        database.MaterialPlanLines.AddRange(planLines);
        database.ProductionOrders.AddRange(plannedOrders);

        var planEventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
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
                    plannedOrderCount,
                    purchaseSuggestionCount,
                    warningCodes = plan.WarningCodes,
                    plannedOrders = plannedOrders.Select(order => new
                    {
                        productionOrderId = order.Id,
                        order.OrderNumber,
                        order.OutputItemId,
                        order.PlannedQuantity,
                        order.Uom,
                        order.PlannedStart,
                        order.PlannedFinish,
                        definitionRevisionId = order.DefinitionRevisionId,
                        demandPeg = planLines
                            .First(line => line.ProductionOrderId == order.Id)
                            .SourceReference,
                    }),
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (ManufacturingErrors.IsUniqueViolation(exception))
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
                    "MANUFACTURING_PLANNING_RUN_CONFLICT",
                    "A concurrent run used the same key with a different horizon.",
                    new Dictionary<string, string> { ["runKey"] = runKey });
            }

            return Results.Ok(await MaterialPlanQueries.ViewAsync(database, tenantId, concurrent.Id, cancellationToken));
        }

        await ManufacturingAudit.AppendAsync(
            services,
            new AuditEntry("planned", "MaterialPlan", plan.Id, plan.LegalEntityId, null, new
            {
                plan.RunKey,
                plan.HorizonStart,
                plan.HorizonEnd,
                plannedOrderCount,
                purchaseSuggestionCount,
                warningCodes = plan.WarningCodes,
            }),
            cancellationToken);

        context.Response.Headers.ETag = "\"1\"";
        return Results.Created(
            $"/api/v1/material-plans/{plan.Id}",
            MaterialPlanQueries.View(plan, planLines));
    }

    internal static async Task<IResult> Get(
        Guid materialPlanId,
        ManufacturingDbContext database,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.Read);

        return Results.Ok(await MaterialPlanQueries.ViewAsync(
            database,
            session.RequiredTenantId,
            materialPlanId,
            cancellationToken));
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
