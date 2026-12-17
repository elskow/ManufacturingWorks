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
        IAuditTrail auditTrail,
        IStockAvailabilityReader availability,
        ClaimsPrincipal principal,
        IHttpContextAccessor httpContextAccessor,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.OrderApprove);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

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

        var missing = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var operation in operations.Where(x => x.CompletedQuantity + x.RejectedQuantity <= 0))
        {
            missing[$"operations.{operation.Sequence}"] = "no quantity reported";
        }

        foreach (var material in materials.Where(x => x.ConsumedQuantity <= 0))
        {
            missing[$"materials.{material.LineNumber}.itemId"] = "no consumption recorded";
        }

        if (order.OutputQuantity <= 0)
        {
            missing["output"] = "no output recorded";
        }

        if (missing.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_INCOMPLETE,
                $"The order is incomplete: {string.Join(", ", missing.Keys)}.",
                missing);
        }

        var held = await availability.Get(
            new StockAvailabilityQuery(
                order.LegalEntityId,
                order.OutputItemId,
                LotId: order.OutputLotId),
            cancellationToken);

        if (held.Any(x => x.QualityHeld > 0 || x.Blocked > 0))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_QUALITY_HOLD_OPEN,
                "The production order output still has quality-held or blocked stock.",
                new Dictionary<string, string>
                {
                    ["qualityHeld"] = held.Sum(x => x.QualityHeld).ToString("0.000000"),
                    ["blocked"] = held.Sum(x => x.Blocked).ToString("0.000000"),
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
