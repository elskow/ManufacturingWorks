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
    internal static async Task<IResult> Release(
        Guid productionOrderId,
        ManufacturingDbContext database,
        IFacilityDirectory facilities,
        IItemCatalog items,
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

        request.RequireVersion(order.Version);

        if (order.Status is ProductionOrderStatuses.Released or ProductionOrderStatuses.InProgress or ProductionOrderStatuses.OnHold)
        {
            context.SetVersionHeader(order.Version);
            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
        }

        if (order.Status is not (ProductionOrderStatuses.Draft or ProductionOrderStatuses.Planned))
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

        var routing = await database.RoutingOperations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == revision.Id)
            .OrderBy(x => x.Sequence)
            .ToListAsync(cancellationToken);

        var routingWorkCenterIds = routing.Select(x => x.WorkCenterId).Distinct().ToList();
        var routingWorkCenters = routingWorkCenterIds.Count == 0
            ? []
            : await database.WorkCenters
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && routingWorkCenterIds.Contains(x.Id))
                .ToListAsync(cancellationToken);

        var checks = new Dictionary<string, string>(StringComparer.Ordinal);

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

        if (!session.Holds(ManufacturingPermissions.OrderApprove))
        {
            checks["authorization"] = ManufacturingPermissions.OrderApprove;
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
                var item = await items.Get(line.ItemId, cancellationToken);
                var settings = await items.GetCompanySettings(line.ItemId, order.LegalEntityId, cancellationToken);

                if (!item.IsActive)
                {
                    checks[$"materials.{line.LineNumber}.itemId"] = "item is inactive";
                }

                if (!settings.StockManaged)
                {
                    checks[$"materials.{line.LineNumber}.stockManaged"] = "item is not stock managed";
                }
            }
            catch (Rejection rejection) when (rejection.Code is "PLATFORM_RESOURCE_NOT_FOUND" or "MASTERDATA_ITEM_SETTINGS_MISSING")
            {
                checks[$"materials.{line.LineNumber}.settings"] = rejection.Message;
            }
        }

        try
        {
            var outputItem = await items.Get(order.OutputItemId, cancellationToken);
            var outputSettings = await items.GetCompanySettings(order.OutputItemId, order.LegalEntityId, cancellationToken);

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

        var materials = inputLines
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
            })
            .ToList();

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
            })
            .ToList();

        var snapshot = ProductionDefinitionSnapshots.WithModel(
            ParseSnapshot(definition!, revision, lines, routing),
            order.ProductionModel);

        if (revision.LockedAt is null)
        {
            database.Entry(revision).CurrentValues.SetValues(revision with
            {
                LockedAt = now,
                Version = revision.Version + 1,
                UpdatedAt = now,
            });
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = ProductionOrderStatuses.Released,
            DefinitionSnapshot = JsonSerializer.Serialize(snapshot, SnapshotJson),
            ReleasedAt = now,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);
        database.ProductionOrderMaterials.AddRange(materials);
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
                    revisionCode = revision.RevisionCode,
                    version = updated.Version,
                    materials = materials.Select(x => new
                    {
                        x.ItemId,
                        x.RequiredQuantity,
                        x.Uom,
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
                    materialLines = materials.Count,
                    operationCount = operations.Count,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

}
