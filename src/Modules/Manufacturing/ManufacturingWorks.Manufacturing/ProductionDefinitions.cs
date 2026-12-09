using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Manufacturing;

internal static class ProductionDefinitionQueries
{
    internal static Task<ProductionDefinition?> FindAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid definitionId,
        CancellationToken cancellationToken) =>
        database.ProductionDefinitions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == definitionId, cancellationToken);

    internal static async Task<ProductionDefinition?> LockAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid definitionId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM manufacturing.production_definitions
            WHERE tenant_id = {tenantId} AND id = {definitionId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.ProductionDefinitions
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == definitionId, cancellationToken);
    }

    internal static async Task<ProductionDefinitionRevision?> LockRevisionAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid definitionId,
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM manufacturing.production_definition_revisions
            WHERE tenant_id = {tenantId} AND definition_id = {definitionId} AND id = {revisionId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.ProductionDefinitionRevisions
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.DefinitionId == definitionId && x.Id == revisionId,
                cancellationToken);
    }

    internal static Task<List<ProductionDefinitionRevision>> RevisionsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid definitionId,
        CancellationToken cancellationToken) =>
        database.ProductionDefinitionRevisions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.DefinitionId == definitionId)
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(cancellationToken);

    internal static Task<List<BomLine>> LinesAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> revisionIds,
        CancellationToken cancellationToken) =>
        revisionIds.Count == 0
            ? Task.FromResult(new List<BomLine>())
            : database.BomLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && revisionIds.Contains(x.RevisionId))
                .OrderBy(x => x.LineNumber)
                .ToListAsync(cancellationToken);

    internal static Task<List<RoutingOperation>> OperationsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> revisionIds,
        CancellationToken cancellationToken) =>
        revisionIds.Count == 0
            ? Task.FromResult(new List<RoutingOperation>())
            : database.RoutingOperations
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && revisionIds.Contains(x.RevisionId))
                .OrderBy(x => x.Sequence)
                .ToListAsync(cancellationToken);

    internal static ProductionDefinitionView View(
        ProductionDefinition definition,
        IReadOnlyList<ProductionDefinitionRevisionView> revisions) => new(
        definition.Id,
        definition.Version,
        definition.Code,
        definition.Name,
        definition.ItemId,
        definition.LegalEntityId,
        definition.FacilityId,
        definition.ProductionModel,
        definition.Status,
        definition.ActiveRevisionId,
        definition.CreatedAt,
        definition.UpdatedAt,
        revisions);

    internal static ProductionDefinitionRevisionView RevisionView(
        ProductionDefinitionRevision revision,
        IEnumerable<BomLine> lines,
        IEnumerable<RoutingOperation> operations) => new(
        revision.Id,
        revision.DefinitionId,
        revision.RevisionCode,
        revision.Status,
        revision.EffectiveFrom,
        revision.EffectiveTo,
        revision.Version,
        revision.ActivatedAt,
        revision.LockedAt,
        revision.CreatedAt,
        revision.UpdatedAt,
        lines.OrderBy(x => x.LineNumber).Select(LineView).ToList(),
        operations.OrderBy(x => x.Sequence).Select(OperationView).ToList());

    internal static BomLineView LineView(BomLine line) => new(
        line.Id,
        line.LineNumber,
        line.LineType,
        line.ItemId,
        ManufacturingFormat.Quantity(line.QuantityPerParent, line.Uom),
        line.Uom,
        line.ScrapFactor.ToString("0.0000", CultureInfo.InvariantCulture),
        line.IssuePolicy,
        line.PlannedYieldPercentage?.ToString("0.0000", CultureInfo.InvariantCulture),
        line.OutputType);

    internal static RoutingOperationView OperationView(RoutingOperation operation) => new(
        operation.Id,
        operation.Sequence,
        operation.WorkCenterId,
        operation.SetupMinutes,
        operation.RunTimeMinutesPerUnit.ToString("0.0000", CultureInfo.InvariantCulture),
        operation.Instructions);

    internal static async Task<ProductionDefinitionView> ViewAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid definitionId,
        CancellationToken cancellationToken,
        bool includeRevisions)
    {
        var definition = await FindAsync(database, tenantId, definitionId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production definition matches the identifier.");

        if (!includeRevisions)
        {
            return View(definition, []);
        }

        var revisions = await RevisionsAsync(database, tenantId, definitionId, cancellationToken);
        var revisionIds = revisions.Select(x => x.Id).ToList();
        var lines = await LinesAsync(database, tenantId, revisionIds, cancellationToken);
        var operations = await OperationsAsync(database, tenantId, revisionIds, cancellationToken);

        var linesByRevision = lines
            .GroupBy(x => x.RevisionId)
            .ToDictionary(x => x.Key, x => x.ToList());
        var operationsByRevision = operations
            .GroupBy(x => x.RevisionId)
            .ToDictionary(x => x.Key, x => x.ToList());

        return View(
            definition,
            revisions
                .Select(revision => RevisionView(
                    revision,
                    linesByRevision.GetValueOrDefault(revision.Id, []),
                    operationsByRevision.GetValueOrDefault(revision.Id, [])))
                .ToList());
    }
}

