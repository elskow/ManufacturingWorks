using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionOrderLifecycle
{
    internal static async Task<IResult> Reschedule(
        Guid productionOrderId,
        RescheduleProductionOrderRequest? body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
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
        var plannedStart = Format.EnsureDate(body?.PlannedStart, "plannedStart");
        var plannedFinish = Format.EnsureDate(body?.PlannedFinish, "plannedFinish");

        if (plannedFinish < plannedStart)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_RESCHEDULE_DATE_INVALID,
                "Planned finish may not precede planned start.",
                new Dictionary<string, string> { ["plannedFinish"] = "On or after plannedStart." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderManage, order.LegalEntityId, cancellationToken);
        request.RequireVersion(order.Version);

        if (order.Status is not (ProductionOrderStatuses.Draft
            or ProductionOrderStatuses.Planned
            or ProductionOrderStatuses.Released))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {order.Status} cannot be rescheduled.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var moved = await database.ProductionReports
                .AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && x.ProductionOrderId == order.Id, cancellationToken)
            || await database.ProductionOrderOperations
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.ProductionOrderId == order.Id
                        && (x.StartedAt != null
                            || x.StartedQuantity > 0m
                            || x.CompletedQuantity > 0m
                            || x.RejectedQuantity > 0m
                            || x.Status != OperationStatuses.Pending),
                    cancellationToken);

        if (moved)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_RESCHEDULE_NOT_ALLOWED,
                "A production order cannot be rescheduled after operations or reports have recorded movement.",
                new Dictionary<string, string> { ["productionOrderId"] = order.Id.ToString() });
        }

        var entity = await legalEntities.Get(order.LegalEntityId, cancellationToken);
        var today = Format.BusinessDate(entity.TimeZone, now);

        if (plannedFinish < today
            && !await scopeAuthorizer.Allows(ManufacturingPermissions.OrderApprove, order.LegalEntityId, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_RESCHEDULE_DATE_INVALID,
                "Planned finish may not be in the past without manufacturing.order.approve.",
                new Dictionary<string, string> { ["plannedFinish"] = $"On or after {today:yyyy-MM-dd}." });
        }

        var materials = await database.ProductionOrderMaterials
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == order.Id)
            .ToListAsync(cancellationToken);
        var offsetDays = plannedStart.DayNumber - order.PlannedStart.DayNumber;
        var dueDates = new List<object>(materials.Count);

        foreach (var material in materials)
        {
            var dueDate = (material.RequiredDate ?? order.PlannedStart).AddDays(offsetDays);

            if (material.RequiredDate != dueDate)
            {
                database.Entry(material).CurrentValues.SetValues(material with { RequiredDate = dueDate });
            }

            dueDates.Add(new { materialLineId = material.Id, material.ItemId, requiredDate = dueDate });
        }

        var updated = order with
        {
            PlannedStart = plannedStart,
            PlannedFinish = plannedFinish,
            Version = order.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionOrderRescheduled",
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
                    previousPlannedStart = order.PlannedStart,
                    previousPlannedFinish = order.PlannedFinish,
                    plannedStart,
                    plannedFinish,
                    version = updated.Version,
                    materialRequirementDueDates = dueDates,
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }

        await auditTrail.Append(
            new AuditEntry(
                "rescheduled",
                "ProductionOrder",
                order.Id,
                order.LegalEntityId,
                new { plannedStart = order.PlannedStart, plannedFinish = order.PlannedFinish, order.Version },
                new
                {
                    plannedStart,
                    plannedFinish,
                    version = updated.Version,
                    materialRequirementCount = dueDates.Count,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }
}
