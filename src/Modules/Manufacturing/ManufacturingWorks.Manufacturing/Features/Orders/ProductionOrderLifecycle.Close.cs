using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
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
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IStockAvailabilityReader availability,
        IManufacturingQualityGate qualityGate,
        IAccountingPosting accounting,
        IAuditTrail auditTrail,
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
                await scopeAuthorizer.Demand(ManufacturingPermissions.OrderClose, replayOrder.LegalEntityId, cancellationToken);
                context.SetVersionHeader(replayOrder.Version);
            }

            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, replay.ResourceId, cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderClose, order.LegalEntityId, cancellationToken);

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

        var operations = await ProductionOrderQueries.LockOperationsAsync(database, tenantId, order.Id, cancellationToken);
        var unfinishedOperations = operations
            .Where(x => !string.Equals(x.Status, OperationStatuses.Completed, StringComparison.Ordinal))
            .OrderBy(x => x.Sequence)
            .ToList();

        if (unfinishedOperations.Count > 0)
        {
            throw new Rejection(
                ManufacturingRejectionCodes.OperationsIncomplete,
                $"Every routing operation must be completed before the order can close: {string.Join(", ", unfinishedOperations.Select(x => x.Sequence.ToString(CultureInfo.InvariantCulture)))}.",
                unfinishedOperations.ToDictionary(
                    x => $"operations.{x.Sequence.ToString(CultureInfo.InvariantCulture)}",
                    x => $"status is {x.Status}"));
        }

        await ProductionOrderValidation.EnsureNoQualityBlockAsync(
            database,
            availability,
            qualityGate,
            order,
            includeNonconformances: true,
            cancellationToken);

        var reversedReportIds = database.ProductionReportReversals
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == order.Id)
            .Select(x => x.OriginalReportId);
        var reports = await database.ProductionReports
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.ProductionOrderId == order.Id
                && !reversedReportIds.Contains(x.Id))
            .ToListAsync(cancellationToken);

        var productionReports = reports
            .Where(x => string.Equals(x.ReportType, ProductionReportTypes.Production, StringComparison.Ordinal))
            .ToList();

        var materialValue = Amounts.RoundMoney(
            reports
                .Where(x => string.Equals(x.ReportType, ProductionReportTypes.MaterialIssue, StringComparison.Ordinal))
                .Sum(x => x.MovementValue ?? 0m)
            + productionReports.Sum(x => x.ConsumptionValue ?? 0m));

        var laborValue = 0m;
        var machineValue = 0m;
        var overheadValue = 0m;

        foreach (var report in productionReports)
        {
            var cost = ProductionCosts.Of(report);
            laborValue += cost.Labor;
            machineValue += cost.Machine;
            overheadValue += cost.Overhead;
        }

        laborValue = Amounts.RoundMoney(laborValue);
        machineValue = Amounts.RoundMoney(machineValue);
        overheadValue = Amounts.RoundMoney(overheadValue);

        var wipValue = Amounts.RoundMoney(materialValue + laborValue + machineValue + overheadValue);
        var outputValue = Amounts.RoundMoney(productionReports.Sum(x => x.MovementValue ?? 0m));
        var varianceValue = Amounts.RoundMoney(wipValue - outputValue);
        var accountingIdempotencyKey = $"manufacturing:ProductionOrder:{order.Id}:{order.Version}";
        string? postingReference = null;
        var absorbingReports = productionReports
            .Where(report => Amounts.RoundMoney(ProductionCosts.Of(report).Total) > 0m)
            .ToList();

        if (absorbingReports.Count > 0 || varianceValue != 0m)
        {
            var entity = await legalEntities.Get(order.LegalEntityId, cancellationToken);
            var businessDate = Format.BusinessDate(entity.TimeZone, now);

            try
            {
                foreach (var report in absorbingReports)
                {
                    var result = await ProductionCosts.PostWipAbsorptionAsync(
                        accounting,
                        order,
                        report,
                        session.UserId,
                        correlationId,
                        Format.BusinessDate(entity.TimeZone, report.ReportedAt),
                        cancellationToken);
                    if (result is not null)
                    {
                        postingReference = result.DocumentNumber;
                    }
                }

                if (varianceValue != 0m)
                {
                    var result = await accounting.Post(
                        new PostingRequest(
                            accountingIdempotencyKey,
                            tenantId,
                            session.UserId,
                            order.LegalEntityId,
                            new DocumentReference("Manufacturing", "production_order", order.Id)
                            {
                                DocumentNumber = order.OrderNumber,
                                Version = order.Version,
                            },
                            varianceValue > 0m
                                ? "manufacturing.wip_variance_loss"
                                : "manufacturing.wip_variance_gain",
                            businessDate,
                            order.Currency,
                            [new PostingAmount("productionOrderId", Math.Abs(varianceValue))]),
                        cancellationToken);
                    postingReference = result.DocumentNumber;
                }
            }
            catch (Rejection rejection)
            {
                await auditTrail.Append(
                    new AuditEntry(
                        "close_posting_failed",
                        "ProductionOrder",
                        order.Id,
                        order.LegalEntityId,
                        new { status = order.Status, order.Version },
                        new
                        {
                            code = rejection.Code,
                            message = rejection.Message,
                            idempotencyKey = accountingIdempotencyKey,
                        }),
                    cancellationToken);
                throw;
            }
        }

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
            PostingReference = postingReference,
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

        var costEventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                costEventId,
                "ProductionCostFactsReady",
                new
                {
                    eventId = costEventId,
                    tenantId,
                    occurredAt = now,
                    legalEntityId = order.LegalEntityId,
                    productionOrderId = order.Id,
                    orderNumber = order.OrderNumber,
                    orderVersion = order.Version,
                    idempotencyKey = accountingIdempotencyKey,
                    materialValue,
                    laborValue,
                    machineValue,
                    overheadValue,
                    wipValue,
                    outputValue,
                    varianceValue,
                    currency = order.Currency,
                    postingReference,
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
                    postingReference,
                    version = updated.Version,
                },
                now,
                correlationId));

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
                    postingReference,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

}