internal sealed record PreparedRevision(
    string RevisionCode,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    List<BomLine> Lines,
    List<RoutingOperation> Operations);

internal static class ProductionRevisionBuilder
{
    internal static async Task<PreparedRevision> PrepareAsync(
        ManufacturingDbContext database,
        IItemCatalog items,
        IUomConverter? converter,
        Guid tenantId,
        ProductionDefinition definition,
        CreateProductionDefinitionRevisionRequest body,
        Guid? excludeRevisionId,
        CancellationToken cancellationToken)
    {
        var revisionCode = ManufacturingFormat.Text(body.RevisionCode, "revisionCode", 32, true).ToUpperInvariant();
        var effectiveFrom = ManufacturingFormat.EnsureDate(body.EffectiveFrom, "effectiveFrom");
        var effectiveTo = body.EffectiveTo;

        if (effectiveTo is { } end && end < effectiveFrom)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "effectiveTo may not precede effectiveFrom.",
                new Dictionary<string, string> { ["effectiveTo"] = "On or after effectiveFrom." });
        }

        var duplicate = await database.ProductionDefinitionRevisions
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.DefinitionId == definition.Id
                    && x.RevisionCode == revisionCode
                    && (excludeRevisionId == null || x.Id != excludeRevisionId.Value),
                cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                "MANUFACTURING_REVISION_CODE_DUPLICATE",
                $"Revision {revisionCode} already exists for this definition.",
                new Dictionary<string, string> { ["revisionCode"] = revisionCode });
        }

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A revision requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var lines = new List<BomLine>(body.Lines.Count);
        var lineNumber = 1;
        decimal totalYield = 0;
        var hasMainOutput = false;
        var outputItems = new HashSet<Guid>();

        foreach (var line in body.Lines)
        {
            var currentLineNumber = lineNumber;
            var item = await ManufacturingItems.EnsureItemAsync(items, line.ItemId, cancellationToken);
            var lineType = NormalizeLineType(line);

            if (string.Equals(lineType, DefinitionLineTypes.Output, StringComparison.Ordinal))
            {
                if (!string.Equals(definition.ProductionModel, ProductionModels.Process, StringComparison.Ordinal))
                {
                    throw new Rejection(
                        "MANUFACTURING_TYPE_MISMATCH",
                        "Output and co-product lines belong only to a process production definition.",
                        new Dictionary<string, string> { [$"lines.{currentLineNumber - 1}"] = "Remove the output line from a discrete definition." });
                }

                var outputType = NormalizeOutputType(line.OutputType, lineNumber);
                var yieldPercentage = ManufacturingFormat.ParsePercentage(
                    line.PlannedYieldPercentage,
                    $"lines.{currentLineNumber - 1}.plannedYieldPercentage",
                    0.0001m,
                    100m);

                if (!outputItems.Add(line.ItemId))
                {
                    throw new Rejection(
                        "MANUFACTURING_YIELD_INVALID",
                        "A process definition may name an output item once.",
                        new Dictionary<string, string> { [$"lines.{currentLineNumber - 1}.itemId"] = "Duplicate output item." });
                }

                if (string.Equals(outputType, OutputTypes.Main, StringComparison.Ordinal))
                {
                    if (line.ItemId != definition.ItemId)
                    {
                        throw new Rejection(
                            "MANUFACTURING_TYPE_MISMATCH",
                            "The main output of a process definition is the definition item.",
                            new Dictionary<string, string> { [$"lines.{currentLineNumber - 1}.itemId"] = "Use the definition item." });
                    }

                    hasMainOutput = true;
                }

                totalYield += yieldPercentage;

                lines.Add(new BomLine
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    RevisionId = Guid.Empty,
                    LineNumber = lineNumber++,
                    LineType = DefinitionLineTypes.Output,
                    ItemId = item.ItemId,
                    QuantityPerParent = 0m,
                    Uom = item.BaseUom,
                    ScrapFactor = 0m,
                    IssuePolicy = IssuePolicies.Manual,
                    PlannedYieldPercentage = yieldPercentage,
                    OutputType = outputType,
                });

                continue;
            }

            if (line.ItemId == definition.ItemId)
            {
                throw new Rejection(
                    "MANUFACTURING_BOM_CYCLE_INVALID",
                    "A definition may not consume its own output item.",
                    new Dictionary<string, string> { [$"lines.{currentLineNumber - 1}.itemId"] = "Not the definition item." });
            }

            var quantity = ManufacturingFormat.ParseQuantity(line.Quantity, $"lines.{currentLineNumber - 1}.quantity");
            var baseQuantity = await ManufacturingItems.BaseQuantityAsync(
                converter,
                item,
                quantity.Value,
                quantity.Uom,
                cancellationToken);
            var scrapFactor = ManufacturingFormat.OptionalPercentage(
                line.ScrapFactor,
                $"lines.{currentLineNumber - 1}.scrapFactor",
                0m,
                100m) ?? 0m;

            lines.Add(new BomLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                RevisionId = Guid.Empty,
                LineNumber = lineNumber++,
                LineType = DefinitionLineTypes.Input,
                ItemId = item.ItemId,
                QuantityPerParent = baseQuantity,
                Uom = item.BaseUom,
                ScrapFactor = scrapFactor,
                IssuePolicy = NormalizeIssuePolicy(line.IssuePolicy, currentLineNumber),
                PlannedYieldPercentage = null,
                OutputType = null,
            });
        }

        if (string.Equals(definition.ProductionModel, ProductionModels.Process, StringComparison.Ordinal))
        {
            if (!hasMainOutput)
            {
                throw new Rejection(
                    "MANUFACTURING_YIELD_INVALID",
                    "A process definition requires one main output line for the definition item.",
                    new Dictionary<string, string> { ["lines"] = "Main output." });
            }

            if (ManufacturingFormat.RoundPercent(totalYield) != 100m)
            {
                throw new Rejection(
                    "MANUFACTURING_YIELD_INVALID",
                    "The planned yield percentages of a process definition must total 100.0000.",
                    new Dictionary<string, string>
                    {
                        ["lines.total"] = ManufacturingFormat.RoundPercent(totalYield).ToString("0.0000", CultureInfo.InvariantCulture),
                    });
            }
        }
        else if (lines.All(x => !string.Equals(x.LineType, DefinitionLineTypes.Input, StringComparison.Ordinal)))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A discrete definition requires at least one component line.",
                new Dictionary<string, string> { ["lines"] = "At least one input line." });
        }

        if (body.Operations is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A revision requires at least one routing operation.",
                new Dictionary<string, string> { ["operations"] = "At least one operation." });
        }

        var workCenterIds = body.Operations.Select(x => x.WorkCenterId).Distinct().ToList();
        var workCenters = await database.WorkCenters
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && workCenterIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        var operations = new List<RoutingOperation>(body.Operations.Count);
        var sequences = new HashSet<int>();
        var operationIndex = 0;

        foreach (var operation in body.Operations)
        {
            var index = operationIndex++;

            if (operation.Sequence is < 1 or > 9999)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A routing sequence lies between 1 and 9999.",
                    new Dictionary<string, string> { [$"operations.{index}.sequence"] = "1 to 9999." });
            }

            if (!sequences.Add(operation.Sequence))
            {
                throw new Rejection(
                    "MANUFACTURING_ROUTING_SEQUENCE_DUPLICATE",
                    $"Operation sequence {operation.Sequence} appears twice.",
                    new Dictionary<string, string> { [$"operations.{index}.sequence"] = "Duplicate." });
            }

            if (!workCenters.TryGetValue(operation.WorkCenterId, out var workCenter)
                || !string.Equals(workCenter.Status, DefinitionStatuses.Active, StringComparison.Ordinal))
            {
                throw new Rejection(
                    "MANUFACTURING_WORK_CENTER_SCOPE_INVALID",
                    "The routing operation names a work center that does not exist, is inactive, or lies outside the tenant.",
                    new Dictionary<string, string> { [$"operations.{index}.workCenterId"] = "An active work center." });
            }

            if (definition.LegalEntityId is { } legalEntityId && workCenter.LegalEntityId != legalEntityId)
            {
                throw new Rejection(
                    "MANUFACTURING_WORK_CENTER_SCOPE_INVALID",
                    "The work center belongs to another legal entity.",
                    new Dictionary<string, string> { [$"operations.{index}.workCenterId"] = "Same legal entity." });
            }

            if (operation.SetupMinutes is < 0)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "Setup minutes may not be negative.",
                    new Dictionary<string, string> { [$"operations.{index}.setupMinutes"] = "Not negative." });
            }

            operations.Add(new RoutingOperation
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                RevisionId = Guid.Empty,
                Sequence = operation.Sequence,
                WorkCenterId = operation.WorkCenterId,
                SetupMinutes = operation.SetupMinutes ?? 0,
                RunTimeMinutesPerUnit = ManufacturingFormat.ParseRunTime(
                    operation.RunTimeMinutesPerUnit,
                    $"operations.{index}.runTimeMinutesPerUnit"),
                Instructions = ManufacturingFormat.Text(operation.Instructions, $"operations.{index}.instructions", 2000, false)
                    is { Length: > 0 } instructions
                    ? instructions
                    : null,
            });
        }

        return new PreparedRevision(revisionCode, effectiveFrom, effectiveTo, lines, operations);
    }

    private static string NormalizeLineType(ProductionLinePayload line)
    {
        var requested = line.LineType?.Trim().ToLowerInvariant();

        if (string.IsNullOrEmpty(requested))
        {
            return line.PlannedYieldPercentage is null && line.OutputType is null
                ? DefinitionLineTypes.Input
                : DefinitionLineTypes.Output;
        }

        return requested switch
        {
            DefinitionLineTypes.Input => DefinitionLineTypes.Input,
            DefinitionLineTypes.Output => DefinitionLineTypes.Output,
            _ => throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "The line type must be input or output.",
                new Dictionary<string, string> { ["lineType"] = "input or output." }),
        };
    }

    private static string NormalizeIssuePolicy(string? value, int lineNumber)
    {
        var policy = value?.Trim().ToLowerInvariant() ?? "";

        if (policy.Length == 0)
        {
            return IssuePolicies.Manual;
        }

        return policy switch
        {
            IssuePolicies.Manual => IssuePolicies.Manual,
            IssuePolicies.Backflush => IssuePolicies.Backflush,
            _ => throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "The issue policy must be manual or backflush.",
                new Dictionary<string, string> { [$"lines.{lineNumber - 1}.issuePolicy"] = "manual or backflush." }),
        };
    }

    private static string NormalizeOutputType(string? value, int lineNumber)
    {
        var outputType = value?.Trim().ToLowerInvariant() ?? "";

        if (outputType.Length == 0)
        {
            return OutputTypes.Main;
        }

        return outputType switch
        {
            OutputTypes.Main => OutputTypes.Main,
            OutputTypes.CoProduct => OutputTypes.CoProduct,
            OutputTypes.ByProduct => OutputTypes.ByProduct,
            _ => throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "The output type must be main, co_product, or by_product.",
                new Dictionary<string, string>
                {
                    [$"lines.{lineNumber - 1}.outputType"] = "main, co_product, or by_product.",
                }),
        };
    }
}

