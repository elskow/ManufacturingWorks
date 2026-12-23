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
    internal static async Task<IResult> Complete(
        Guid productionOrderId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        IStockAvailabilityReader availability,
        ClaimsPrincipal principal,
        IHttpContextAccessor httpContextAccessor,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderComplete, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status == ProductionOrderStatuses.Completed)
        {
            context.SetVersionHeader(order.Version);
            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
        }

        if (order.Status != ProductionOrderStatuses.InProgress)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {order.Status} cannot be completed.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var materials = await ProductionOrderQueries.LockMaterialsAsync(database, tenantId, order.Id, cancellationToken);
        var operations = await ProductionOrderQueries.LockOperationsAsync(database, tenantId, order.Id, cancellationToken);
        var incompleteOperations = operations
            .Where(x => !string.Equals(x.Status, OperationStatuses.Completed, StringComparison.Ordinal))
            .OrderBy(x => x.Sequence)
            .ToList();

        if (incompleteOperations.Count > 0)
        {
            throw new Rejection(
                ManufacturingRejectionCodes.OperationsIncomplete,
                $"Every routing operation must be completed before the order can complete: {string.Join(", ", incompleteOperations.Select(x => x.Sequence.ToString(CultureInfo.InvariantCulture)))}.",
                incompleteOperations.ToDictionary(
                    x => $"operations.{x.Sequence.ToString(CultureInfo.InvariantCulture)}",
                    x => $"status is {x.Status}"));
        }

        var snapshot = ProductionDefinitionSnapshots.Parse(
            order.DefinitionSnapshot
            ?? throw new Rejection(
                RejectionCodes.MANUFACTURING_DEFINITION_SNAPSHOT_INVALID,
                "A released production order carries no definition revision."));
        var reversedReportIds = database.ProductionReportReversals
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == order.Id)
            .Select(x => x.OriginalReportId);
        var outputs = await database.ProductionReportOutputs
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.ProductionOrderId == order.Id
                && !reversedReportIds.Contains(x.ReportId))
            .ToListAsync(cancellationToken);
        var scraps = await database.ScrapRecords
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.ProductionOrderId == order.Id
                && !reversedReportIds.Contains(x.ReportId))
            .ToListAsync(cancellationToken);
        var outputLines = snapshot.Lines
            .Where(x => string.Equals(x.LineType, DefinitionLineTypes.Output, StringComparison.Ordinal))
            .ToList();
        var expectedOutputs = new List<(int LineNumber, Guid ItemId, string Uom, decimal Expected, decimal Received, decimal Waste, decimal Accounted)>();

        if (string.Equals(order.ProductionModel, ProductionModels.Discrete, StringComparison.Ordinal) || outputLines.Count == 0)
        {
            var received = Amounts.RoundQuantity(outputs
                .Where(x => x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
            var waste = Amounts.RoundQuantity(scraps
                .Where(x => x.ItemId == order.OutputItemId
                    && string.Equals(x.Uom, order.Uom, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity));
            expectedOutputs.Add((
                1,
                order.OutputItemId,
                order.Uom,
                order.PlannedQuantity,
                received,
                waste,
                Amounts.RoundQuantity(received + waste)));
        }
        else
        {
            for (var index = 0; index < outputLines.Count; index++)
            {
                var line = outputLines[index];
                var expected = Amounts.RoundQuantity(
                    order.PlannedQuantity * (line.PlannedYieldPercentage ?? 0m) / 100m);
                var received = Amounts.RoundQuantity(outputs
                    .Where(x => x.ItemId == line.ItemId)
                    .Sum(x => x.Quantity));
                var waste = Amounts.RoundQuantity(scraps
                    .Where(x => x.ItemId == line.ItemId)
                    .Sum(x => x.Quantity));
                expectedOutputs.Add((
                    index + 1,
                    line.ItemId,
                    line.Uom,
                    expected,
                    received,
                    waste,
                    Amounts.RoundQuantity(received + waste)));
            }
        }

        var missing = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var material in materials.Where(x => x.ConsumedQuantity < x.RequiredQuantity))
        {
            missing[$"materials.{material.LineNumber}.quantity"] =
                $"consumed {Format.QuantityValue(material.ConsumedQuantity)} of required {Format.QuantityValue(material.RequiredQuantity)}";
        }

        foreach (var output in expectedOutputs.Where(x => x.Expected > 0m && x.Accounted < x.Expected))
        {
            missing[$"outputs.{output.LineNumber}"] = output.Accounted <= 0m
                ? $"no output received for item {output.ItemId}"
                : $"received {Format.QuantityValue(output.Received)} plus scrap/loss {Format.QuantityValue(output.Waste)} of planned {Format.QuantityValue(output.Expected)}";
        }

        if (missing.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_COMPLETION_INCOMPLETE,
                $"The order is incomplete: {string.Join(", ", missing.Keys)}.",
                missing);
        }

        if (string.Equals(order.ProductionModel, ProductionModels.Discrete, StringComparison.Ordinal))
        {
            var accountedOutput = expectedOutputs[0].Accounted;
            var maxEquivalentConsumption = materials
                .Where(x => x.RequiredQuantity > 0m)
                .Select(x => Amounts.RoundQuantity(order.PlannedQuantity * x.ConsumedQuantity / x.RequiredQuantity))
                .DefaultIfEmpty(0m)
                .Max();

            if (maxEquivalentConsumption > accountedOutput)
            {
                var unexplained = Amounts.RoundQuantity(maxEquivalentConsumption - accountedOutput);
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_SCRAP_REASON_REQUIRED,
                    "Consumption exceeds output plus recorded scrap and loss.",
                    new Dictionary<string, string>
                    {
                        ["scrapOrLoss"] = $"{Format.QuantityValue(unexplained)} {order.Uom}",
                    });
            }
        }

        var outputKeys = outputs
            .Select(x => (x.ItemId, x.LotId, x.SerialId))
            .Distinct()
            .ToList();

        if (outputKeys.Count == 0 && order.OutputLotId is { } outputLotId)
        {
            outputKeys.Add((order.OutputItemId, (Guid?)outputLotId, (Guid?)null));
        }

        var qualityHeld = 0m;
        var blocked = 0m;

        foreach (var key in outputKeys)
        {
            var heldRows = await availability.Get(
                new StockAvailabilityQuery(
                    order.LegalEntityId,
                    key.ItemId,
                    LotId: key.LotId,
                    SerialId: key.SerialId),
                cancellationToken);
            var matching = heldRows.Where(x => x.ItemId == key.ItemId
                && x.LotId == key.LotId
                && x.SerialId == key.SerialId);
            qualityHeld += matching.Sum(x => x.QualityHeld);
            blocked += matching.Sum(x => x.Blocked);
        }

        if (qualityHeld > 0m || blocked > 0m)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_QUALITY_HOLD_OPEN,
                "The production order output still has quality-held or blocked stock.",
                new Dictionary<string, string>
                {
                    ["qualityHeld"] = Format.QuantityValue(qualityHeld),
                    ["blocked"] = Format.QuantityValue(blocked),
                });
        }

        var yield = Math.Round(order.OutputQuantity / order.PlannedQuantity, 4, MidpointRounding.AwayFromZero);

        var updated = order with
        {
            Version = order.Version + 1,
            Status = ProductionOrderStatuses.Completed,
            Yield = yield,
            CompletedAt = now,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionOrderCompleted",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    productionOrderId = order.Id,
                    order.OrderNumber,
                    order.LegalEntityId,
                    order.OutputItemId,
                    plannedQuantity = order.PlannedQuantity,
                    outputQuantity = order.OutputQuantity,
                    scrapQuantity = order.ScrapQuantity,
                    lossQuantity = order.LossQuantity,
                    uom = order.Uom,
                    yield,
                    version = updated.Version,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "completed",
                "ProductionOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new { status = updated.Status, updated.Version, yield }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

}
