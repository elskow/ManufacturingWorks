using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionOrderLifecycle
{
    internal static async Task<IResult> Release(
        Guid productionOrderId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IFacilityDirectory facilities,
        IItemCatalog items,
        IStockReservations reservations,
        IStockAvailabilityReader availability,
        IInventorySettingsReader inventorySettings,
        IWarehouseDirectory warehouses,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        IHttpContextAccessor httpContextAccessor,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var materialRequest = string.Equals(
            request.Query["materialRequest"],
            "true",
            StringComparison.OrdinalIgnoreCase);
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderRelease, order.LegalEntityId, cancellationToken);
        request.RequireVersion(order.Version);

        if (order.Status is ProductionOrderStatuses.Released or ProductionOrderStatuses.InProgress or ProductionOrderStatuses.OnHold)
        {
            context.SetVersionHeader(order.Version);
            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
        }

        if (!string.Equals(order.Status, ProductionOrderStatuses.Planned, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {order.Status} cannot be released.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var revision = await ProductionDefinitionQueries.LockRevisionAsync(
                database,
                tenantId,
                order.DefinitionId,
                order.DefinitionRevisionId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.MANUFACTURING_RELEASE_VALIDATION_FAILED,
                "The pinned definition revision does not exist.",
                new Dictionary<string, string> { ["revision"] = "Not found." });

        var routingRevisionId = order.RoutingRevisionId ?? order.DefinitionRevisionId;
        var routingRevision = routingRevisionId == revision.Id
            ? revision
            : await ProductionDefinitionQueries.LockRevisionAsync(
                database,
                tenantId,
                order.DefinitionId,
                routingRevisionId,
                cancellationToken);

        var definition = await database.ProductionDefinitions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == revision.DefinitionId,
                cancellationToken);

        var lines = await database.BomLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == revision.Id)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

        var routing = routingRevision is null
            ? new List<RoutingOperation>()
            : await database.RoutingOperations
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.RevisionId == routingRevision.Id)
                .OrderBy(x => x.Sequence)
                .ToListAsync(cancellationToken);

        HashSet<int>? selectedReworkSequences = order.ReworkOperationSequences is { Length: > 0 }
            ? order.ReworkOperationSequences.ToHashSet()
            : null;
        List<int> missingReworkSequences = selectedReworkSequences is null
            ? []
            : selectedReworkSequences
                .Where(sequence => routing.All(operation => operation.Sequence != sequence))
                .OrderBy(sequence => sequence)
                .ToList();

        if (selectedReworkSequences is not null)
        {
            routing = routing
                .Where(operation => selectedReworkSequences.Contains(operation.Sequence))
                .ToList();
        }

        var routingWorkCenterIds = routing.Select(x => x.WorkCenterId).Distinct().ToList();
        var routingWorkCenters = routingWorkCenterIds.Count == 0
            ? []
            : await database.WorkCenters
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && routingWorkCenterIds.Contains(x.Id))
                .ToListAsync(cancellationToken);

        var checks = new Dictionary<string, string>(StringComparer.Ordinal);
        var revisionEffectivity = new Dictionary<string, string>(StringComparer.Ordinal);
        if (missingReworkSequences.Count > 0)
        {
            checks["operations.sequence"] = $"unknown operation sequences: {string.Join(", ", missingReworkSequences)}";
        }

        var isRework = order.ParentProductionOrderId is not null || order.ParentLotId is not null;

        var existingMaterials = isRework
            ? await ProductionOrderQueries.LockMaterialsAsync(database, tenantId, order.Id, cancellationToken)
            : new List<ProductionOrderMaterial>();
        var itemSnapshots = new Dictionary<Guid, ItemSnapshot>();
        var settingsByItem = new Dictionary<Guid, ItemCompanySettings>();

        var facility = await facilities.Find(order.FacilityId, cancellationToken);

        if (facility is null || facility.LegalEntityId != order.LegalEntityId || !facility.IsActive)
        {
            checks["facility"] = "facility is missing, inactive, or outside the order's legal entity";
        }

        foreach (var operation in routing)
        {
            var workCenter = routingWorkCenters.FirstOrDefault(x => x.Id == operation.WorkCenterId);

            if (workCenter is null
                || !string.Equals(workCenter.Status, DefinitionStatuses.Active, StringComparison.Ordinal)
                || workCenter.LegalEntityId != order.LegalEntityId)
            {
                checks[$"operations.{operation.Sequence}.workCenterId"] = "work center outside the order's legal entity or inactive";
            }
        }

        if (definition is null)
        {
            checks["definition"] = "definition does not exist";
        }
        else
        {
            if (!string.Equals(definition.Status, DefinitionStatuses.Active, StringComparison.Ordinal))
            {
                checks["definition"] = "definition is inactive";
            }

            if (!string.Equals(revision.Status, RevisionStatuses.Active, StringComparison.Ordinal))
            {
                checks["revision"] = "revision is not active";
            }

            if (routingRevision is null)
            {
                checks["routingRevision"] = "routing revision does not exist";
            }
            else if (!string.Equals(routingRevision.Status, RevisionStatuses.Active, StringComparison.Ordinal))
            {
                checks["routingRevision"] = "routing revision is not active";
            }

            if (!string.Equals(definition.ProductionModel, order.ProductionModel, StringComparison.Ordinal))
            {
                checks["model"] = "production model differs from the definition";
            }

            if (definition.ItemId != order.OutputItemId)
            {
                checks["item"] = "output item differs from the definition item";
            }

            if (definition.LegalEntityId is { } scoped && scoped != order.LegalEntityId)
            {
                checks["legalEntity"] = "definition belongs to another legal entity";
            }
        }

        if (order.PlannedStart > order.PlannedFinish)
        {
            checks["dates"] = "plannedStart is later than plannedFinish";
        }

        var isProcessModel = string.Equals(order.ProductionModel, ProductionModels.Process, StringComparison.Ordinal);
        RevisionEffectivity.AddFailure(
            revisionEffectivity,
            isProcessModel ? "definitionRevisionIds.formulaRevisionId" : "definitionRevisionIds.bomRevisionId",
            revision,
            order.PlannedStart);

        if (!isProcessModel && routingRevision is not null)
        {
            RevisionEffectivity.AddFailure(
                revisionEffectivity,
                "definitionRevisionIds.routingRevisionId",
                routingRevision,
                order.PlannedStart);
        }

        if (lines.Count == 0)
        {
            checks["materials"] = "revision carries no component lines";
        }

        if (routing.Count == 0)
        {
            checks["operations"] = "revision carries no routing operations";
        }

        var inputLines = lines
            .Where(x => string.Equals(x.LineType, DefinitionLineTypes.Input, StringComparison.Ordinal))
            .ToList();

        ProductionOrderMaterial? reworkRequirement = null;

        if (isRework)
        {
            reworkRequirement = existingMaterials.Count > 0
                ? existingMaterials.OrderBy(x => x.LineNumber).First()
                : new ProductionOrderMaterial
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    ProductionOrderId = order.Id,
                    LineNumber = 1,
                    BomLineId = null,
                    ItemId = order.OutputItemId,
                    RequiredQuantity = order.PlannedQuantity,
                    IssuedQuantity = 0,
                    ConsumedQuantity = 0,
                    OverConsumedQuantity = 0,
                    Uom = order.Uom,
                    ScrapFactor = 0,
                    IssuePolicy = IssuePolicies.Manual,
                    ReservationId = null,
                    RequiredDate = order.PlannedStart,
                };

            var requirements = existingMaterials.Count > 0
                ? existingMaterials
                : new List<ProductionOrderMaterial> { reworkRequirement! };

            foreach (var line in requirements)
            {
                if (line.RequiredQuantity <= 0m)
                {
                    checks[$"materials.{line.LineNumber}.quantity"] = "required quantity is not positive";
                    continue;
                }

                try
                {
                    var item = await items.Get(tenantId, line.ItemId, cancellationToken);
                    var settings = await items.GetCompanySettings(tenantId, line.ItemId, order.LegalEntityId, cancellationToken);
                    itemSnapshots[line.ItemId] = item;
                    settingsByItem[line.ItemId] = settings;

                    if (!item.IsActive)
                    {
                        checks[$"materials.{line.LineNumber}.itemId"] = "item is inactive";
                    }

                    if (!settings.StockManaged)
                    {
                        checks[$"materials.{line.LineNumber}.stockManaged"] = "item is not stock managed";
                    }

                    if (item.Tracking.SerialTracked && line.RequiredQuantity != 1m)
                    {
                        checks[$"materials.{line.LineNumber}.quantity"] = "a serial-tracked requirement must be 1.000000";
                    }
                }
                catch (Rejection rejection) when (rejection.Code is "PLATFORM_RESOURCE_NOT_FOUND" or "MASTERDATA_ITEM_SETTINGS_MISSING")
                {
                    checks[$"materials.{line.LineNumber}.settings"] = rejection.Message;
                }
            }
        }
        else
        {
            if (inputLines.Count == 0)
            {
                checks["materials"] = "revision carries no component lines";
            }

            foreach (var line in inputLines)
            {
                var required = RequiredQuantity(order, line);

                if (required <= 0)
                {
                    checks[$"materials.{line.LineNumber}.quantity"] = "scaled quantity is not positive";
                    continue;
                }

                try
                {
                    var item = await items.Get(tenantId, line.ItemId, cancellationToken);
                    var settings = await items.GetCompanySettings(tenantId, line.ItemId, order.LegalEntityId, cancellationToken);
                    itemSnapshots[line.ItemId] = item;
                    settingsByItem[line.ItemId] = settings;

                    if (!item.IsActive)
                    {
                        checks[$"materials.{line.LineNumber}.itemId"] = "item is inactive";
                    }

                    if (!settings.StockManaged)
                    {
                        checks[$"materials.{line.LineNumber}.stockManaged"] = "item is not stock managed";
                    }

                    if (item.Tracking.SerialTracked && required != 1m)
                    {
                        checks[$"materials.{line.LineNumber}.quantity"] = "a serial-tracked requirement must be 1.000000";
                    }
                }
                catch (Rejection rejection) when (rejection.Code is "PLATFORM_RESOURCE_NOT_FOUND" or "MASTERDATA_ITEM_SETTINGS_MISSING")
                {
                    checks[$"materials.{line.LineNumber}.settings"] = rejection.Message;
                }
            }
        }

        try
        {
            var outputItem = await items.Get(tenantId, order.OutputItemId, cancellationToken);
            var outputSettings = await items.GetCompanySettings(tenantId, order.OutputItemId, order.LegalEntityId, cancellationToken);

            if (!outputItem.IsActive)
            {
                checks["output.itemId"] = "output item is inactive";
            }

            if (!outputSettings.StockManaged)
            {
                checks["output.stockManaged"] = "output item is not stock managed";
            }
        }
        catch (Rejection rejection) when (rejection.Code is "PLATFORM_RESOURCE_NOT_FOUND" or "MASTERDATA_ITEM_SETTINGS_MISSING")
        {
            checks["output.settings"] = rejection.Message;
        }

        if (checks.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_RELEASE_VALIDATION_FAILED,
                $"Release validation failed: {string.Join(", ", checks.Keys)}.",
                checks.ToDictionary(x => x.Key, x => x.Value));
        }

        if (revisionEffectivity.Count > 0)
        {
            throw new Rejection(
                ManufacturingRejectionCodes.RevisionNotEffective,
                "The pinned definition revisions are not effective on the planned start date.",
                revisionEffectivity);
        }

        var materials = isRework
            ? existingMaterials.Count > 0
                ? existingMaterials
                : new List<ProductionOrderMaterial> { reworkRequirement! }
            : inputLines
                .Select((line, index) => new ProductionOrderMaterial
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    ProductionOrderId = order.Id,
                    LineNumber = index + 1,
                    BomLineId = line.Id,
                    ItemId = line.ItemId,
                    RequiredQuantity = RequiredQuantity(order, line),
                    IssuedQuantity = 0,
                    ConsumedQuantity = 0,
                    OverConsumedQuantity = 0,
                    Uom = line.Uom,
                    ScrapFactor = line.ScrapFactor,
                    IssuePolicy = line.IssuePolicy,
                    ReservationId = null,
                    RequiredDate = order.PlannedStart,
                })
                .ToList();

        static StockAvailability? PreferredRow(IEnumerable<StockAvailability> rows, decimal required) =>
            rows.OrderByDescending(x => x.Available >= required)
                .ThenByDescending(x => x.Available)
                .ThenBy(x => x.WarehouseId)
                .ThenBy(x => x.StorageLocationId)
                .ThenBy(x => x.LotId)
                .ThenBy(x => x.SerialId)
                .FirstOrDefault();

        var availabilityRows = await availability.GetMany(
            order.LegalEntityId,
            materials.Select(x => x.ItemId).Distinct().ToList(),
            cancellationToken);
        var expiresAt = now.AddDays(
            (await inventorySettings.Get(tenantId, order.LegalEntityId, cancellationToken)).ReservationExpiryDays);
        var demand = ProductionStockResolution.OrderDemand(order) with { Version = order.Version + 1 };
        var reservationPlans = new List<(ProductionOrderMaterial Material, ReservationRequest Request, decimal Available)>();

        foreach (var material in materials)
        {
            var item = itemSnapshots[material.ItemId];
            var settings = settingsByItem[material.ItemId];
            var field = $"materials.{material.LineNumber}";
            var isParentRequirement = isRework
                && material.BomLineId is null
                && order.ParentLotId is not null
                && material.ItemId == order.OutputItemId;
            var itemRows = availabilityRows.Where(x => x.ItemId == material.ItemId).ToList();

            if (isParentRequirement)
            {
                itemRows = itemRows.Where(x => x.LotId == order.ParentLotId).ToList();
            }

            Guid warehouseId;
            Guid locationId;
            Guid? lotId = null;
            Guid? serialId = null;
            var selectedParentRow = isParentRequirement
                ? PreferredRow(itemRows, material.RequiredQuantity)
                : null;

            if (selectedParentRow is not null)
            {
                warehouseId = selectedParentRow.WarehouseId;
                locationId = selectedParentRow.StorageLocationId;
                lotId = order.ParentLotId;
                serialId = selectedParentRow.SerialId;
            }
            else if (settings.DefaultWarehouseId is { } defaultWarehouse && defaultWarehouse != Guid.Empty)
            {
                warehouseId = defaultWarehouse;

                try
                {
                    locationId = await ProductionStockResolution.ResolveLocationAsync(
                        warehouses,
                        order.LegalEntityId,
                        warehouseId,
                        settings.DefaultStorageLocationId,
                        field,
                        cancellationToken);
                }
                catch (Rejection rejection) when (rejection.Code is
                    RejectionCodes.INVENTORY_LOCATION_INVALID
                    or RejectionCodes.INVENTORY_WAREHOUSE_ENTITY_MISMATCH
                    or RejectionCodes.INVENTORY_LOCATION_WAREHOUSE_MISMATCH)
                {
                    var fields = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (rejection.Fields is not null)
                    {
                        foreach (var pair in rejection.Fields)
                        {
                            fields[pair.Key] = pair.Value;
                        }
                    }
                    if (fields.Count == 0)
                    {
                        fields[$"{field}.warehouseId"] = rejection.Message;
                    }
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_RELEASE_VALIDATION_FAILED,
                        $"Release validation failed: {rejection.Message}",
                        fields);
                }

                var choiceRows = itemRows
                    .Where(x => x.WarehouseId == warehouseId && x.StorageLocationId == locationId)
                    .ToList();

                if (isParentRequirement)
                {
                    lotId = order.ParentLotId;
                    if (item.Tracking.SerialTracked)
                    {
                        var row = PreferredRow(choiceRows.Where(x => x.SerialId is not null), material.RequiredQuantity);
                        serialId = row?.SerialId;
                    }
                }
                else if (item.Tracking.SerialTracked)
                {
                    var row = PreferredRow(choiceRows.Where(x => x.SerialId is not null), material.RequiredQuantity);
                    serialId = row?.SerialId;
                    lotId = row?.LotId;
                }
                else if (item.Tracking.LotTracked)
                {
                    var row = PreferredRow(choiceRows.Where(x => x.LotId is not null), material.RequiredQuantity);
                    lotId = row?.LotId;
                    serialId = row?.SerialId;
                }
            }
            else
            {
                var selected = item.Tracking.SerialTracked
                    ? PreferredRow(itemRows.Where(x => x.SerialId is not null), material.RequiredQuantity)
                        ?? PreferredRow(itemRows, material.RequiredQuantity)
                    : item.Tracking.LotTracked
                        ? PreferredRow(itemRows.Where(x => x.LotId is not null), material.RequiredQuantity)
                            ?? PreferredRow(itemRows, material.RequiredQuantity)
                        : PreferredRow(itemRows, material.RequiredQuantity);

                if (selected is not null)
                {
                    warehouseId = selected.WarehouseId;
                    locationId = selected.StorageLocationId;
                    lotId = selected.LotId;
                    serialId = selected.SerialId;
                }
                else
                {
                    var fallback = await warehouses.FindDefault(order.LegalEntityId, order.FacilityId, cancellationToken);

                    if (fallback is null)
                    {
                        throw new Rejection(
                            RejectionCodes.MANUFACTURING_RELEASE_VALIDATION_FAILED,
                            "Release validation failed: material warehouse or default storage location is missing.",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                [$"{field}.warehouseId"] = "No warehouse or default storage location is available.",
                            });
                    }

                    if (fallback.DefaultStorageLocationId is not { } defaultLocation)
                    {
                        throw new Rejection(
                            RejectionCodes.MANUFACTURING_RELEASE_VALIDATION_FAILED,
                            "Release validation failed: material warehouse or default storage location is missing.",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                [$"{field}.storageLocationId"] = "No default storage location is available.",
                            });
                    }

                    warehouseId = fallback.WarehouseId;
                    locationId = defaultLocation;
                }

                if (isParentRequirement)
                {
                    lotId = order.ParentLotId;
                }
            }

            var available = Amounts.RoundQuantity(availabilityRows
                .Where(x => x.ItemId == material.ItemId
                    && x.WarehouseId == warehouseId
                    && x.StorageLocationId == locationId
                    && x.LotId == lotId
                    && x.SerialId == serialId)
                .Sum(x => x.Available));
            var reservationRequest = new ReservationRequest(
                $"manufacturing-reserve:{order.Id:N}:{material.Id:N}:{order.Version}",
                order.LegalEntityId,
                material.ItemId,
                warehouseId,
                locationId,
                material.RequiredQuantity,
                material.Uom,
                demand,
                expiresAt,
                lotId,
                serialId);
            reservationPlans.Add((material, reservationRequest, available));
        }

        var trackingChecks = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var plan in reservationPlans)
        {
            var item = itemSnapshots[plan.Material.ItemId];
            var missingTracking = (item.Tracking.SerialTracked && plan.Request.SerialId is null)
                ? RejectionCodes.INVENTORY_SERIAL_REQUIRED
                : (item.Tracking.LotTracked && plan.Request.LotId is null)
                    ? RejectionCodes.INVENTORY_LOT_REQUIRED
                    : null;

            if (missingTracking is null || materialRequest)
            {
                continue;
            }

            var shortage = Amounts.RoundQuantity(Math.Max(0m, plan.Material.RequiredQuantity - plan.Available));
            trackingChecks[$"materials.{plan.Material.LineNumber}.shortage"] =
                $"requested {Format.QuantityValue(plan.Material.RequiredQuantity)} {plan.Material.Uom}, available {Format.QuantityValue(plan.Available)} {plan.Material.Uom}, shortage {Format.QuantityValue(shortage)} {plan.Material.Uom} ({missingTracking})";
        }

        if (trackingChecks.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_RELEASE_VALIDATION_FAILED,
                $"Release validation failed: {string.Join(", ", trackingChecks.Keys)}.",
                trackingChecks);
        }

        var requests = reservationPlans.Select(x => x.Request).ToList();
        IReadOnlyList<ReservationOutcome> outcomes;

        try
        {
            outcomes = await reservations.ReserveMany(requests, cancellationToken);
        }
        catch (Rejection rejection)
        {
            var activeReservations = await reservations.GetActiveByDemand(tenantId, demand, cancellationToken);
            foreach (var active in activeReservations)
            {
                await reservations.Release(active.ReservationId, cancellationToken);
            }

            var fields = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["reservations"] = $"{rejection.Code}: {rejection.Message}",
            };
            if (rejection.Fields is not null)
            {
                foreach (var pair in rejection.Fields)
                {
                    fields[$"reservations.{pair.Key}"] = pair.Value;
                }
            }

            throw new Rejection(
                RejectionCodes.MANUFACTURING_RELEASE_VALIDATION_FAILED,
                $"Release validation failed: {rejection.Message}",
                fields);
        }

        var shortageChecks = new Dictionary<string, string>(StringComparer.Ordinal);
        var createdReservationIds = new List<Guid>();
        var updatedMaterials = new List<ProductionOrderMaterial>(materials.Count);

        for (var index = 0; index < materials.Count; index++)
        {
            var plan = reservationPlans[index];
            var outcome = outcomes[index];

            if (outcome.Reservation is { } reservation)
            {
                createdReservationIds.Add(reservation.ReservationId);
                updatedMaterials.Add(plan.Material with { ReservationId = reservation.ReservationId });
            }
            else if (materialRequest)
            {
                updatedMaterials.Add(plan.Material);
            }
            else
            {
                var shortage = Amounts.RoundQuantity(Math.Max(0m, plan.Material.RequiredQuantity - plan.Available));
                shortageChecks[$"materials.{plan.Material.LineNumber}.shortage"] =
                    $"requested {Format.QuantityValue(plan.Material.RequiredQuantity)} {plan.Material.Uom}, available {Format.QuantityValue(plan.Available)} {plan.Material.Uom}, shortage {Format.QuantityValue(shortage)} {plan.Material.Uom} ({outcome.RejectionCode ?? RejectionCodes.INVENTORY_INSUFFICIENT_AVAILABLE})";
            }
        }

        if (shortageChecks.Count > 0)
        {
            foreach (var reservationId in createdReservationIds)
            {
                await reservations.Release(reservationId, cancellationToken);
            }

            throw new Rejection(
                RejectionCodes.MANUFACTURING_RELEASE_VALIDATION_FAILED,
                $"Release validation failed: {string.Join(", ", shortageChecks.Keys)}.",
                shortageChecks);
        }

        var existingMaterialById = existingMaterials.ToDictionary(x => x.Id);
        var newMaterials = new List<ProductionOrderMaterial>();

        foreach (var material in updatedMaterials)
        {
            if (existingMaterialById.TryGetValue(material.Id, out var existingMaterial))
            {
                database.Entry(existingMaterial).CurrentValues.SetValues(material);
            }
            else
            {
                newMaterials.Add(material);
            }
        }

        var operations = routing
            .Select(operation => new ProductionOrderOperation
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ProductionOrderId = order.Id,
                Sequence = operation.Sequence,
                WorkCenterId = operation.WorkCenterId,
                SetupMinutes = operation.SetupMinutes,
                RunTimeMinutesPerUnit = operation.RunTimeMinutesPerUnit,
                PlannedQuantity = order.PlannedQuantity,
                StartedQuantity = 0,
                CompletedQuantity = 0,
                RejectedQuantity = 0,
                Status = OperationStatuses.Pending,
                StartedAt = null,
                CompletedAt = null,
                OperatorUserId = null,
            })
            .ToList();

        var snapshot = ProductionDefinitionSnapshots.WithModel(
            ParseSnapshot(definition!, revision, lines, routing),
            order.ProductionModel);
        ProductionOrder updated;

        try
        {
            if (revision.LockedAt is null)
            {
                database.Entry(revision).CurrentValues.SetValues(revision with
                {
                    LockedAt = now,
                    Version = revision.Version + 1,
                    UpdatedAt = now,
                });
            }

            if (routingRevision is not null
                && routingRevision.Id != revision.Id
                && routingRevision.LockedAt is null)
            {
                database.Entry(routingRevision).CurrentValues.SetValues(routingRevision with
                {
                    LockedAt = now,
                    Version = routingRevision.Version + 1,
                    UpdatedAt = now,
                });
            }

            var resolvedRoutingRevisionId = string.Equals(order.ProductionModel, ProductionModels.Discrete, StringComparison.Ordinal)
                ? routingRevision?.Id ?? order.RoutingRevisionId
                : null;
            updated = order with
            {
                Version = order.Version + 1,
                Status = ProductionOrderStatuses.Released,
                RoutingRevisionId = resolvedRoutingRevisionId,
                DefinitionSnapshot = JsonSerializer.Serialize(snapshot, SnapshotJson),
                ReleasedAt = now,
                UpdatedAt = now,
            };

            database.Entry(order).CurrentValues.SetValues(updated);
            if (newMaterials.Count > 0)
            {
                database.ProductionOrderMaterials.AddRange(newMaterials);
            }
            database.ProductionOrderOperations.AddRange(operations);

            var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionOrderReleased",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    productionOrderId = order.Id,
                    order.OrderNumber,
                    order.LegalEntityId,
                    order.FacilityId,
                    order.OutputItemId,
                    order.PlannedQuantity,
                    order.Uom,
                    order.PlannedStart,
                    order.PlannedFinish,
                    definitionId = definition!.Id,
                    definitionRevisionId = revision.Id,
                    routingRevisionId = routingRevision?.Id,
                    revisionCode = revision.RevisionCode,
                    definitionRevisionIds = PlannedOrderQueries.DefinitionRevisionIds(
                        order.ProductionModel,
                        revision.Id,
                        routingRevision?.Id),
                    version = updated.Version,
                    materials = updatedMaterials.Select(x => new
                    {
                        x.ItemId,
                        x.RequiredQuantity,
                        x.Uom,
                        x.ReservationId,
                    }),
                    operations = operations.Select(x => new
                    {
                        x.Sequence,
                        x.WorkCenterId,
                        x.PlannedQuantity,
                    }),
                },
                now,
                correlationId));

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            foreach (var reservationId in createdReservationIds)
            {
                await reservations.Release(reservationId, cancellationToken);
            }

            throw;
        }

        await auditTrail.Append(
            new AuditEntry(
                "released",
                "ProductionOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    definitionRevisionId = revision.Id,
                    materialLines = updatedMaterials.Count,
                    reservationCount = createdReservationIds.Count,
                    operationCount = operations.Count,
                    materialRequest,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

}
