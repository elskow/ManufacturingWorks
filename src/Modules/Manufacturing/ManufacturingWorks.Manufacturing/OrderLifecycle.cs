using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Manufacturing;

internal static class ProductionDefinitionSnapshots
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    internal static string Serialize(
        Guid definitionId,
        ProductionDefinitionRevision revision,
        IEnumerable<BomLine> lines,
        IEnumerable<RoutingOperation> operations) =>
        JsonSerializer.Serialize(
            new ProductionDefinitionSnapshot(
                definitionId,
                revision.Id,
                revision.RevisionCode,
                "",
                lines
                    .OrderBy(x => x.LineNumber)
                    .Select(x => new SnapshotLine(
                        x.LineType,
                        x.ItemId,
                        x.QuantityPerParent,
                        x.Uom,
                        x.ScrapFactor,
                        x.IssuePolicy,
                        x.PlannedYieldPercentage,
                        x.OutputType))
                    .ToList(),
                operations
                    .OrderBy(x => x.Sequence)
                    .Select(x => new SnapshotOperation(x.Sequence, x.WorkCenterId, x.SetupMinutes, x.RunTimeMinutesPerUnit))
                    .ToList()),
            Options);

    internal static ProductionDefinitionSnapshot Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ProductionDefinitionSnapshot>(json, Options)
                ?? throw Invalid();
        }
        catch (JsonException)
        {
            throw Invalid();
        }
    }

    internal static ProductionDefinitionSnapshot WithModel(ProductionDefinitionSnapshot snapshot, string productionModel) =>
        snapshot with { ProductionModel = productionModel };

    private static Rejection Invalid() =>
        new("MANUFACTURING_DEFINITION_SNAPSHOT_INVALID", "The production order carries no readable definition snapshot.");
}

