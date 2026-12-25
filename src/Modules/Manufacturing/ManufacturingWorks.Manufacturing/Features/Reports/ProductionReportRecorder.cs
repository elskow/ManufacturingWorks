using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionReportRecorder
{
    internal sealed record ProductionReportCommand(
        Guid ProductionOrderId,
        ProductionReportRequest Body,
        Guid TenantId,
        Guid UserId,
        DateTimeOffset Now,
        string CorrelationId,
        string IdempotencyKey);

    private sealed record PreparedOutput(
        Guid ItemId,
        decimal Quantity,
        string Uom,
        Guid WarehouseId,
        Guid StorageLocationId,
        Guid? LotId,
        Guid? SerialId,
        decimal PlannedOutputPercentage,
        decimal YieldPercentage,
        string QualityStatus,
        string? LotCode,
        DateTimeOffset? LotExpiresAt,
        string? SerialCode);

    private sealed record ConsumptionDraft(
        ProductionOrderMaterial Material,
        decimal Quantity,
        int? OperationSequence,
        Guid WarehouseId,
        Guid StorageLocationId,
        Guid? LotId,
        Guid? SerialId,
        string? LotCode,
        string? SerialCode,
        string? OverrideReason,
        string Field);

    private sealed record RecorderDependencies(
        ManufacturingDbContext Database,
        IScopeAuthorizer ScopeAuthorizer,
        IItemCatalog Items,
        IStockMovementPostings StockMovements,
        IStockReservations Reservations,
        IWarehouseDirectory Warehouses,
        ITrackingDirectory Tracking,
        IAccountingPosting Accounting,
        ILegalEntityDirectory LegalEntities,
        IInspectionGate InspectionGate,
        IManufacturingQualityGate QualityGate,
        IStockAvailabilityReader Availability,
        IAuditTrail AuditTrail,
        IUomConverter UomConverter,
        HttpContext HttpContext);

    private abstract record InputResolution;

    private sealed record ReplayedInput(ProductionReportView View) : InputResolution;

    private sealed record AcceptedInput(ReportInput Input) : InputResolution;

    private sealed record ReportInput(
        ProductionReportRequest Body,
        bool HasProgress,
        bool HasOutputs,
        bool HasScrap,
        bool HasConsumptions,
        IReadOnlyList<ProductionConsumptionPayload> ConsumptionPayloads,
        DateTimeOffset ReportedAt);

    private sealed record ReportContext(
        ProductionOrder Order,
        IReadOnlyList<ProductionOrderOperation> Operations,
        IReadOnlyDictionary<int, ProductionOrderOperation> OperationBySequence,
        IReadOnlyList<ProductionOrderMaterial> Materials,
        Guid ReportId,
        ProductionDefinitionSnapshot Snapshot,
        DateOnly BusinessDate,
        string TimeZone,
        ProductionOrderOperation? ReportedOperation,
        decimal? LaborMinutes,
        decimal? MachineMinutes,
        decimal? LaborRate,
        decimal? MachineRate,
        decimal? OverheadPercentage,
        decimal? StartedQuantity,
        decimal? CompletedQuantity,
        decimal? RejectedQuantity,
        string? ReportedAtReason,
        string? ProgressOverrideReason,
        bool SequenceOverrideUsed,
        bool ProgressOverrideUsed);

    private sealed record OutputScrapPlan(
        IReadOnlyList<PreparedOutput> Outputs,
        IReadOnlyList<ScrapRecord> ScrapRecords);

    private sealed record ConsumptionStockPlan(
        IReadOnlyList<PreparedMaterialConsumption> PreparedConsumptions,
        StockMovement? ConsumptionMovement,
        StockMovement? Movement,
        IReadOnlyDictionary<Guid, decimal?> ConsumptionUnitCosts,
        IReadOnlyDictionary<Guid, decimal?> OutputUnitCosts);

    private sealed record PersistedReport(
        ProductionReport Report,
        IReadOnlyList<ProductionReportConsumption> ConsumptionRecords,
        IReadOnlyList<ProductionReportOutput> OutputRecords,
        ProductionOrder UpdatedOrder);

    internal static async Task<IResult> RecordAsync(
        ProductionReportCommand command,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IStockMovementPostings stockMovements,
        IStockReservations reservations,
        IWarehouseDirectory warehouses,
        ITrackingDirectory tracking,
        IAccountingPosting accounting,
        ILegalEntityDirectory legalEntities,
        IInspectionGate inspectionGate,
        IManufacturingQualityGate qualityGate,
        IStockAvailabilityReader availability,
        IAuditTrail auditTrail,
        IUomConverter uomConverter,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var dependencies = new RecorderDependencies(
            database,
            scopeAuthorizer,
            items,
            stockMovements,
            reservations,
            warehouses,
            tracking,
            accounting,
            legalEntities,
            inspectionGate,
            qualityGate,
            availability,
            auditTrail,
            uomConverter,
            httpContext);

        var resolution = await ResolveInputAsync(command, dependencies, cancellationToken);

        if (resolution is ReplayedInput replayed)
        {
            return Results.Ok(replayed.View);
        }

        var input = ((AcceptedInput)resolution).Input;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var reportContext = await ResolveReportContextAsync(command, input, dependencies, cancellationToken);
        var plan = await PlanOutputsAndScrapAsync(command, input, reportContext, dependencies, cancellationToken);
        var stock = await ConsumeMaterialsAndPostStockAsync(command, input, reportContext, plan, dependencies, cancellationToken);
        var persisted = await PersistReportAndAccountingAsync(command, input, reportContext, plan, stock, dependencies, cancellationToken);

        return await FinalizeOutboxAuditAndResponseAsync(
            command,
            reportContext,
            plan,
            stock,
            persisted,
            transaction,
            dependencies,
            cancellationToken);
    }

    private static async Task<InputResolution> ResolveInputAsync(
        ProductionReportCommand command,
        RecorderDependencies dependencies,
        CancellationToken cancellationToken)
    {
        var body = command.Body;
        var hasProgress = body.StartedQuantity is not null
            || body.CompletedQuantity is not null
            || body.RejectedQuantity is not null
            || body.OperationSequence is not null;
        var hasOutputs = body.Outputs is { Count: > 0 };
        var hasScrap = body.Scrap is { Count: > 0 } || body.Loss is { Count: > 0 };
        var consumptionPayloads = body.Consumptions ?? Array.Empty<ProductionConsumptionPayload>();
        var hasConsumptions = consumptionPayloads.Count > 0;

        if (!hasProgress && !hasOutputs && !hasScrap && !hasConsumptions)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A production report carries progress, consumption, output, scrap, or loss.",
                "report",
                "At least one fact.");
        }

        var replay = await ManufacturingIdempotency.FindAsync(
            dependencies.Database,
            command.TenantId,
            "production_report",
            command.IdempotencyKey,
            cancellationToken);

        if (replay is not null)
        {
            var replayOrder = await ProductionOrderQueries.FindAsync(
                dependencies.Database,
                command.TenantId,
                command.ProductionOrderId,
                cancellationToken);

            if (replayOrder is not null)
            {
                await dependencies.ScopeAuthorizer.Demand(
                    ManufacturingPermissions.OrderManage,
                    replayOrder.LegalEntityId,
                    cancellationToken);

                if (hasProgress)
                {
                    await dependencies.ScopeAuthorizer.Demand(
                        ManufacturingPermissions.ProgressRecord,
                        replayOrder.LegalEntityId,
                        cancellationToken);
                }

                if (hasOutputs || hasScrap || hasConsumptions)
                {
                    await dependencies.ScopeAuthorizer.Demand(
                        ManufacturingPermissions.ConsumptionRecord,
                        replayOrder.LegalEntityId,
                        cancellationToken);
                }
            }

            return new ReplayedInput(await ProductionReportQueries.ViewAsync(
                dependencies.Database,
                command.TenantId,
                command.ProductionOrderId,
                replay.ResourceId,
                cancellationToken));
        }

        var reportedAt = (body.ReportedAt ?? command.Now).ToUniversalTime();

        return new AcceptedInput(new ReportInput(
            body,
            hasProgress,
            hasOutputs,
            hasScrap,
            hasConsumptions,
            consumptionPayloads,
            reportedAt));
    }
}
