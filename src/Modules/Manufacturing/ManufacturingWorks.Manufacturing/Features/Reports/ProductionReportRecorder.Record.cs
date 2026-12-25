using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionReportRecorder
{
    private static async Task<ConsumptionStockPlan> ConsumeMaterialsAndPostStockAsync(
        ProductionReportCommand command,
        ReportInput input,
        ReportContext context,
        OutputScrapPlan plan,
        RecorderDependencies dependencies,
        CancellationToken cancellationToken)
    {
        var body = input.Body;
        var order = context.Order;
        var consumptionDrafts = new List<ConsumptionDraft>();
        var consumptionDraftByMaterial = new Dictionary<Guid, int>();

        if (input.ConsumptionPayloads.Count > 0)
        {
            for (var index = 0; index < input.ConsumptionPayloads.Count; index++)
            {
                var payload = input.ConsumptionPayloads[index];
                var field = $"consumptions.{index}";

                if (payload.OperationSequence is not { } sequence || sequence <= 0)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "Every consumption line requires an operation sequence.",
                        $"{field}.operationSequence",
                        "Required.");
                }

                if (!context.OperationBySequence.ContainsKey(sequence))
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                        "The consumption operation sequence does not belong to this production order.",
                        $"{field}.operationSequence",
                        sequence.ToString(CultureInfo.InvariantCulture));
                }

                var material = ProductionStockResolution.ResolveMaterialLine(
                    context.Materials,
                    payload.MaterialLineId,
                    payload.ItemId,
                    field);

                if (consumptionDraftByMaterial.ContainsKey(material.Id))
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "A material line appears twice in the consumption request.",
                        $"{field}.materialLineId",
                        "Duplicate.");
                }

                if (payload.WarehouseId == Guid.Empty || payload.StorageLocationId == Guid.Empty)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "A warehouse and a storage location are required on every consumption line.",
                        new Dictionary<string, string>
                        {
                            [$"{field}.warehouseId"] = "Required.",
                            [$"{field}.storageLocationId"] = "Required."
                        });
                }

                var quantity = ManufacturingFormat.ParseQuantity(payload.Quantity, $"{field}.quantity");
                var item = await ManufacturingItems.EnsureItemAsync(dependencies.Items, command.TenantId, material.ItemId, cancellationToken);
                var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                    dependencies.UomConverter,
                    command.TenantId,
                    item,
                    quantity.Value,
                    quantity.Uom,
                    cancellationToken);

                if (!string.Equals(item.BaseUom, material.Uom, StringComparison.OrdinalIgnoreCase))
                {
                    throw new Rejection(
                        RejectionCodes.MANUFACTURING_UOM_CONVERSION_MISSING,
                        $"The requirement is in {material.Uom} but the item base unit is {item.BaseUom}.",
                        $"{field}.uom",
                        material.Uom);
                }

                consumptionDraftByMaterial[material.Id] = consumptionDrafts.Count;
                consumptionDrafts.Add(new ConsumptionDraft(
                    material,
                    baseQuantity,
                    sequence,
                    payload.WarehouseId,
                    payload.StorageLocationId,
                    payload.LotId,
                    payload.SerialId,
                    string.IsNullOrWhiteSpace(payload.LotCode) ? null : payload.LotCode.Trim(),
                    string.IsNullOrWhiteSpace(payload.SerialCode) ? null : payload.SerialCode.Trim(),
                    payload.OverrideReason,
                    field));
            }
        }

        if (plan.Outputs.Count > 0)
        {
            var reportedOrderOutput = Amounts.RoundQuantity(plan.Outputs
                .Where(x => x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
            var cumulativeOutput = Amounts.RoundQuantity(order.OutputQuantity + reportedOrderOutput);
            var backflushSequence = body.OperationSequence
                ?? context.Operations.OrderBy(x => x.Sequence).Select(x => (int?)x.Sequence).FirstOrDefault();

            foreach (var material in context.Materials.Where(x => string.Equals(x.IssuePolicy, IssuePolicies.Backflush, StringComparison.Ordinal)))
            {
                var hasExplicit = consumptionDraftByMaterial.TryGetValue(material.Id, out var explicitIndex);
                var explicitQuantity = hasExplicit ? consumptionDrafts[explicitIndex].Quantity : 0m;
                var currentConsumed = Amounts.RoundQuantity(material.ConsumedQuantity + explicitQuantity);
                var target = order.PlannedQuantity > 0m
                    ? Amounts.RoundQuantity(material.RequiredQuantity * cumulativeOutput / order.PlannedQuantity)
                    : 0m;
                target = Math.Min(target, material.RequiredQuantity);
                var incremental = Amounts.RoundQuantity(target - currentConsumed);

                if (incremental <= 0m)
                {
                    continue;
                }

                if (hasExplicit)
                {
                    var existing = consumptionDrafts[explicitIndex];
                    consumptionDrafts[explicitIndex] = existing with
                    {
                        Quantity = Amounts.RoundQuantity(existing.Quantity + incremental)
                    };
                }
                else
                {
                    consumptionDraftByMaterial[material.Id] = consumptionDrafts.Count;
                    consumptionDrafts.Add(new ConsumptionDraft(
                        material,
                        incremental,
                        backflushSequence,
                        Guid.Empty,
                        Guid.Empty,
                        null,
                        null,
                        null,
                        null,
                        null,
                        $"materials.{material.LineNumber}"));
                }
            }
        }

        var preparedConsumptions = new List<PreparedMaterialConsumption>(consumptionDrafts.Count);
        StockMovement? consumptionMovement = null;
        var consumptionUnitCosts = new Dictionary<Guid, decimal?>();

        if (consumptionDrafts.Count > 0)
        {
            var activeReservations = (await dependencies.Reservations.GetActiveByDemand(
                    order.TenantId,
                    ProductionStockResolution.OrderDemand(order),
                    cancellationToken))
                .GroupBy(x => x.ReservationId)
                .ToDictionary(x => x.Key, x => x.First());

            foreach (var draft in consumptionDrafts)
            {
                ReservationDetail? activeReservation = null;
                if (draft.Material.ReservationId is { } reservationId
                    && activeReservations.TryGetValue(reservationId, out var detail))
                {
                    activeReservation = detail;
                }

                var backflush = string.Equals(draft.Material.IssuePolicy, IssuePolicies.Backflush, StringComparison.Ordinal);
                var movementQuantity = 0m;
                var enforceIssuedLimit = !backflush;

                if (backflush)
                {
                    var issuedAvailable = Amounts.RoundQuantity(Math.Max(0m, draft.Material.IssuedQuantity - draft.Material.ConsumedQuantity));
                    movementQuantity = Amounts.RoundQuantity(Math.Max(0m, draft.Quantity - issuedAvailable));
                }

                preparedConsumptions.Add(await ProductionStockResolution.PrepareConsumptionAsync(
                    order,
                    draft.Material,
                    draft.Quantity,
                    draft.Field,
                    draft.OperationSequence,
                    draft.WarehouseId,
                    draft.StorageLocationId,
                    draft.LotId,
                    draft.SerialId,
                    draft.LotCode,
                    draft.SerialCode,
                    draft.OverrideReason,
                    activeReservation,
                    dependencies.ScopeAuthorizer,
                    dependencies.Items,
                    dependencies.Warehouses,
                    dependencies.Tracking,
                    isIssue: false,
                    enforceIssuedLimit,
                    movementQuantity,
                    cancellationToken));
            }

            var stockLines = preparedConsumptions
                .SelectMany(x => x.MovementLines)
                .ToList();

            if (stockLines.Count > 0)
            {
                consumptionMovement = await dependencies.StockMovements.PostProductionIssue(
                    new StockMovementRequest(
                        $"production-consumption:{order.Id}:{context.ReportId}",
                        order.LegalEntityId,
                        new DocumentReference("Manufacturing", "production_order", order.Id)
                        {
                            DocumentNumber = order.OrderNumber,
                            Version = order.Version
                        },
                        stockLines),
                    cancellationToken);
            }

            if (consumptionMovement is not null)
            {
                var movementIndex = 0;

                foreach (var prepared in preparedConsumptions)
                {
                    var lineCount = prepared.MovementLines.Count;

                    if (lineCount > 0)
                    {
                        consumptionUnitCosts[prepared.Material.Id] = AverageUnitCost(
                            consumptionMovement,
                            movementIndex,
                            lineCount);
                    }

                    movementIndex += lineCount;
                }
            }
        }

        var outputUnitCosts = new Dictionary<Guid, decimal?>();
        StockMovement? movement = null;

        if (plan.Outputs.Count > 0)
        {
            var reversedReportIds = dependencies.Database.ProductionReportReversals
                .AsNoTracking()
                .Where(x => x.TenantId == command.TenantId && x.ProductionOrderId == order.Id)
                .Select(x => x.OriginalReportId);
            var priorConsumptions = await dependencies.Database.ProductionReportConsumptions
                .AsNoTracking()
                .Where(x => x.TenantId == command.TenantId
                    && x.ProductionOrderId == order.Id
                    && x.LotId != null
                    && !reversedReportIds.Contains(x.ReportId))
                .Select(x => new { LotId = x.LotId!.Value, x.Quantity, x.Uom })
                .ToListAsync(cancellationToken);
            var consumedByLot = new Dictionary<Guid, (decimal Quantity, string Uom)>();

            void AddLotConsumption(Guid lotId, decimal quantity, string uom)
            {
                if (quantity <= 0m)
                {
                    return;
                }

                if (consumedByLot.TryGetValue(lotId, out var existing))
                {
                    var resolvedUom = string.Equals(existing.Uom, uom, StringComparison.OrdinalIgnoreCase) ? existing.Uom : uom;
                    consumedByLot[lotId] = (Amounts.RoundQuantity(existing.Quantity + quantity), resolvedUom);
                    return;
                }

                consumedByLot[lotId] = (Amounts.RoundQuantity(quantity), uom);
            }

            foreach (var prior in priorConsumptions)
            {
                AddLotConsumption(prior.LotId, prior.Quantity, prior.Uom);
            }

            foreach (var prepared in preparedConsumptions)
            {
                if (prepared.LotId is { } consumedLotId)
                {
                    AddLotConsumption(consumedLotId, prepared.Quantity, prepared.Material.Uom);
                }
            }

            var parentLotConsumptions = consumedByLot.Count > 0
                ? consumedByLot
                    .OrderBy(x => x.Key)
                    .Select(x => new LotConsumption(x.Key, x.Value.Quantity, x.Value.Uom))
                    .ToList()
                : null;

            var priorReports = await dependencies.Database.ProductionReports
                .AsNoTracking()
                .Where(x => x.TenantId == command.TenantId
                    && x.ProductionOrderId == order.Id
                    && !reversedReportIds.Contains(x.Id))
                .ToListAsync(cancellationToken);

            var priorProductionReports = priorReports
                .Where(x => string.Equals(x.ReportType, ProductionReportTypes.Production, StringComparison.Ordinal))
                .ToList();

            var priorMaterialValue = Amounts.RoundMoney(
                priorReports
                    .Where(x => string.Equals(x.ReportType, ProductionReportTypes.MaterialIssue, StringComparison.Ordinal))
                    .Sum(x => x.MovementValue ?? 0m)
                + priorProductionReports.Sum(x => x.ConsumptionValue ?? 0m));

            var priorConversionValue = priorProductionReports
                .Sum(prior => ProductionCosts.Of(prior).Total);

            var currentConversion = ProductionCosts.Of(
                context.LaborMinutes,
                context.LaborRate,
                context.MachineMinutes,
                context.MachineRate,
                context.OverheadPercentage);

            var accumulatedWipValue = Amounts.RoundMoney(
                priorMaterialValue
                + (consumptionMovement?.TotalValue ?? 0m)
                + priorConversionValue
                + currentConversion.Total);

            var priorOutputs = await dependencies.Database.ProductionReportOutputs
                .AsNoTracking()
                .Where(x => x.TenantId == command.TenantId
                    && x.ProductionOrderId == order.Id
                    && !reversedReportIds.Contains(x.ReportId))
                .GroupBy(x => x.ItemId)
                .Select(group => new { ItemId = group.Key, Quantity = group.Sum(x => x.Quantity) })
                .ToListAsync(cancellationToken);

            var cumulativeOutputQuantityByItem = priorOutputs.ToDictionary(
                x => x.ItemId,
                x => Amounts.RoundQuantity(x.Quantity));

            foreach (var group in plan.Outputs.GroupBy(x => x.ItemId))
            {
                cumulativeOutputQuantityByItem[group.Key] = Amounts.RoundQuantity(
                    cumulativeOutputQuantityByItem.GetValueOrDefault(group.Key) + group.Sum(x => x.Quantity));
            }

            var allocationByItem = new Dictionary<Guid, decimal>();

            if (string.Equals(order.ProductionModel, ProductionModels.Discrete, StringComparison.Ordinal))
            {
                allocationByItem[order.OutputItemId] = 100m;
            }
            else
            {
                foreach (var group in context.Snapshot.Lines
                    .Where(x => string.Equals(x.LineType, DefinitionLineTypes.Output, StringComparison.Ordinal))
                    .GroupBy(x => x.ItemId))
                {
                    allocationByItem[group.Key] = group.Sum(x =>
                        ProductionAllocations.Effective(x.AllocationPercentage, x.OutputType));
                }
            }

            foreach (var itemId in plan.Outputs.Select(x => x.ItemId).Distinct())
            {
                if (!allocationByItem.ContainsKey(itemId))
                {
                    allocationByItem[itemId] = itemId == order.OutputItemId ? 100m : 0m;
                }
            }

            var allocatedValueByItem = new Dictionary<Guid, decimal>();

            foreach (var allocation in allocationByItem)
            {
                if (cumulativeOutputQuantityByItem.GetValueOrDefault(allocation.Key) <= 0m)
                {
                    continue;
                }

                allocatedValueByItem[allocation.Key] = Amounts.RoundMoney(
                    accumulatedWipValue * allocation.Value / 100m);
            }

            if (allocatedValueByItem.ContainsKey(order.OutputItemId))
            {
                var otherAllocatedValue = allocatedValueByItem
                    .Where(x => x.Key != order.OutputItemId)
                    .Sum(x => x.Value);
                allocatedValueByItem[order.OutputItemId] = Math.Max(0m,
                    Amounts.RoundMoney(accumulatedWipValue - otherAllocatedValue));
            }

            foreach (var allocation in allocatedValueByItem)
            {
                var cumulativeQuantity = cumulativeOutputQuantityByItem.GetValueOrDefault(allocation.Key);
                outputUnitCosts[allocation.Key] = cumulativeQuantity > 0m
                    ? Math.Round(allocation.Value / cumulativeQuantity, 6, MidpointRounding.AwayFromZero)
                    : null;
            }

            movement = await dependencies.StockMovements.PostProductionOutput(
                new StockMovementRequest(
                    $"production-output:{order.Id}:{context.ReportId}",
                    order.LegalEntityId,
                    new DocumentReference("Manufacturing", "production_order", order.Id)
                    {
                        DocumentNumber = order.OrderNumber,
                        Version = order.Version
                    },
                    plan.Outputs
                        .Select(x => new StockMovementLine(
                            x.ItemId,
                            x.Quantity,
                            x.Uom,
                            x.WarehouseId,
                            x.StorageLocationId,
                            outputUnitCosts.GetValueOrDefault(x.ItemId),
                            x.LotId,
                            x.SerialId,
                            parentLotConsumptions,
                            x.LotCode,
                            x.LotExpiresAt,
                            x.SerialCode))
                        .ToList()),
                cancellationToken);
        }

        return new ConsumptionStockPlan(
            preparedConsumptions,
            consumptionMovement,
            movement,
            consumptionUnitCosts,
            outputUnitCosts);
    }

    private static async Task<PersistedReport> PersistReportAndAccountingAsync(
        ProductionReportCommand command,
        ReportInput input,
        ReportContext context,
        OutputScrapPlan plan,
        ConsumptionStockPlan stock,
        RecorderDependencies dependencies,
        CancellationToken cancellationToken)
    {
        var order = context.Order;
        var report = new ProductionReport
        {
            Id = context.ReportId,
            TenantId = command.TenantId,
            ProductionOrderId = order.Id,
            ReportType = ProductionReportTypes.Production,
            ReportNumber = stock.Movement?.DocumentNumber ?? stock.ConsumptionMovement?.DocumentNumber,
            OperationSequence = input.Body.OperationSequence,
            WorkCenterId = context.ReportedOperation?.WorkCenterId,
            StartedQuantity = context.StartedQuantity,
            CompletedQuantity = context.CompletedQuantity,
            RejectedQuantity = context.RejectedQuantity,
            LaborMinutes = context.LaborMinutes,
            MachineMinutes = context.MachineMinutes,
            LaborRatePerHour = context.LaborRate,
            MachineRatePerHour = context.MachineRate,
            OverheadPercentage = context.OverheadPercentage,
            MovementValue = stock.Movement?.TotalValue,
            ConsumptionValue = stock.ConsumptionMovement?.TotalValue,
            Currency = stock.Movement?.Currency ?? stock.ConsumptionMovement?.Currency,
            ReportedBy = command.UserId,
            ReportedAt = input.ReportedAt,
            CreatedAt = command.Now
        };

        var consumptionRecords = new List<ProductionReportConsumption>(stock.PreparedConsumptions.Count);

        foreach (var entry in stock.PreparedConsumptions)
        {
            var material = entry.Material;

            consumptionRecords.Add(new ProductionReportConsumption
            {
                Id = Guid.NewGuid(),
                TenantId = command.TenantId,
                ReportId = report.Id,
                ProductionOrderId = order.Id,
                MaterialLineId = material.Id,
                OperationSequence = entry.OperationSequence,
                ItemId = material.ItemId,
                LotId = entry.LotId,
                SerialId = entry.SerialId,
                WarehouseId = entry.WarehouseId == Guid.Empty ? null : entry.WarehouseId,
                StorageLocationId = entry.StorageLocationId == Guid.Empty ? null : entry.StorageLocationId,
                Quantity = entry.Quantity,
                Uom = material.Uom,
                MovementQuantity = entry.IssuedQuantity,
                UnitCost = stock.ConsumptionUnitCosts.GetValueOrDefault(material.Id),
                PlannedQuantity = material.RequiredQuantity,
                OverConsumptionQuantity = entry.OverConsumption,
                OverrideReason = entry.OverrideReason,
                MovementReference = stock.ConsumptionMovement?.DocumentNumber ?? "",
                CreatedAt = command.Now
            });

            dependencies.Database.Entry(material).CurrentValues.SetValues(material with
            {
                IssuedQuantity = Amounts.RoundQuantity(material.IssuedQuantity + entry.IssuedQuantity),
                ConsumedQuantity = Amounts.RoundQuantity(material.ConsumedQuantity + entry.Quantity),
                OverConsumedQuantity = Amounts.RoundQuantity(
                    Math.Max(material.OverConsumedQuantity, entry.OverConsumption))
            });
        }

        var conversionValue = Amounts.RoundMoney(ProductionCosts.Of(report).Total);

        if (conversionValue > 0m)
        {
            try
            {
                await ProductionCosts.PostWipAbsorptionAsync(
                    dependencies.Accounting,
                    order,
                    report,
                    command.UserId,
                    command.CorrelationId,
                    context.BusinessDate,
                    cancellationToken);
            }
            catch (Rejection rejection)
            {
                throw new Rejection(
                    rejection.Code,
                    $"The production report WIP absorption could not be posted: {rejection.Message}");
            }
        }

        var outputRecords = new List<ProductionReportOutput>(plan.Outputs.Count);

        foreach (var pair in plan.Outputs.Select((output, index) => (output, index)))
        {
            var x = pair.output;
            var lotId = x.LotId;

            if (lotId is null && x.LotCode is not null)
            {
                var resolvedLot = await dependencies.Tracking.ResolveLot(
                    x.ItemId,
                    x.LotCode,
                    x.LotExpiresAt,
                    true,
                    cancellationToken);
                lotId = resolvedLot.Id;
            }

            var serialId = x.SerialId;

            if (serialId is null && x.SerialCode is not null)
            {
                var resolvedSerial = await dependencies.Tracking.ResolveSerial(
                    x.ItemId,
                    x.SerialCode,
                    lotId,
                    true,
                    cancellationToken);

                serialId = resolvedSerial.Id;
            }

            outputRecords.Add(new ProductionReportOutput
            {
                Id = Guid.NewGuid(),
                TenantId = command.TenantId,
                ReportId = context.ReportId,
                ProductionOrderId = order.Id,
                LineNumber = pair.index + 1,
                ItemId = x.ItemId,
                LotId = lotId,
                SerialId = serialId,
                WarehouseId = x.WarehouseId,
                StorageLocationId = x.StorageLocationId,
                Quantity = x.Quantity,
                Uom = x.Uom,
                UnitCost = stock.OutputUnitCosts.GetValueOrDefault(x.ItemId),
                PlannedOutputPercentage = x.PlannedOutputPercentage,
                YieldPercentage = x.YieldPercentage,
                QualityStatus = x.QualityStatus,
                MovementReference = stock.Movement?.DocumentNumber ?? "",
                CreatedAt = command.Now
            });
        }

        var outputQuantity = Amounts.RoundQuantity(
            plan.Outputs
                .Where(x => x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
        var scrapQuantity = Amounts.RoundQuantity(
            plan.ScrapRecords
                .Where(x => x.Kind == ScrapKinds.Scrap
                    && x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
        var lossQuantity = Amounts.RoundQuantity(
            plan.ScrapRecords
                .Where(x => x.Kind == ScrapKinds.Loss
                    && x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));

        var updatedOutputQuantity = Amounts.RoundQuantity(order.OutputQuantity + outputQuantity);

        var updated = order with
        {
            Version = order.Version + 1,
            Status = ProductionOrderStatuses.InProgress,
            OutputQuantity = updatedOutputQuantity,
            ScrapQuantity = Amounts.RoundQuantity(order.ScrapQuantity + scrapQuantity),
            LossQuantity = Amounts.RoundQuantity(order.LossQuantity + lossQuantity),
            OutputLotId = order.OutputLotId
                ?? outputRecords.FirstOrDefault(x => x.ItemId == order.OutputItemId && x.LotId is not null)?.LotId,
            Yield = outputQuantity > 0
                ? Math.Round(updatedOutputQuantity / order.PlannedQuantity, 4, MidpointRounding.AwayFromZero)
                : order.Yield,
            UpdatedAt = command.Now
        };

        dependencies.Database.Entry(order).CurrentValues.SetValues(updated);

        if (context.ReportedOperation is { } reportedOperation)
        {
            var completed = context.CompletedQuantity!.Value + context.RejectedQuantity!.Value >= order.PlannedQuantity;
            var status = completed
                ? OperationStatuses.Completed
                : OperationStatuses.InProgress;

            dependencies.Database.Entry(reportedOperation).CurrentValues.SetValues(reportedOperation with
            {
                StartedQuantity = context.StartedQuantity!.Value,
                CompletedQuantity = context.CompletedQuantity!.Value,
                RejectedQuantity = context.RejectedQuantity!.Value,
                Status = status,
                StartedAt = reportedOperation.StartedAt ?? input.ReportedAt,
                CompletedAt = completed
                    ? reportedOperation.CompletedAt ?? input.ReportedAt
                    : reportedOperation.CompletedAt,
                OperatorUserId = reportedOperation.OperatorUserId ?? command.UserId
            });
        }

        dependencies.Database.ProductionReports.Add(report);
        dependencies.Database.ProductionReportConsumptions.AddRange(consumptionRecords);
        dependencies.Database.ProductionReportOutputs.AddRange(outputRecords);
        dependencies.Database.ScrapRecords.AddRange(plan.ScrapRecords);
        ManufacturingIdempotency.Record(
            dependencies.Database,
            command.TenantId,
            "production_report",
            command.IdempotencyKey,
            report.Id,
            command.Now);

        return new PersistedReport(report, consumptionRecords, outputRecords, updated);
    }

    private static async Task<IResult> FinalizeOutboxAuditAndResponseAsync(
        ProductionReportCommand command,
        ReportContext context,
        OutputScrapPlan plan,
        ConsumptionStockPlan stock,
        PersistedReport persisted,
        IDbContextTransaction transaction,
        RecorderDependencies dependencies,
        CancellationToken cancellationToken)
    {
        var order = context.Order;
        var report = persisted.Report;

        ManufacturingOutbox.Publish(
            dependencies.Database,
            command.TenantId,
            "ProductionReportRecorded",
            eventId => new
            {
                eventId,
                tenantId = command.TenantId,
                occurredAt = command.Now,
                productionOrderId = order.Id,
                reportId = report.Id,
                reportType = report.ReportType,
                reportNumber = report.ReportNumber,
                operationSequence = report.OperationSequence,
                workCenterId = report.WorkCenterId,
                startedQuantity = context.StartedQuantity,
                completedQuantity = context.CompletedQuantity,
                rejectedQuantity = context.RejectedQuantity,
                reportedAtReason = context.ReportedAtReason,
                sequenceOverride = context.SequenceOverrideUsed
                    ? context.ProgressOverrideReason
                    : null,
                progressOverride = context.ProgressOverrideUsed
                    ? context.ProgressOverrideReason
                    : null,
                appliedRates = context.LaborRate is null
                    ? null
                    : new
                    {
                        laborRatePerHour = context.LaborRate,
                        machineRatePerHour = context.MachineRate,
                        overheadPercentage = context.OverheadPercentage,
                        currency = stock.Movement?.Currency ?? stock.ConsumptionMovement?.Currency ?? order.Currency
                    },
                consumptionValue = stock.ConsumptionMovement?.TotalValue,
                consumptions = persisted.ConsumptionRecords.Select(x => new
                {
                    x.ItemId,
                    x.MaterialLineId,
                    x.OperationSequence,
                    x.LotId,
                    x.Quantity,
                    x.Uom,
                    x.OverConsumptionQuantity,
                    x.OverrideReason
                }),
                outputs = persisted.OutputRecords.Select(x => new
                {
                    x.ItemId,
                    x.LotId,
                    x.SerialId,
                    x.Quantity,
                    x.Uom,
                    x.QualityStatus
                }),
                scrap = plan.ScrapRecords.Select(x => new
                {
                    x.ItemId,
                    x.Quantity,
                    x.Uom,
                    x.Kind,
                    x.ReasonCode,
                    x.OperationSequence
                })
            },
            command.Now,
            command.CorrelationId);

        if (persisted.ConsumptionRecords.Count > 0)
        {
            ManufacturingOutbox.Publish(
                dependencies.Database,
                command.TenantId,
                "MaterialConsumed",
                eventId => new
                {
                    eventId,
                    tenantId = command.TenantId,
                    occurredAt = command.Now,
                    productionOrderId = order.Id,
                    consumptionId = report.Id,
                    legalEntityId = order.LegalEntityId,
                    movementReference = stock.ConsumptionMovement?.DocumentNumber,
                    valuationAmount = stock.ConsumptionMovement?.TotalValue ?? 0m,
                    currency = stock.ConsumptionMovement?.Currency ?? order.Currency,
                    lines = persisted.ConsumptionRecords.Select(x => new
                    {
                        x.ItemId,
                        x.LotId,
                        x.Quantity,
                        x.Uom,
                        x.OperationSequence,
                        x.OverConsumptionQuantity
                    })
                },
                command.Now,
                command.CorrelationId);
        }

        if (stock.Movement is not null)
        {
            var movement = stock.Movement;

            ManufacturingOutbox.Publish(
                dependencies.Database,
                command.TenantId,
                "ProductionOutputRecorded",
                eventId => new
                {
                    eventId,
                    tenantId = command.TenantId,
                    occurredAt = command.Now,
                    legalEntityId = order.LegalEntityId,
                    productionOrderId = order.Id,
                    outputRecordId = report.Id,
                    stockPostingId = movement.PostingId,
                    movementReference = movement.DocumentNumber,
                    movementValue = movement.TotalValue,
                    currency = movement.Currency,
                    outputs = persisted.OutputRecords.Select(x => new
                    {
                        x.ItemId,
                        x.LotId,
                        x.SerialId,
                        x.Quantity,
                        x.Uom,
                        x.QualityStatus
                    })
                },
                command.Now,
                command.CorrelationId);
        }

        if (plan.ScrapRecords.Count > 0)
        {
            ManufacturingOutbox.Publish(
                dependencies.Database,
                command.TenantId,
                "ScrapRecorded",
                eventId => new
                {
                    eventId,
                    tenantId = command.TenantId,
                    occurredAt = command.Now,
                    productionOrderId = order.Id,
                    scrapId = report.Id,
                    legalEntityId = order.LegalEntityId,
                    records = plan.ScrapRecords.Select(x => new
                    {
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.Kind,
                        x.ReasonCode,
                        x.OperationSequence
                    })
                },
                command.Now,
                command.CorrelationId);
        }

        try
        {
            await dependencies.Database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var existing = await ManufacturingIdempotency.FindAsync(
                dependencies.Database,
                command.TenantId,
                "production_report",
                command.IdempotencyKey,
                cancellationToken);

            if (existing is null)
            {
                throw;
            }

            return Results.Ok(await ProductionReportQueries.ViewAsync(
                dependencies.Database,
                command.TenantId,
                order.Id,
                existing.ResourceId,
                cancellationToken));
        }

        await dependencies.AuditTrail.Append(
            new AuditEntry("reported", "ProductionOrder", order.Id, order.LegalEntityId, null, new
            {
                reportId = report.Id,
                report.OperationSequence,
                startedQuantity = context.StartedQuantity,
                completedQuantity = context.CompletedQuantity,
                rejectedQuantity = context.RejectedQuantity,
                outputLines = persisted.OutputRecords.Count,
                consumptionLines = persisted.ConsumptionRecords.Count,
                scrapLines = plan.ScrapRecords.Count,
                movementReference = stock.Movement?.DocumentNumber,
                consumptionReference = stock.ConsumptionMovement?.DocumentNumber,
                reportedAtReason = context.ReportedAtReason,
                sequenceOverride = context.SequenceOverrideUsed
                    ? context.ProgressOverrideReason
                    : null,
                progressOverride = context.ProgressOverrideUsed
                    ? context.ProgressOverrideReason
                    : null
            }),
            cancellationToken);

        dependencies.HttpContext.SetVersionHeader(persisted.UpdatedOrder.Version);
        return Results.Created(
            $"/api/v1/production-orders/{order.Id}",
            ProductionReportQueries.View(
                report,
                order.Uom,
                order.Currency,
                persisted.ConsumptionRecords,
                persisted.OutputRecords,
                plan.ScrapRecords));
    }

    private static decimal? AverageUnitCost(StockMovement movement, int startLineIndex, int lineCount)
    {
        decimal quantity = 0m;
        decimal value = 0m;

        for (var index = startLineIndex; index < startLineIndex + lineCount; index++)
        {
            var result = movement.Lines.FirstOrDefault(x => x.LineIndex == index);

            if (result is { UnitCost: { } unitCost } && result.AcceptedQuantity > 0m)
            {
                quantity += result.AcceptedQuantity;
                value += result.AcceptedQuantity * unitCost;
            }
        }

        return quantity > 0m
            ? Math.Round(value / quantity, 8, MidpointRounding.AwayFromZero)
            : null;
    }
}