internal static class ProductionOrderLifecycle
{
    internal static async Task<IResult> Release(
        Guid productionOrderId,
        ManufacturingDbContext database,
        IItemCatalog items,
        IServiceProvider services,
        ClaimsPrincipal principal,
        IHttpContextAccessor httpContextAccessor,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production order matches the identifier.");

        ManufacturingRequest.RequireVersion(request, order.Version);

        if (order.Status is ProductionOrderStatuses.Released or ProductionOrderStatuses.InProgress or ProductionOrderStatuses.OnHold)
        {
            ManufacturingRequest.SetVersionHeader(context, order.Version);
            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
        }

        if (order.Status is not (ProductionOrderStatuses.Draft or ProductionOrderStatuses.Planned))
        {
            throw new Rejection(
                "MANUFACTURING_ORDER_STATE_INVALID",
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
                "MANUFACTURING_RELEASE_VALIDATION_FAILED",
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
                "MANUFACTURING_RELEASE_VALIDATION_FAILED",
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
            DefinitionSnapshot = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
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

        await ManufacturingAudit.AppendAsync(
            services,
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

        ManufacturingRequest.SetVersionHeader(context, updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

    internal static async Task<IResult> Complete(
        Guid productionOrderId,
        ManufacturingDbContext database,
        IServiceProvider services,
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
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production order matches the identifier.");

        ManufacturingRequest.RequireVersion(request, order.Version);

        if (order.Status == ProductionOrderStatuses.Completed)
        {
            ManufacturingRequest.SetVersionHeader(context, order.Version);
            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
        }

        if (order.Status != ProductionOrderStatuses.InProgress)
        {
            throw new Rejection(
                "MANUFACTURING_ORDER_STATE_INVALID",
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
                "MANUFACTURING_ORDER_INCOMPLETE",
                $"The order is incomplete: {string.Join(", ", missing.Keys)}.",
                missing);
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

        await ManufacturingAudit.AppendAsync(
            services,
            new AuditEntry(
                "completed",
                "ProductionOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new { status = updated.Status, updated.Version, yield }),
            cancellationToken);

        ManufacturingRequest.SetVersionHeader(context, updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

    internal static async Task<IResult> Close(
        Guid productionOrderId,
        ManufacturingDbContext database,
        IServiceProvider services,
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
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor);
        var idempotencyKey = ManufacturingRequest.IdempotencyKey(request);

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
                    "MANUFACTURING_IDEMPOTENCY_KEY_REUSED",
                    "The idempotency key belongs to another production order.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Reused for another resource." });
            }

            var replayOrder = await ProductionOrderQueries.FindAsync(database, tenantId, replay.ResourceId, cancellationToken);

            if (replayOrder is not null)
            {
                ManufacturingRequest.SetVersionHeader(context, replayOrder.Version);
            }

            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, replay.ResourceId, cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production order matches the identifier.");

        ManufacturingRequest.RequireVersion(request, order.Version);

        if (order.Status == ProductionOrderStatuses.Closed)
        {
            ManufacturingRequest.SetVersionHeader(context, order.Version);
            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
        }

        if (order.Status != ProductionOrderStatuses.Completed)
        {
            throw new Rejection(
                "MANUFACTURING_ORDER_STATE_INVALID",
                $"A production order in {order.Status} cannot be closed.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var reports = await database.ProductionReports
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == order.Id)
            .ToListAsync(cancellationToken);

        var materialValue = ManufacturingFormat.RoundMoney(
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

        laborValue = ManufacturingFormat.RoundMoney(laborValue);
        machineValue = ManufacturingFormat.RoundMoney(machineValue);
        overheadValue = ManufacturingFormat.RoundMoney(overheadValue);

        var wipValue = ManufacturingFormat.RoundMoney(materialValue + laborValue + machineValue + overheadValue);
        var outputValue = ManufacturingFormat.RoundMoney(productionReports.Sum(x => x.MovementValue ?? 0m));
        var varianceValue = ManufacturingFormat.RoundMoney(wipValue - outputValue);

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

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (ManufacturingErrors.IsUniqueViolation(exception))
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

        await ManufacturingAudit.AppendAsync(
            services,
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

        ManufacturingRequest.SetVersionHeader(context, updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

    internal static async Task<IResult> Cancel(
        Guid productionOrderId,
        CancelProductionOrderRequest body,
        ManufacturingDbContext database,
        IServiceProvider services,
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
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor);

        var reason = ManufacturingFormat.Text(body.Reason, "reason", 500, true);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production order matches the identifier.");

        ManufacturingRequest.RequireVersion(request, order.Version);

        if (order.Status == ProductionOrderStatuses.Cancelled)
        {
            ManufacturingRequest.SetVersionHeader(context, order.Version);
            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
        }

        var executed = await ProductionOrderQueries.HasExecutedFactsAsync(
            database,
            tenantId,
            order.Id,
            cancellationToken);

        if (executed)
        {
            throw new Rejection(
                "MANUFACTURING_CANCEL_TOO_LATE",
                "A production order cannot be cancelled after consumption or output.",
                new Dictionary<string, string> { ["productionOrderId"] = order.Id.ToString() });
        }

        if (order.Status is ProductionOrderStatuses.Completed or ProductionOrderStatuses.Closed)
        {
            throw new Rejection(
                "MANUFACTURING_ORDER_STATE_INVALID",
                $"A production order in {order.Status} cannot be cancelled.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = ProductionOrderStatuses.Cancelled,
            CancellationReason = reason,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionOrderCancelled",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    productionOrderId = order.Id,
                    orderNumber = order.OrderNumber,
                    legalEntityId = order.LegalEntityId,
                    cancellationReason = reason,
                    version = updated.Version,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ManufacturingAudit.AppendAsync(
            services,
            new AuditEntry(
                "cancelled",
                "ProductionOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new { status = updated.Status, updated.Version, reason }),
            cancellationToken);

        ManufacturingRequest.SetVersionHeader(context, updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

    internal static async Task<IResult> Rework(
        Guid productionOrderId,
        CreateReworkOrderRequest body,
        ManufacturingDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.OrderManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.ParentLotId is not { } parentLotId || parentLotId == Guid.Empty)
        {
            throw new Rejection(
                "MANUFACTURING_REWORK_LOT_INVALID",
                "A rework order requires the parent's output lot.",
                new Dictionary<string, string> { ["parentLotId"] = "Required." });
        }

        if (body.ReworkQuantity is null)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A rework quantity is required.",
                new Dictionary<string, string> { ["reworkQuantity"] = "Required." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var parent = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production order matches the identifier.");

        if (parent.Status is not (ProductionOrderStatuses.InProgress or ProductionOrderStatuses.Completed))
        {
            throw new Rejection(
                "MANUFACTURING_ORDER_STATE_INVALID",
                $"A production order in {parent.Status} cannot be reworked.",
                new Dictionary<string, string> { ["status"] = parent.Status });
        }

        var parentOutput = await database.ProductionReportOutputs
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.ProductionOrderId == parent.Id
                && x.LotId == parentLotId)
            .OrderBy(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (parentOutput is null)
        {
            throw new Rejection(
                "MANUFACTURING_REWORK_LOT_INVALID",
                "The selected lot is not an output lot of the parent order.",
                new Dictionary<string, string> { ["parentLotId"] = parentLotId.ToString() });
        }

        if (body.OutputLotId is { } outputLotId && outputLotId == parentLotId)
        {
            throw new Rejection(
                "MANUFACTURING_REWORK_LOT_INVALID",
                "A rework order receives a new output lot.",
                new Dictionary<string, string> { ["outputLotId"] = "A new lot." });
        }

        var entity = await legalEntities.Get(parent.LegalEntityId, cancellationToken);
        ManufacturingFormat.EnsureActive(entity);

        var reworkItemId = parentOutput.ItemId;
        var item = await ManufacturingItems.EnsureItemAsync(items, reworkItemId, cancellationToken);

        if (item.Tracking.LotTracked && body.OutputLotId is null)
        {
            throw new Rejection(
                "MANUFACTURING_REWORK_LOT_INVALID",
                "A rework order for a lot-tracked item requires a new output lot.",
                new Dictionary<string, string> { ["outputLotId"] = "Required for a lot-tracked item." });
        }

        var requestedQuantity = ManufacturingFormat.ParseQuantity(body.ReworkQuantity, "reworkQuantity");
        var reworkQuantity = await ManufacturingItems.BaseQuantityAsync(
            services.GetService<IUomConverter>(),
            item,
            requestedQuantity.Value,
            requestedQuantity.Uom,
            cancellationToken);

        var revisionId = body.DefinitionRevisionId ?? parent.DefinitionRevisionId;

        var revision = await database.ProductionDefinitionRevisions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == revisionId, cancellationToken)
            ?? throw new Rejection(
                "MANUFACTURING_REVISION_NOT_ACTIVE",
                "The selected definition revision does not exist.",
                new Dictionary<string, string> { ["definitionRevisionId"] = revisionId.ToString() });

        var definition = await database.ProductionDefinitions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == revision.DefinitionId,
                cancellationToken);

        if (definition is null
            || !string.Equals(revision.Status, RevisionStatuses.Active, StringComparison.Ordinal)
            || !string.Equals(definition.Status, DefinitionStatuses.Active, StringComparison.Ordinal)
            || definition.ItemId != reworkItemId
            || (definition.LegalEntityId is { } scoped && scoped != parent.LegalEntityId))
        {
            throw new Rejection(
                "MANUFACTURING_REVISION_NOT_ACTIVE",
                "The selected revision is not an active revision of the item and scope.",
                new Dictionary<string, string> { ["definitionRevisionId"] = revisionId.ToString() });
        }

        var plannedStart = ManufacturingFormat.EnsureDate(body.PlannedStart ?? parent.PlannedStart, "plannedStart");
        var plannedFinish = ManufacturingFormat.EnsureDate(body.PlannedFinish ?? parent.PlannedFinish, "plannedFinish");

        if (plannedStart > plannedFinish)
        {
            throw new Rejection(
                "MANUFACTURING_RELEASE_VALIDATION_FAILED",
                "Planned start is later than planned finish.",
                new Dictionary<string, string> { ["dates"] = "plannedStart is on or before plannedFinish." });
        }

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Manufacturing", "production_order", parent.LegalEntityId),
            cancellationToken);

        var child = new ProductionOrder
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            OrderNumber = allocated.Value,
            LegalEntityId = parent.LegalEntityId,
            FacilityId = parent.FacilityId,
            OutputItemId = reworkItemId,
            PlannedQuantity = reworkQuantity,
            Uom = item.BaseUom,
            ProductionModel = parent.ProductionModel,
            DefinitionId = definition.Id,
            DefinitionRevisionId = revision.Id,
            RevisionCode = revision.RevisionCode,
            DefinitionSnapshot = null,
            Status = ProductionOrderStatuses.Draft,
            PlannedStart = plannedStart,
            PlannedFinish = plannedFinish,
            OutputQuantity = 0,
            ScrapQuantity = 0,
            LossQuantity = 0,
            Yield = null,
            ParentProductionOrderId = parent.Id,
            ParentLotId = parentLotId,
            OutputLotId = body.OutputLotId,
            CancellationReason = null,
            MaterialPlanId = null,
            MaterialValue = 0,
            LaborValue = 0,
            MachineValue = 0,
            OverheadValue = 0,
            WipValue = 0,
            VarianceValue = null,
            Currency = entity.BaseCurrency,
            PostingReference = null,
            ReleasedAt = null,
            CompletedAt = null,
            ClosedAt = null,
            CreatedBy = session.UserId,
            CreatedAt = now,
            UpdatedAt = now,
        };

        database.ProductionOrders.Add(child);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionOrderCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    productionOrderId = child.Id,
                    child.OrderNumber,
                    child.LegalEntityId,
                    child.FacilityId,
                    child.OutputItemId,
                    child.PlannedQuantity,
                    child.Uom,
                    child.ProductionModel,
                    definitionId = definition.Id,
                    definitionRevisionId = revision.Id,
                    revisionCode = revision.RevisionCode,
                    parentProductionOrderId = parent.Id,
                    parentLotId,
                    child.OutputLotId,
                },
                now,
                ManufacturingRequestContext.CorrelationId(services.GetRequiredService<IHttpContextAccessor>())));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ManufacturingAudit.AppendAsync(
            services,
            new AuditEntry("created", "ProductionOrder", child.Id, child.LegalEntityId, null, new
            {
                child.OrderNumber,
                child.PlannedQuantity,
                parentProductionOrderId = parent.Id,
                parentLotId,
                child.OutputLotId,
            }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{child.Version}\"";
        return Results.Created(
            $"/api/v1/production-orders/{child.Id}",
            ProductionOrderQueries.View(child, [], []));
    }

    private static decimal RequiredQuantity(ProductionOrder order, BomLine line) =>
        ManufacturingFormat.RoundQuantity(
            order.PlannedQuantity * line.QuantityPerParent * (1m + line.ScrapFactor / 100m));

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
