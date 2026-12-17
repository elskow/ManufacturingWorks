using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionOrderLifecycle
{
    internal static async Task<IResult> Close(
        Guid productionOrderId,
        ManufacturingDbContext database,
        ILegalEntityDirectory legalEntities,
        IAccountingPosting accounting,
        IAuditTrail auditTrail,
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
        var idempotencyKey = request.IdempotencyKey();

        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == "production_close" && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            if (replay.ResourceId != productionOrderId)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_IDEMPOTENCY_KEY_REUSED,
                    "The idempotency key belongs to another production order.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Reused for another resource." });
            }

            var replayOrder = await ProductionOrderQueries.FindAsync(database, tenantId, replay.ResourceId, cancellationToken);

            if (replayOrder is not null)
            {
                context.SetVersionHeader(replayOrder.Version);
            }

            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, replay.ResourceId, cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        request.RequireVersion(order.Version);

        if (order.Status == ProductionOrderStatuses.Closed)
        {
            context.SetVersionHeader(order.Version);
            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
        }

        if (order.Status != ProductionOrderStatuses.Completed)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {order.Status} cannot be closed.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var reports = await database.ProductionReports
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == order.Id)
            .ToListAsync(cancellationToken);

        var materialValue = Amounts.RoundMoney(
            reports
                .Where(x => string.Equals(x.ReportType, ProductionReportTypes.MaterialIssue, StringComparison.Ordinal))
                .Sum(x => x.MovementValue ?? 0m));

        var productionReports = reports
            .Where(x => string.Equals(x.ReportType, ProductionReportTypes.Production, StringComparison.Ordinal))
            .ToList();

        var laborValue = 0m;
        var machineValue = 0m;
        var overheadValue = 0m;

        foreach (var report in productionReports)
        {
            var labor = (report.LaborMinutes ?? 0m) / 60m * (report.LaborRatePerHour ?? 0m);
            var machine = (report.MachineMinutes ?? 0m) / 60m * (report.MachineRatePerHour ?? 0m);

            laborValue += labor;
            machineValue += machine;
            overheadValue += (report.OverheadPercentage ?? 0m) / 100m * (labor + machine);
        }

        laborValue = Amounts.RoundMoney(laborValue);
        machineValue = Amounts.RoundMoney(machineValue);
        overheadValue = Amounts.RoundMoney(overheadValue);

        var wipValue = Amounts.RoundMoney(materialValue + laborValue + machineValue + overheadValue);
        var absorptionValue = Amounts.RoundMoney(laborValue + machineValue + overheadValue);
        var outputValue = Amounts.RoundMoney(productionReports.Sum(x => x.MovementValue ?? 0m));
        var varianceValue = Amounts.RoundMoney(wipValue - outputValue);

        var updated = order with
        {
            Version = order.Version + 1,
            Status = ProductionOrderStatuses.Closed,
            MaterialValue = materialValue,
            LaborValue = laborValue,
            MachineValue = machineValue,
            OverheadValue = overheadValue,
            WipValue = wipValue,
            VarianceValue = varianceValue,
            ClosedAt = now,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = "production_close",
            Key = idempotencyKey,
            ResourceId = order.Id,
            CreatedAt = now,
        });

        var wipEventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                wipEventId,
                "ProductionWipClosed",
                new
                {
                    eventId = wipEventId,
                    tenantId,
                    occurredAt = now,
                    productionOrderId = order.Id,
                    orderNumber = order.OrderNumber,
                    legalEntityId = order.LegalEntityId,
                    orderVersion = order.Version,
                    idempotencyKey = $"manufacturing:ProductionOrder:{order.Id}:{order.Version}",
                    materialValue,
                    laborValue,
                    machineValue,
                    overheadValue,
                    wipValue,
                    outputValue,
                    varianceValue,
                    currency = order.Currency,
                },
                now,
                correlationId));

        var closedEventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                closedEventId,
                "ProductionOrderClosed",
                new
                {
                    eventId = closedEventId,
                    tenantId,
                    occurredAt = now,
                    productionOrderId = order.Id,
                    orderNumber = order.OrderNumber,
                    legalEntityId = order.LegalEntityId,
                    wipValue,
                    varianceValue,
                    currency = order.Currency,
                    version = updated.Version,
                },
                now,
                correlationId));

        if (absorptionValue > 0m || varianceValue != 0m)
        {
            var entity = await legalEntities.Get(order.LegalEntityId, cancellationToken);
            var businessDate = Format.BusinessDate(entity.TimeZone, now);

            if (absorptionValue > 0m)
            {
                try
                {
                    await accounting.Post(
                        new PostingRequest(
                            $"manufacturing:wip-absorption:{order.Id}:{updated.Version}",
                            tenantId,
                            session.UserId,
                            order.LegalEntityId,
                            new DocumentReference("Manufacturing", "production_order", order.Id)
                            {
                                DocumentNumber = order.OrderNumber,
                                Version = updated.Version,
                            },
                            "manufacturing.wip_absorption",
                            businessDate,
                            order.Currency,
                            new[] { new PostingAmount("productionOrderId", absorptionValue) }),
                        cancellationToken);
                }
                catch (Rejection rejection)
                {
                    throw new Rejection(
                        rejection.Code,
                        $"The production order WIP absorption could not be posted: {rejection.Message}");
                }
            }

            if (varianceValue != 0m)
            {
                try
                {
                    await accounting.Post(
                        new PostingRequest(
                            $"manufacturing:wip-close:{order.Id}:{updated.Version}",
                            tenantId,
                            session.UserId,
                            order.LegalEntityId,
                            new DocumentReference("Manufacturing", "production_order", order.Id)
                            {
                                DocumentNumber = order.OrderNumber,
                                Version = updated.Version,
                            },
                            varianceValue > 0m
                                ? "manufacturing.wip_variance_loss"
                                : "manufacturing.wip_variance_gain",
                            businessDate,
                            order.Currency,
                            new[] { new PostingAmount("productionOrderId", Math.Abs(varianceValue)) }),
                        cancellationToken);
                }
                catch (Rejection rejection)
                {
                    throw new Rejection(
                        rejection.Code,
                        $"The production order WIP variance could not be posted: {rejection.Message}");
                }
            }
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var existing = await database.IdempotencyKeys
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Operation == "production_close" && x.Key == idempotencyKey,
                    cancellationToken);

            if (existing is null)
            {
                throw;
            }

            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, existing.ResourceId, cancellationToken));
        }

        await auditTrail.Append(
            new AuditEntry(
                "closed",
                "ProductionOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    materialValue,
                    laborValue,
                    machineValue,
                    overheadValue,
                    wipValue,
                    varianceValue,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

}
