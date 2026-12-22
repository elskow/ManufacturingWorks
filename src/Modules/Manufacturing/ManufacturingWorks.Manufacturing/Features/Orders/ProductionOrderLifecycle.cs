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
    private static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web);

    internal static async Task<IResult> Plan(
        Guid productionOrderId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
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

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderManage, order.LegalEntityId, cancellationToken);
        request.RequireVersion(order.Version);

        if (string.Equals(order.Status, ProductionOrderStatuses.Planned, StringComparison.Ordinal))
        {
            context.SetVersionHeader(order.Version);
            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
        }

        if (!string.Equals(order.Status, ProductionOrderStatuses.Draft, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {order.Status} cannot be planned.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        await EnsurePinnedRevisionsEffectiveAsync(database, tenantId, order, cancellationToken);

        var updated = order with
        {
            Version = order.Version + 1,
            Status = ProductionOrderStatuses.Planned,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionOrderPlanned",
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
                    order.ProductionModel,
                    definitionRevisionIds = PlannedOrderQueries.ProductionOrderDefinitionRevisionIds(updated),
                    version = updated.Version,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "planned",
                "ProductionOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new { status = updated.Status, updated.Version }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

    private static decimal RequiredQuantity(ProductionOrder order, BomLine line) =>
        Amounts.RoundQuantity(
            order.PlannedQuantity * line.QuantityPerParent * (1m + line.ScrapFactor / 100m));

    private static async Task EnsurePinnedRevisionsEffectiveAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        ProductionOrder order,
        CancellationToken cancellationToken)
    {
        var isProcess = string.Equals(order.ProductionModel, ProductionModels.Process, StringComparison.Ordinal);
        var revision = await database.ProductionDefinitionRevisions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == order.DefinitionRevisionId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                "The pinned definition revision does not exist.",
                new Dictionary<string, string> { ["definitionRevisionIds"] = "Pinned revision is missing." });

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        RevisionEffectivity.AddFailure(
            fields,
            isProcess ? "definitionRevisionIds.formulaRevisionId" : "definitionRevisionIds.bomRevisionId",
            revision,
            order.PlannedStart);

        if (!isProcess)
        {
            var routingRevisionId = order.RoutingRevisionId ?? order.DefinitionRevisionId;
            var routingRevision = routingRevisionId == revision.Id
                ? revision
                : await database.ProductionDefinitionRevisions
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == routingRevisionId,
                        cancellationToken);

            if (routingRevision is null)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_REVISION_NOT_ACTIVE,
                    "The pinned routing revision does not exist.",
                    new Dictionary<string, string> { ["definitionRevisionIds.routingRevisionId"] = "Pinned routing revision is missing." });
            }

            RevisionEffectivity.AddFailure(
                fields,
                "definitionRevisionIds.routingRevisionId",
                routingRevision,
                order.PlannedStart);
        }

        if (fields.Count > 0)
        {
            throw new Rejection(
                ManufacturingRejectionCodes.RevisionNotEffective,
                "The pinned definition revisions are not effective on the planned start date.",
                fields);
        }
    }

    private static ProductionDefinitionSnapshot ParseSnapshot(
        ProductionDefinition definition,
        ProductionDefinitionRevision revision,
        IReadOnlyList<BomLine> lines,
        IReadOnlyList<RoutingOperation> operations)
    {
        var serialized = ProductionDefinitionSnapshots.Serialize(definition.Id, revision, lines, operations);
        return ProductionDefinitionSnapshots.Parse(serialized) with
        {
            ProductionModel = definition.ProductionModel,
        };
    }
}