internal static class ProductionDefinitionsEndpoints
{
    internal static async Task<IResult> Create(
        CreateProductionDefinitionRequest body,
        ManufacturingDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.DefinitionManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.ItemId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "An item is required.",
                new Dictionary<string, string> { ["itemId"] = "Required." });
        }

        var item = await ManufacturingItems.EnsureItemAsync(items, body.ItemId, cancellationToken);
        var productionModel = NormalizeProductionModel(body.ProductionModel);

        if (body.LegalEntityId is { } legalEntityId)
        {
            var entity = await legalEntities.Get(legalEntityId, cancellationToken);
            ManufacturingFormat.EnsureActive(entity);
        }

        var code = ManufacturingFormat.Text(body.Code, "code", 32, true).ToUpperInvariant();
        var name = ManufacturingFormat.Text(body.Name, "name", 128, false);

        if (name.Length == 0)
        {
            name = $"{item.Code} {productionModel}";
        }

        var scopeExists = await database.ProductionDefinitions
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.ItemId == body.ItemId
                    && x.LegalEntityId == body.LegalEntityId,
                cancellationToken);

        if (scopeExists)
        {
            throw new Rejection(
                "MANUFACTURING_DEFINITION_DUPLICATE",
                "A production definition already covers this item and scope.",
                new Dictionary<string, string> { ["itemId"] = body.ItemId.ToString() });
        }

        var codeExists = await database.ProductionDefinitions
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Code == code, cancellationToken);

        if (codeExists)
        {
            throw new Rejection(
                "MANUFACTURING_DEFINITION_CODE_DUPLICATE",
                $"Definition code {code} is already in use.",
                new Dictionary<string, string> { ["code"] = code });
        }

        var definition = new ProductionDefinition
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Code = code,
            Name = name,
            ItemId = body.ItemId,
            LegalEntityId = body.LegalEntityId,
            FacilityId = body.FacilityId,
            ProductionModel = productionModel,
            Status = DefinitionStatuses.Active,
            ActiveRevisionId = null,
            CreatedAt = now,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.ProductionDefinitions.Add(definition);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionDefinitionCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    definitionId = definition.Id,
                    definition.Code,
                    definition.ItemId,
                    definition.LegalEntityId,
                    definition.ProductionModel,
                },
                now,
                ManufacturingRequestContext.CorrelationId(services.GetRequiredService<IHttpContextAccessor>())));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (ManufacturingErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "MANUFACTURING_DEFINITION_CODE_DUPLICATE",
                "A production definition with this code or scope already exists.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await ManufacturingAudit.AppendAsync(
            services,
            new AuditEntry("created", "ProductionDefinition", definition.Id, definition.LegalEntityId ?? Guid.Empty, null, new
            {
                definition.Code,
                definition.ItemId,
                definition.ProductionModel,
            }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{definition.Version}\"";
        return Results.Created(
            $"/api/v1/production-definitions/{definition.Id}",
            ProductionDefinitionQueries.View(definition, []));
    }

    internal static async Task<IResult> List(
        ManufacturingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? itemId,
        Guid? legalEntityId,
        string? productionModel,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = ManufacturingRequest.Limit(request);
        var cursor = ManufacturingRequest.Cursor(request);

        var query = database.ProductionDefinitions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity || x.LegalEntityId == null);
        }

        if (!string.IsNullOrWhiteSpace(productionModel))
        {
            var model = productionModel.Trim().ToLowerInvariant();
            query = query.Where(x => x.ProductionModel == model);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim().ToLowerInvariant();
            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await ManufacturingPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? ManufacturingRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<ProductionDefinitionView>(
            rows.Select(x => ProductionDefinitionQueries.View(x, [])).ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid productionDefinitionId,
        ManufacturingDbContext database,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.Read);

        var definition = await ProductionDefinitionQueries.FindAsync(
            database,
            session.RequiredTenantId,
            productionDefinitionId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production definition matches the identifier.");

        context.Response.Headers.ETag = $"\"{definition.Version}\"";
        return Results.Ok(await ProductionDefinitionQueries.ViewAsync(
            database,
            session.RequiredTenantId,
            productionDefinitionId,
            cancellationToken,
            true));
    }

    internal static async Task<IResult> CreateRevision(
        Guid productionDefinitionId,
        CreateProductionDefinitionRevisionRequest body,
        ManufacturingDbContext database,
        IItemCatalog items,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.DefinitionManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var definition = await ProductionDefinitionQueries.LockAsync(
            database,
            tenantId,
            productionDefinitionId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production definition matches the identifier.");

        var prepared = await ProductionRevisionBuilder.PrepareAsync(
            database,
            items,
            services.GetService<IUomConverter>(),
            tenantId,
            definition,
            body,
            null,
            cancellationToken);

        var revision = new ProductionDefinitionRevision
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            DefinitionId = definition.Id,
            RevisionCode = prepared.RevisionCode,
            Status = RevisionStatuses.Draft,
            EffectiveFrom = prepared.EffectiveFrom,
            EffectiveTo = prepared.EffectiveTo,
            Version = 1,
            ActivatedAt = null,
            LockedAt = null,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var lines = prepared.Lines
            .Select(x => x with { RevisionId = revision.Id })
            .ToList();
        var operations = prepared.Operations
            .Select(x => x with { RevisionId = revision.Id })
            .ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.ProductionDefinitionRevisions.Add(revision);
        database.BomLines.AddRange(lines);
        database.RoutingOperations.AddRange(operations);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionDefinitionRevisionCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    definitionId = definition.Id,
                    revisionId = revision.Id,
                    revision.RevisionCode,
                    lineCount = lines.Count,
                    operationCount = operations.Count,
                },
                now,
                ManufacturingRequestContext.CorrelationId(services.GetRequiredService<IHttpContextAccessor>())));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ManufacturingAudit.AppendAsync(
            services,
            new AuditEntry(
                "revision_created",
                "ProductionDefinition",
                definition.Id,
                definition.LegalEntityId ?? Guid.Empty,
                null,
                new { revisionId = revision.Id, revision.RevisionCode, lineCount = lines.Count }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{revision.Version}\"";
        return Results.Created(
            $"/api/v1/production-definitions/{definition.Id}",
            ProductionDefinitionQueries.RevisionView(revision, lines, operations));
    }

    internal static async Task<IResult> UpdateRevision(
        Guid productionDefinitionId,
        Guid revisionId,
        CreateProductionDefinitionRevisionRequest body,
        ManufacturingDbContext database,
        IItemCatalog items,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.DefinitionManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var definition = await ProductionDefinitionQueries.LockAsync(
            database,
            tenantId,
            productionDefinitionId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production definition matches the identifier.");

        var revision = await ProductionDefinitionQueries.LockRevisionAsync(
            database,
            tenantId,
            productionDefinitionId,
            revisionId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production definition revision matches the identifier.");

        ManufacturingRequest.RequireVersion(request, revision.Version);

        var pinned = revision.LockedAt is not null
            || await database.ProductionOrders
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.DefinitionRevisionId == revision.Id
                        && x.Status != ProductionOrderStatuses.Draft
                        && x.Status != ProductionOrderStatuses.Planned
                        && x.Status != ProductionOrderStatuses.Cancelled,
                    cancellationToken);

        if (pinned || !string.Equals(revision.Status, RevisionStatuses.Draft, StringComparison.Ordinal))
        {
            throw new Rejection(
                "MANUFACTURING_DEFINITION_IMMUTABLE",
                "A pinned or non-draft revision cannot be changed.",
                new Dictionary<string, string> { ["revisionId"] = revision.Id.ToString() });
        }

        var prepared = await ProductionRevisionBuilder.PrepareAsync(
            database,
            items,
            services.GetService<IUomConverter>(),
            tenantId,
            definition,
            body,
            revision.Id,
            cancellationToken);

        var lines = prepared.Lines
            .Select(x => x with { RevisionId = revision.Id })
            .ToList();
        var operations = prepared.Operations
            .Select(x => x with { RevisionId = revision.Id })
            .ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await database.BomLines
            .Where(x => x.TenantId == tenantId && x.RevisionId == revision.Id)
            .ExecuteDeleteAsync(cancellationToken);
        await database.RoutingOperations
            .Where(x => x.TenantId == tenantId && x.RevisionId == revision.Id)
            .ExecuteDeleteAsync(cancellationToken);

        var updated = revision with
        {
            RevisionCode = prepared.RevisionCode,
            EffectiveFrom = prepared.EffectiveFrom,
            EffectiveTo = prepared.EffectiveTo,
            Version = revision.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(revision).CurrentValues.SetValues(updated);
        database.BomLines.AddRange(lines);
        database.RoutingOperations.AddRange(operations);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionDefinitionRevisionUpdated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    definitionId = definition.Id,
                    revisionId = revision.Id,
                    revisionCode = updated.RevisionCode,
                    version = updated.Version,
                },
                now,
                ManufacturingRequestContext.CorrelationId(services.GetRequiredService<IHttpContextAccessor>())));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ManufacturingAudit.AppendAsync(
            services,
            new AuditEntry(
                "revision_updated",
                "ProductionDefinition",
                definition.Id,
                definition.LegalEntityId ?? Guid.Empty,
                new { revisionId = revision.Id, version = revision.Version },
                new { revisionId = revision.Id, version = updated.Version, revisionCode = updated.RevisionCode }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{updated.Version}\"";
        return Results.Ok(ProductionDefinitionQueries.RevisionView(updated, lines, operations));
    }

    internal static async Task<IResult> ActivateRevision(
        Guid productionDefinitionId,
        ActivateProductionRevisionRequest body,
        ManufacturingDbContext database,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.DefinitionManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.RevisionId is not { } revisionId || revisionId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A revision is required.",
                new Dictionary<string, string> { ["revisionId"] = "Required." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var definition = await ProductionDefinitionQueries.LockAsync(
            database,
            tenantId,
            productionDefinitionId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production definition matches the identifier.");

        var revision = await ProductionDefinitionQueries.LockRevisionAsync(
            database,
            tenantId,
            productionDefinitionId,
            revisionId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No production definition revision matches the identifier.");

        if (string.Equals(revision.Status, RevisionStatuses.Active, StringComparison.Ordinal))
        {
            throw new Rejection(
                "MANUFACTURING_REVISION_ALREADY_ACTIVE",
                "The revision is already the active revision of the definition.",
                new Dictionary<string, string> { ["revisionId"] = revision.Id.ToString() });
        }

        var activeRevisions = await database.ProductionDefinitionRevisions
            .Where(x => x.TenantId == tenantId
                && x.DefinitionId == definition.Id
                && x.Status == RevisionStatuses.Active)
            .ToListAsync(cancellationToken);

        foreach (var active in activeRevisions)
        {
            database.Entry(active).CurrentValues.SetValues(active with
            {
                Status = RevisionStatuses.Inactive,
                Version = active.Version + 1,
                UpdatedAt = now,
            });
        }

        await database.SaveChangesAsync(cancellationToken);

        var activated = revision with
        {
            Status = RevisionStatuses.Active,
            ActivatedAt = revision.ActivatedAt ?? now,
            Version = revision.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(revision).CurrentValues.SetValues(activated);

        var updatedDefinition = definition with
        {
            Version = definition.Version + 1,
            ActiveRevisionId = revision.Id,
            UpdatedAt = now,
        };

        database.Entry(definition).CurrentValues.SetValues(updatedDefinition);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionDefinitionRevisionActivated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    definitionId = definition.Id,
                    revisionId = revision.Id,
                    revisionCode = revision.RevisionCode,
                    previousRevisionId = definition.ActiveRevisionId,
                    definitionVersion = updatedDefinition.Version,
                },
                now,
                ManufacturingRequestContext.CorrelationId(services.GetRequiredService<IHttpContextAccessor>())));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (ManufacturingErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "MANUFACTURING_REVISION_CONFLICT",
                "Another revision became active for this definition.",
                new Dictionary<string, string> { ["revisionId"] = revision.Id.ToString() });
        }

        await ManufacturingAudit.AppendAsync(
            services,
            new AuditEntry(
                "revision_activated",
                "ProductionDefinition",
                definition.Id,
                definition.LegalEntityId ?? Guid.Empty,
                new { activeRevisionId = definition.ActiveRevisionId },
                new { activeRevisionId = revision.Id, definitionVersion = updatedDefinition.Version }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{updatedDefinition.Version}\"";
        return Results.Ok(await ProductionDefinitionQueries.ViewAsync(
            database,
            tenantId,
            definition.Id,
            cancellationToken,
            true));
    }

    internal static string NormalizeProductionModel(string? value)
    {
        var model = value?.Trim().ToLowerInvariant() ?? "";

        return model switch
        {
            ProductionModels.Process => ProductionModels.Process,
            ProductionModels.Discrete => ProductionModels.Discrete,
            _ => throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "The production model must be process or discrete.",
                new Dictionary<string, string> { ["productionModel"] = "process or discrete." }),
        };
    }
}
