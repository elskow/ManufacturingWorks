using System.Globalization;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

public sealed class BomImportHandler(
    ManufacturingDbContext database,
    IItemCatalog items,
    ILegalEntityDirectory legalEntities,
    IScopeAuthorizer scopeAuthorizer,
    IUomConverter uomConverter,
    IAuditTrail auditTrail) : IBulkImportHandler
{
    private static readonly string[] ImportColumns =
    [
        "rowType",
        "definitionCode",
        "definitionName",
        "legalEntityId",
        "outputItemCode",
        "revisionCode",
        "effectiveFrom",
        "effectiveTo",
        "componentItemCode",
        "quantity",
        "uom",
        "scrapFactor",
        "issuePolicy",
        "operationSequence",
        "workCenterCode",
        "setupMinutes",
        "runTimeMinutesPerUnit",
        "instructions"
    ];

    private static readonly string[] ImportRequiredColumns =
    [
        "rowType",
        "definitionCode"
    ];

    public string Kind => "manufacturing.boms";

    public string Title => "Discrete BOM definitions and revisions";

    public string Permission => ManufacturingPermissions.BomManage;

    public IReadOnlyList<string> Columns => ImportColumns;

    public IReadOnlyList<string> RequiredColumns => ImportRequiredColumns;

    public async Task<IReadOnlyList<ImportIssue>> ValidateAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(context, rows, cancellationToken);
        return prepared.Issues;
    }

    public async Task<int> ImportAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(context, rows, cancellationToken);

        if (prepared.Issues.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_IMPORT_VALIDATION_FAILED,
                "The BOM import has validation issues.");
        }

        var now = prepared.PreparedAt;
        var audits = new List<AuditEntry>();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        foreach (var preparedDefinition in prepared.Definitions)
        {
            var definition = preparedDefinition.Definition;

            if (preparedDefinition.IsNew)
            {
                database.ProductionDefinitions.Add(definition);
                var createdEventId = Guid.NewGuid();
                OutboxWriter<OutboxMessage>.Add(
                    database,
                    OutboxWriter<OutboxMessage>.Create(
                        context.TenantId,
                        createdEventId,
                        "ProductionDefinitionCreated",
                        new
                        {
                            eventId = createdEventId,
                            tenantId = context.TenantId,
                            occurredAt = now,
                            definitionId = definition.Id,
                            definition.Code,
                            definition.ItemId,
                            definition.LegalEntityId,
                            definition.ProductionModel
                        },
                        now,
                        context.CorrelationId));
                audits.Add(new AuditEntry(
                    "created",
                    "ProductionDefinition",
                    definition.Id,
                    definition.LegalEntityId ?? Guid.Empty,
                    null,
                    new
                    {
                        definition.Code,
                        definition.ItemId,
                        definition.ProductionModel
                    }));
            }
            else if (preparedDefinition.DefinitionChanged)
            {
                database.ProductionDefinitions.Update(definition);
            }

            foreach (var preparedRevision in preparedDefinition.Revisions)
            {
                var revision = preparedRevision.Revision;
                database.ProductionDefinitionRevisions.Add(revision);
                database.BomLines.AddRange(preparedRevision.Lines);
                database.RoutingOperations.AddRange(preparedRevision.Operations);

                var revisionEventId = Guid.NewGuid();
                OutboxWriter<OutboxMessage>.Add(
                    database,
                    OutboxWriter<OutboxMessage>.Create(
                        context.TenantId,
                        revisionEventId,
                        "ProductionDefinitionRevisionCreated",
                        new
                        {
                            eventId = revisionEventId,
                            tenantId = context.TenantId,
                            occurredAt = now,
                            definitionId = definition.Id,
                            revisionId = revision.Id,
                            revision.RevisionCode,
                            lineCount = preparedRevision.Lines.Count,
                            operationCount = preparedRevision.Operations.Count
                        },
                        now,
                        context.CorrelationId));
                audits.Add(new AuditEntry(
                    "revision_created",
                    "ProductionDefinition",
                    definition.Id,
                    definition.LegalEntityId ?? Guid.Empty,
                    null,
                    new
                    {
                        revisionId = revision.Id,
                        revision.RevisionCode,
                        lineCount = preparedRevision.Lines.Count,
                        operationCount = preparedRevision.Operations.Count
                    }));

                if (string.Equals(revision.Status, RevisionStatuses.Active, StringComparison.Ordinal))
                {
                    var activatedEventId = Guid.NewGuid();
                    OutboxWriter<OutboxMessage>.Add(
                        database,
                        OutboxWriter<OutboxMessage>.Create(
                            context.TenantId,
                            activatedEventId,
                            "ProductionDefinitionRevisionActivated",
                            new
                            {
                                eventId = activatedEventId,
                                tenantId = context.TenantId,
                                occurredAt = now,
                                definitionId = definition.Id,
                                revisionId = revision.Id,
                                revisionCode = revision.RevisionCode,
                                previousRevisionId = preparedDefinition.PreviousActiveRevisionId,
                                definitionVersion = definition.Version
                            },
                            now,
                            context.CorrelationId));
                    audits.Add(new AuditEntry(
                        "revision_activated",
                        "ProductionDefinition",
                        definition.Id,
                        definition.LegalEntityId ?? Guid.Empty,
                        new { activeRevisionId = preparedDefinition.PreviousActiveRevisionId },
                        new { activeRevisionId = revision.Id, definitionVersion = definition.Version }));
                }
            }
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            var constraint = DatabaseErrors.UniqueViolationConstraint(exception);

            if (string.Equals(constraint, "ux_production_definitions_scope", StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_DEFINITION_DUPLICATE,
                    "A production definition already covers this item, facility, and model scope.");
            }

            if (string.Equals(constraint, "ix_production_definitions_tenant_id_code", StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_DEFINITION_CODE_DUPLICATE,
                    "A production definition with this code already exists.");
            }

            if (string.Equals(
                    constraint,
                    "ix_production_definition_revisions_tenant_id_definition_id_revision_code",
                    StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_REVISION_CODE_DUPLICATE,
                    "A revision with this code already exists for the definition.");
            }

            throw new Rejection(
                RejectionCodes.MANUFACTURING_REVISION_CONFLICT,
                "Another revision became active for this definition.");
        }

        await auditTrail.AppendMany(audits, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return prepared.Definitions.Sum(definition => definition.Revisions.Count);
    }

    private async Task<PreparedImport> PrepareAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var tenantId = context.TenantId;
        var now = DateTimeOffset.UtcNow;
        var issues = new List<ImportIssue>();
        var issueRows = new HashSet<int>();
        var entries = new List<RowEntry>();

        void AddIssue(ImportRow row, string field, string code, string message)
        {
            issues.Add(new ImportIssue(row.RowNumber, field, code, message));
            issueRows.Add(row.RowNumber);
        }

        void EnsureGroupInvalid(IEnumerable<RowEntry> group, string field, string code, string message)
        {
            foreach (var entry in group)
            {
                if (!issueRows.Contains(entry.Row.RowNumber))
                {
                    AddIssue(entry.Row, field, code, message);
                }
            }
        }

        void MarkAll(IEnumerable<RowEntry> group, string field, string code, string message)
        {
            foreach (var entry in group)
            {
                AddIssue(entry.Row, field, code, message);
            }
        }

        foreach (var row in rows)
        {
            RowKind? kind = null;
            string? definitionCode = null;
            string? revisionCode = null;
            ParsedRow? parsed = null;

            try
            {
                var kindText = ImportParsing.RequiredText(row.Value("rowType"), "rowType", 16).ToLowerInvariant();
                kind = kindText switch
                {
                    "definition" => RowKind.Definition,
                    "revision" => RowKind.Revision,
                    "line" => RowKind.Line,
                    "operation" => RowKind.Operation,
                    _ => throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "rowType must be definition, revision, line, or operation.",
                        new Dictionary<string, string> { ["rowType"] = "definition, revision, line, or operation." })
                };
                definitionCode = ImportParsing.RequiredCode(row.Value("definitionCode"), "definitionCode");

                if (kind == RowKind.Definition)
                {
                    if (!string.IsNullOrWhiteSpace(row.Value("revisionCode")))
                    {
                        throw new Rejection(
                            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                            "Leave revisionCode blank on definition rows.",
                            new Dictionary<string, string> { ["revisionCode"] = "Blank on definition rows." });
                    }
                }
                else
                {
                    revisionCode = ImportParsing.RequiredCode(row.Value("revisionCode"), "revisionCode");
                }

                parsed = Parse(row, kind.Value, definitionCode, revisionCode);
            }
            catch (Rejection rejection)
            {
                var field = rejection.Fields?.Keys.FirstOrDefault();
                AddIssue(row, string.IsNullOrWhiteSpace(field) ? "rowType" : field, rejection.Code, rejection.Message);
            }

            entries.Add(new RowEntry(row, kind, definitionCode, revisionCode, parsed));
        }

        var itemCodes = entries
            .Where(entry => entry.Parsed is not null)
            .SelectMany(entry => new[] { entry.Parsed!.OutputItemCode, entry.Parsed.ComponentItemCode })
            .Where(code => code is not null)
            .Select(code => code!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var itemMap = itemCodes.Length == 0
            ? new Dictionary<string, ItemSnapshot>(StringComparer.Ordinal)
            : (await items.GetByCodes(tenantId, itemCodes, cancellationToken)).ToDictionary(
                pair => pair.Key,
                pair => pair.Value,
                StringComparer.Ordinal);

        var definitionGroups = entries
            .Where(entry => entry.DefinitionCode is not null)
            .GroupBy(entry => entry.DefinitionCode!, StringComparer.Ordinal)
            .ToList();

        var definitionCodes = definitionGroups.Select(group => group.Key).ToArray();
        var existingDefinitions = definitionCodes.Length == 0
            ? new Dictionary<string, ProductionDefinition>(StringComparer.Ordinal)
            : await database.ProductionDefinitions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && definitionCodes.Contains(x.Code))
                .ToDictionaryAsync(x => x.Code, StringComparer.Ordinal, cancellationToken);

        var entityIds = definitionGroups
            .Where(group => group.Any(entry => entry.Parsed is not null && entry.Kind == RowKind.Definition))
            .Select(group => group.First(entry => entry.Parsed is not null && entry.Kind == RowKind.Definition).Parsed!.LegalEntityId!.Value)
            .Distinct()
            .ToArray();
        var entityErrors = new Dictionary<Guid, Rejection>();
        var entities = new Dictionary<Guid, LegalEntitySnapshot>();

        foreach (var entityId in entityIds)
        {
            try
            {
                await scopeAuthorizer.Demand(ManufacturingPermissions.BomManage, entityId, cancellationToken);
                var entity = await legalEntities.GetForTenant(tenantId, entityId, cancellationToken);
                ManufacturingFormat.EnsureActive(entity);
                entities[entityId] = entity;
            }
            catch (Rejection rejection)
            {
                entityErrors[entityId] = rejection;
            }
        }

        var resolvedDefinitions = new List<ResolvedDefinition>();

        foreach (var group in definitionGroups)
        {
            var groupEntries = group.ToList();

            if (group.Any(entry => entry.Parsed is null))
            {
                EnsureGroupInvalid(
                    groupEntries,
                    "definitionCode",
                    RejectionCodes.PLATFORM_IMPORT_VALIDATION_FAILED,
                    "The definition group contains invalid rows.");
                continue;
            }

            var definitionEntries = groupEntries.Where(entry => entry.Kind == RowKind.Definition).ToList();

            if (definitionEntries.Count != 1)
            {
                MarkAll(
                    groupEntries,
                    "definitionCode",
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A definition group requires exactly one definition row.");
                continue;
            }

            var definitionRow = definitionEntries[0];
            var definition = definitionRow.Parsed!;
            var entityId = definition.LegalEntityId!.Value;

            if (entityErrors.TryGetValue(entityId, out var entityError))
            {
                MarkAll(
                    groupEntries,
                    "legalEntityId",
                    entityError.Code,
                    entityError.Message);
                continue;
            }

            if (!itemMap.TryGetValue(definition.OutputItemCode!, out var outputItem))
            {
                MarkAll(
                    groupEntries,
                    "outputItemCode",
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    $"Item {definition.OutputItemCode} does not exist.");
                continue;
            }

            if (!outputItem.IsActive)
            {
                MarkAll(
                    groupEntries,
                    "outputItemCode",
                    RejectionCodes.MANUFACTURING_ITEM_INACTIVE,
                    $"Item {outputItem.Code} is inactive.");
                continue;
            }

            if (!ManufacturingItems.IsProductionItem(outputItem))
            {
                MarkAll(
                    groupEntries,
                    "outputItemCode",
                    RejectionCodes.MANUFACTURING_TYPE_MISMATCH,
                    "A BOM definition applies only to a semi-finished or finished-good item.");
                continue;
            }

            existingDefinitions.TryGetValue(group.Key, out var existing);

            if (existing is not null)
            {
                if (!string.Equals(existing.ProductionModel, ProductionModels.Discrete, StringComparison.Ordinal))
                {
                    MarkAll(
                        groupEntries,
                        "definitionCode",
                        RejectionCodes.MANUFACTURING_TYPE_MISMATCH,
                        "This import handles discrete BOM definitions only.");
                    continue;
                }

                if (existing.LegalEntityId != entityId)
                {
                    MarkAll(
                        groupEntries,
                        "legalEntityId",
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "The existing definition belongs to another legal entity.");
                    continue;
                }

                if (existing.ItemId != outputItem.ItemId)
                {
                    MarkAll(
                        groupEntries,
                        "outputItemCode",
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "The existing definition produces another item.");
                    continue;
                }
            }
            else
            {
                var scopeExists = await database.ProductionDefinitions
                    .AsNoTracking()
                    .AnyAsync(
                        x => x.TenantId == tenantId
                            && x.ItemId == outputItem.ItemId
                            && x.LegalEntityId == entityId
                            && x.FacilityId == null
                            && x.ProductionModel == ProductionModels.Discrete,
                        cancellationToken);

                if (scopeExists)
                {
                    MarkAll(
                        groupEntries,
                        "outputItemCode",
                        RejectionCodes.MANUFACTURING_DEFINITION_DUPLICATE,
                        "A discrete definition already covers this item and legal entity without a facility.");
                    continue;
                }

                existing = new ProductionDefinition
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    Version = 1,
                    Code = group.Key,
                    Name = definition.DefinitionName ?? $"{outputItem.Code} {ProductionModels.Discrete}",
                    ItemId = outputItem.ItemId,
                    LegalEntityId = entityId,
                    FacilityId = null,
                    ProductionModel = ProductionModels.Discrete,
                    Status = DefinitionStatuses.Active,
                    ActiveRevisionId = null,
                    CreatedAt = now,
                    UpdatedAt = now
                };
            }

            resolvedDefinitions.Add(new ResolvedDefinition(
                group.Key,
                existing,
                existingDefinitions.ContainsKey(group.Key) is false,
                entityId,
                groupEntries));
        }

        var workCenterCodes = resolvedDefinitions
            .SelectMany(definition => definition.Entries
                .Where(entry => entry.Kind == RowKind.Operation && entry.Parsed is not null)
                .Select(entry => entry.Parsed!.WorkCenterCode!))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var workCenterEntityIds = resolvedDefinitions.Select(definition => definition.LegalEntityId).Distinct().ToArray();
        var workCenters = workCenterCodes.Length == 0 || workCenterEntityIds.Length == 0
            ? new Dictionary<(Guid LegalEntityId, string Code), WorkCenter>()
            : (await database.WorkCenters
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && workCenterEntityIds.Contains(x.LegalEntityId)
                    && workCenterCodes.Contains(x.Code))
                .ToListAsync(cancellationToken))
                .ToDictionary(x => (x.LegalEntityId, x.Code));

        var existingDefinitionIds = resolvedDefinitions
            .Where(definition => !definition.IsNew)
            .Select(definition => definition.Definition.Id)
            .Distinct()
            .ToArray();
        var existingRevisionKeys = existingDefinitionIds.Length == 0
            ? new HashSet<(Guid DefinitionId, string RevisionCode)>()
            : (await database.ProductionDefinitionRevisions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && existingDefinitionIds.Contains(x.DefinitionId))
                .Select(x => new { x.DefinitionId, x.RevisionCode })
                .ToListAsync(cancellationToken))
                .Select(x => (x.DefinitionId, x.RevisionCode))
                .ToHashSet();

        var preparedDefinitions = new List<PreparedDefinition>();

        foreach (var resolved in resolvedDefinitions)
        {
            var revisionGroups = resolved.Entries
                .Where(entry => entry.Kind != RowKind.Definition)
                .GroupBy(entry => entry.RevisionCode!, StringComparer.Ordinal)
                .ToList();

            if (revisionGroups.Count == 0)
            {
                MarkAll(
                    resolved.Entries,
                    "revisionCode",
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A BOM import requires at least one revision row for each definition.");
                continue;
            }

            var preparedRevisions = new List<PreparedRevision>();

            foreach (var revisionGroup in revisionGroups)
            {
                var revisionEntries = revisionGroup.ToList();

                if (revisionEntries.Any(entry => entry.Parsed is null))
                {
                    EnsureGroupInvalid(
                        revisionEntries,
                        "revisionCode",
                        RejectionCodes.PLATFORM_IMPORT_VALIDATION_FAILED,
                        "The BOM revision group contains invalid rows.");
                    continue;
                }

                var revisionRows = revisionEntries.Where(entry => entry.Kind == RowKind.Revision).ToList();

                if (revisionRows.Count != 1)
                {
                    MarkAll(
                        revisionEntries,
                        "revisionCode",
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "A revision group requires exactly one revision row.");
                    continue;
                }

                var lineEntries = revisionEntries
                    .Where(entry => entry.Kind == RowKind.Line)
                    .OrderBy(entry => entry.Row.RowNumber)
                    .ToList();
                var operationEntries = revisionEntries
                    .Where(entry => entry.Kind == RowKind.Operation)
                    .OrderBy(entry => entry.Row.RowNumber)
                    .ToList();

                if (lineEntries.Count == 0)
                {
                    MarkAll(
                        revisionEntries,
                        "componentItemCode",
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "A revision requires at least one line row.");
                    continue;
                }

                if (operationEntries.Count == 0)
                {
                    MarkAll(
                        revisionEntries,
                        "operationSequence",
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "A revision requires at least one operation row.");
                    continue;
                }

                var reconciliation = new Dictionary<RowEntry, ItemSnapshot>();

                foreach (var lineEntry in lineEntries)
                {
                    var line = lineEntry.Parsed!;

                    if (!itemMap.TryGetValue(line.ComponentItemCode!, out var componentItem))
                    {
                        AddIssue(
                            lineEntry.Row,
                            "componentItemCode",
                            RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                            $"Item {line.ComponentItemCode} does not exist.");
                        continue;
                    }

                    if (!componentItem.IsActive)
                    {
                        AddIssue(
                            lineEntry.Row,
                            "componentItemCode",
                            RejectionCodes.MANUFACTURING_ITEM_INACTIVE,
                            $"Item {componentItem.Code} is inactive.");
                        continue;
                    }

                    reconciliation[lineEntry] = componentItem;
                }

                if (reconciliation.Count != lineEntries.Count)
                {
                    EnsureGroupInvalid(
                        revisionEntries,
                        "revisionCode",
                        RejectionCodes.PLATFORM_IMPORT_VALIDATION_FAILED,
                        "The BOM revision group contains invalid rows.");
                    continue;
                }

                var workCenterMap = new Dictionary<RowEntry, WorkCenter>();

                foreach (var operationEntry in operationEntries)
                {
                    var operation = operationEntry.Parsed!;
                    var key = (resolved.LegalEntityId, operation.WorkCenterCode!);

                    if (!workCenters.TryGetValue(key, out var workCenter)
                        || !string.Equals(workCenter.Status, DefinitionStatuses.Active, StringComparison.Ordinal))
                    {
                        AddIssue(
                            operationEntry.Row,
                            "workCenterCode",
                            RejectionCodes.MANUFACTURING_WORK_CENTER_SCOPE_INVALID,
                            "The work center does not exist, is inactive, or belongs to another legal entity.");
                        continue;
                    }

                    workCenterMap[operationEntry] = workCenter;
                }

                if (workCenterMap.Count != operationEntries.Count)
                {
                    EnsureGroupInvalid(
                        revisionEntries,
                        "revisionCode",
                        RejectionCodes.PLATFORM_IMPORT_VALIDATION_FAILED,
                        "The BOM revision group contains invalid rows.");
                    continue;
                }

                var revisionRow = revisionRows[0];
                var revision = revisionRow.Parsed!;

                if (!resolved.IsNew && existingRevisionKeys.Contains((resolved.Definition.Id, revision.RevisionCode!)))
                {
                    AddIssue(
                        revisionRow.Row,
                        "revisionCode",
                        RejectionCodes.MANUFACTURING_REVISION_CODE_DUPLICATE,
                        $"Revision {revision.RevisionCode} already exists for definition {resolved.Code}.");
                    EnsureGroupInvalid(
                        revisionEntries,
                        "revisionCode",
                        RejectionCodes.MANUFACTURING_REVISION_CODE_DUPLICATE,
                        $"Revision {revision.RevisionCode} already exists for definition {resolved.Code}.");
                    continue;
                }

                var linePayloads = new List<ProductionLinePayload>(lineEntries.Count);
                foreach (var lineEntry in lineEntries)
                {
                    var line = lineEntry.Parsed!;
                    var component = reconciliation[lineEntry];
                    linePayloads.Add(new ProductionLinePayload(
                        null,
                        component.ItemId,
                        new QuantityPayload(
                            line.Quantity!.Value.ToString(CultureInfo.InvariantCulture),
                            line.Uom ?? component.BaseUom),
                        line.ScrapFactor,
                        line.IssuePolicy,
                        null,
                        null,
                        null));
                }

                var operationPayloads = new List<RoutingOperationPayload>(operationEntries.Count);
                foreach (var operationEntry in operationEntries)
                {
                    var operation = operationEntry.Parsed!;
                    operationPayloads.Add(new RoutingOperationPayload(
                        operation.OperationSequence!.Value,
                        workCenterMap[operationEntry].Id,
                        operation.SetupMinutes,
                        operation.RunTimeMinutesPerUnit!.Value.ToString(CultureInfo.InvariantCulture),
                        operation.Instructions));
                }

                var request = new CreateProductionDefinitionRevisionRequest(
                    revision.RevisionCode,
                    revision.EffectiveFrom,
                    revision.EffectiveTo,
                    linePayloads,
                    operationPayloads);

                try
                {
                    var prepared = await ProductionRevisionBuilder.PrepareAsync(
                        database,
                        items,
                        uomConverter,
                        tenantId,
                        resolved.Definition,
                        request,
                        null,
                        cancellationToken);
                    var revisionId = Guid.NewGuid();
                    var revisionEntity = new ProductionDefinitionRevision
                    {
                        Id = revisionId,
                        TenantId = tenantId,
                        DefinitionId = resolved.Definition.Id,
                        RevisionCode = prepared.RevisionCode,
                        Status = RevisionStatuses.Draft,
                        EffectiveFrom = prepared.EffectiveFrom,
                        EffectiveTo = prepared.EffectiveTo,
                        Version = 1,
                        ActivatedAt = null,
                        LockedAt = null,
                        CreatedAt = now,
                        UpdatedAt = now
                    };
                    var lines = prepared.Lines.Select(line => line with { RevisionId = revisionId }).ToList();
                    var operations = prepared.Operations.Select(operation => operation with { RevisionId = revisionId }).ToList();
                    preparedRevisions.Add(new PreparedRevision(revisionEntity, lines, operations));
                }
                catch (Rejection rejection)
                {
                    var fields = rejection.Fields ?? new Dictionary<string, string>();
                    var mapped = false;

                    foreach (var (field, message) in fields)
                    {
                        var targetRow = MapRevisionRow(field, revisionRow, lineEntries, operationEntries);

                        if (targetRow is not null)
                        {
                            mapped = true;
                            AddIssue(targetRow.Row, MapCsvField(field), rejection.Code, message);
                        }
                    }

                    if (!mapped)
                    {
                        AddIssue(revisionRow.Row, "revisionCode", rejection.Code, rejection.Message);
                    }

                    EnsureGroupInvalid(
                        revisionEntries,
                        "revisionCode",
                        rejection.Code,
                        rejection.Message);
                }
            }

            if (resolved.Entries.Any(entry => issueRows.Contains(entry.Row.RowNumber)))
            {
                EnsureGroupInvalid(
                    resolved.Entries,
                    "definitionCode",
                    RejectionCodes.PLATFORM_IMPORT_VALIDATION_FAILED,
                    "The definition group contains invalid rows.");
                continue;
            }

            var hasActive = !resolved.IsNew && resolved.Definition.ActiveRevisionId is not null;
            var activate = !hasActive && preparedRevisions.Count == 1;
            var definition = resolved.Definition;
            var changed = false;

            if (activate)
            {
                var only = preparedRevisions[0];
                var activeRevision = only.Revision with
                {
                    Status = RevisionStatuses.Active,
                    ActivatedAt = now,
                    Version = only.Revision.Version + 1,
                    UpdatedAt = now
                };
                preparedRevisions[0] = only with { Revision = activeRevision };
                definition = definition with
                {
                    ActiveRevisionId = activeRevision.Id,
                    Version = definition.Version + 1,
                    UpdatedAt = now
                };
                changed = true;
            }

            preparedDefinitions.Add(new PreparedDefinition(
                definition,
                resolved.IsNew,
                changed,
                resolved.IsNew ? null : resolved.Definition.ActiveRevisionId,
                preparedRevisions));
        }

        return new PreparedImport(now, preparedDefinitions, issues);
    }

    private static ParsedRow Parse(ImportRow row, RowKind kind, string definitionCode, string? revisionCode)
    {
        switch (kind)
        {
            case RowKind.Definition:
                return new ParsedRow(
                    kind,
                    definitionCode,
                    null,
                    ImportParsing.OptionalText(row.Value("definitionName"), "definitionName", 128),
                    ImportParsing.RequiredGuid(row.Value("legalEntityId"), "legalEntityId"),
                    ImportParsing.RequiredCode(row.Value("outputItemCode"), "outputItemCode"),
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null);

            case RowKind.Revision:
            {
                var effectiveFrom = ImportParsing.Date(row.Value("effectiveFrom"), "effectiveFrom");
                var effectiveTo = ImportParsing.OptionalDate(row.Value("effectiveTo"), "effectiveTo");

                if (effectiveTo is { } end && end < effectiveFrom)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "effectiveTo may not precede effectiveFrom.",
                        new Dictionary<string, string> { ["effectiveTo"] = "On or after effectiveFrom." });
                }

                return new ParsedRow(
                    kind,
                    definitionCode,
                    revisionCode,
                    null,
                    null,
                    null,
                    effectiveFrom,
                    effectiveTo,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null);
            }

            case RowKind.Line:
            {
                var quantity = ImportParsing.Decimal(row.Value("quantity"), "quantity");

                if (quantity <= 0m)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "quantity must be greater than zero.",
                        new Dictionary<string, string> { ["quantity"] = "Greater than zero." });
                }

                return new ParsedRow(
                    kind,
                    definitionCode,
                    revisionCode,
                    null,
                    null,
                    null,
                    null,
                    null,
                    ImportParsing.RequiredCode(row.Value("componentItemCode"), "componentItemCode"),
                    Amounts.RoundQuantity(quantity),
                    ImportParsing.OptionalCode(row.Value("uom"), "uom", 16),
                    ImportParsing.OptionalText(row.Value("scrapFactor"), "scrapFactor", 32),
                    ImportParsing.OptionalText(row.Value("issuePolicy"), "issuePolicy", 16),
                    null,
                    null,
                    null,
                    null,
                    null);
            }

            default:
            {
                var sequence = ImportParsing.Int(row.Value("operationSequence"), "operationSequence");
                var setupMinutes = ImportParsing.OptionalInt(row.Value("setupMinutes"), "setupMinutes");
                var runTime = ImportParsing.Decimal(row.Value("runTimeMinutesPerUnit"), "runTimeMinutesPerUnit");

                if (setupMinutes is < 0)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "setupMinutes may not be negative.",
                        new Dictionary<string, string> { ["setupMinutes"] = "Not negative." });
                }

                if (runTime < 0m)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "runTimeMinutesPerUnit may not be negative.",
                        new Dictionary<string, string> { ["runTimeMinutesPerUnit"] = "Not negative." });
                }

                return new ParsedRow(
                    kind,
                    definitionCode,
                    revisionCode,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    sequence,
                    ImportParsing.RequiredCode(row.Value("workCenterCode"), "workCenterCode"),
                    setupMinutes,
                    runTime,
                    ImportParsing.OptionalText(row.Value("instructions"), "instructions", 2000));
            }
        }
    }

    private static RowEntry? MapRevisionRow(
        string field,
        RowEntry revisionRow,
        IReadOnlyList<RowEntry> lineEntries,
        IReadOnlyList<RowEntry> operationEntries)
    {
        if (TryMapIndexedRow(field, "lines", lineEntries, out var lineRow))
        {
            return lineRow;
        }

        if (TryMapIndexedRow(field, "operations", operationEntries, out var operationRow))
        {
            return operationRow;
        }

        return field is "lines" or "operations" or "effectiveFrom" or "effectiveTo" or "revisionCode"
            ? revisionRow
            : null;
    }

    private static bool TryMapIndexedRow(
        string field,
        string prefix,
        IReadOnlyList<RowEntry> entries,
        out RowEntry? row)
    {
        row = null;

        if (!field.StartsWith($"{prefix}.", StringComparison.Ordinal))
        {
            return false;
        }

        var remainder = field[(prefix.Length + 1)..];
        var dot = remainder.IndexOf('.');
        var indexText = dot < 0 ? remainder : remainder[..dot];

        if (!int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            || index < 0
            || index >= entries.Count)
        {
            return false;
        }

        row = entries[index];
        return true;
    }

    private static string MapCsvField(string field)
    {
        var last = field.Split('.').LastOrDefault() ?? field;

        return last switch
        {
            "itemId" => "componentItemCode",
            "quantity" => "quantity",
            "uom" => "uom",
            "scrapFactor" => "scrapFactor",
            "issuePolicy" => "issuePolicy",
            "sequence" => "operationSequence",
            "workCenterId" => "workCenterCode",
            "setupMinutes" => "setupMinutes",
            "runTimeMinutesPerUnit" => "runTimeMinutesPerUnit",
            "instructions" => "instructions",
            "effectiveFrom" => "effectiveFrom",
            "effectiveTo" => "effectiveTo",
            _ => field
        };
    }

    private enum RowKind
    {
        Definition,
        Revision,
        Line,
        Operation
    }

    private sealed record ParsedRow(
        RowKind Kind,
        string DefinitionCode,
        string? RevisionCode,
        string? DefinitionName,
        Guid? LegalEntityId,
        string? OutputItemCode,
        DateOnly? EffectiveFrom,
        DateOnly? EffectiveTo,
        string? ComponentItemCode,
        decimal? Quantity,
        string? Uom,
        string? ScrapFactor,
        string? IssuePolicy,
        int? OperationSequence,
        string? WorkCenterCode,
        int? SetupMinutes,
        decimal? RunTimeMinutesPerUnit,
        string? Instructions);

    private sealed record RowEntry(
        ImportRow Row,
        RowKind? Kind,
        string? DefinitionCode,
        string? RevisionCode,
        ParsedRow? Parsed);

    private sealed record ResolvedDefinition(
        string Code,
        ProductionDefinition Definition,
        bool IsNew,
        Guid LegalEntityId,
        List<RowEntry> Entries);

    private sealed record PreparedRevision(
        ProductionDefinitionRevision Revision,
        List<BomLine> Lines,
        List<RoutingOperation> Operations);

    private sealed record PreparedDefinition(
        ProductionDefinition Definition,
        bool IsNew,
        bool DefinitionChanged,
        Guid? PreviousActiveRevisionId,
        List<PreparedRevision> Revisions);

    private sealed record PreparedImport(
        DateTimeOffset PreparedAt,
        List<PreparedDefinition> Definitions,
        List<ImportIssue> Issues);
}
