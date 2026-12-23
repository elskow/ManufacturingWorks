using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class PriceListEntryImportHandler(
    MasterDataDbContext database,
    IAuditTrail auditTrail,
    ILegalEntityDirectory legalEntities,
    IScopeAuthorizer scopeAuthorizer) : IBulkImportHandler
{
    private static readonly string[] ImportColumns =
    [
        "legalEntityId",
        "priceListCode",
        "itemCode",
        "uomCode",
        "unitPrice",
        "effectiveFrom",
        "effectiveTo",
        "isActive",
    ];

    private static readonly string[] ImportRequiredColumns =
    [
        "legalEntityId",
        "priceListCode",
        "itemCode",
        "unitPrice",
        "effectiveFrom",
    ];

    public string Kind => "masterdata.price_list_entries";

    public string Title => "Price list entries";

    public string Permission => MasterDataPermissions.ItemManage;

    public IReadOnlyList<string> Columns => ImportColumns;

    public IReadOnlyList<string> RequiredColumns => ImportRequiredColumns;

    public async Task<IReadOnlyList<ImportIssue>> ValidateAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(context.TenantId, rows, cancellationToken);
        return prepared.Issues;
    }

    public async Task<int> ImportAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(context.TenantId, rows, cancellationToken);

        if (prepared.Issues.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_IMPORT_VALIDATION_FAILED,
                "The price-list-entry import has validation issues.");
        }

        await CurrencyCatalog.SeedAsync(database, context.TenantId, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.PriceListEntries.AddRange(prepared.Entries.Select(entry => entry.Entry));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
            when (DatabaseErrors.IsExclusionViolation(exception, "price_list_entries_active_range_excl"))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PRICE_WINDOW_OVERLAP,
                "An active price-list entry already covers this item and date range.");
        }

        await auditTrail.AppendMany(
            prepared.Entries
                .Select(entry => new AuditEntry(
                    "price-list.entry.create",
                    "price_list_entry",
                    entry.Entry.Id,
                    entry.LegalEntityId,
                    null,
                    MasterDataSupport.PriceListEntryView(entry.Entry, [])))
                .ToList(),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return prepared.Entries.Count;
    }

    private async Task<(
        List<(PriceListEntry Entry, Guid LegalEntityId)> Entries,
        List<ImportIssue> Issues)> PrepareAsync(
        Guid tenantId,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var issues = new List<ImportIssue>();
        var candidates = new List<PriceEntryCandidate>();

        foreach (var row in rows)
        {
            try
            {
                var effectiveFrom = MasterDataSupport.Date(
                    MasterDataImportSupport.Date(row.Value("effectiveFrom"), "effectiveFrom"),
                    "effectiveFrom");
                var effectiveTo = MasterDataImportSupport.OptionalDate(
                    row.Value("effectiveTo"),
                    "effectiveTo");
                MasterDataSupport.ValidateDateRange(effectiveFrom, effectiveTo);
                candidates.Add(new PriceEntryCandidate(
                    row,
                    MasterDataImportSupport.RequiredGuid(row.Value("legalEntityId"), "legalEntityId"),
                    MasterDataSupport.Code(row.Value("priceListCode"), "priceListCode"),
                    MasterDataSupport.Code(row.Value("itemCode"), "itemCode"),
                    MasterDataImportSupport.OptionalCode(row.Value("uomCode"), "uomCode"),
                    MasterDataSupport.PositivePrice(
                        MasterDataImportSupport.Decimal(row.Value("unitPrice"), "unitPrice"),
                        "unitPrice"),
                    effectiveFrom,
                    effectiveTo,
                    MasterDataImportSupport.Bool(row.Value("isActive"), "isActive", true)));
            }
            catch (Rejection rejection)
            {
                MasterDataImportSupport.AddIssue(issues, row, rejection, "priceListCode");
            }
        }

        var resolutions = await MasterDataImportSupport.ResolveAuthorizedEntitiesAsync(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            MasterDataPermissions.ItemManage,
            candidates.Select(candidate => candidate.LegalEntityId).Distinct().ToArray(),
            cancellationToken);

        var entityIds = candidates
            .Select(candidate => candidate.LegalEntityId)
            .Where(id => resolutions[id].Entity is not null)
            .Distinct()
            .ToArray();
        var priceListCodes = candidates
            .Select(candidate => candidate.PriceListCode)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var priceLists = entityIds.Length == 0 || priceListCodes.Length == 0
            ? new Dictionary<(Guid LegalEntityId, string Code), PriceList>()
            : (await database.PriceLists
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && entityIds.Contains(x.LegalEntityId)
                    && priceListCodes.Contains(x.Code))
                .ToListAsync(cancellationToken))
                .ToDictionary(x => (x.LegalEntityId, x.Code));

        var activeCurrencies = await MasterDataImportSupport.ActiveCurrencyCodesAsync(
            database,
            tenantId,
            priceLists.Values.Select(x => x.CurrencyCode),
            cancellationToken);

        var itemCodes = candidates
            .Select(candidate => candidate.ItemCode)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var items = itemCodes.Length == 0
            ? new Dictionary<string, Item>(StringComparer.Ordinal)
            : (await database.Items
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && itemCodes.Contains(x.Code))
                .ToListAsync(cancellationToken))
                .ToDictionary(x => x.Code, StringComparer.Ordinal);

        var itemIds = items.Values.Select(x => x.Id).Distinct().ToArray();
        var requestedUomCodes = candidates
            .Where(candidate => candidate.UomCode is not null)
            .Select(candidate => candidate.UomCode!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var activeUoms = requestedUomCodes.Length == 0
            ? new HashSet<string>(StringComparer.Ordinal)
            : (await database.Uoms
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.IsActive && requestedUomCodes.Contains(x.Code))
                .Select(x => x.Code)
                .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);
        var conversions = itemIds.Length == 0 || requestedUomCodes.Length == 0
            ? new Dictionary<(Guid ItemId, string UomCode), decimal>()
            : (await database.ItemUomConversions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && itemIds.Contains(x.ItemId)
                    && requestedUomCodes.Contains(x.UomCode))
                .Select(x => new { x.ItemId, x.UomCode, x.Factor })
                .ToListAsync(cancellationToken))
                .ToDictionary(x => (x.ItemId, x.UomCode), x => x.Factor);

        var candidatesReady = new List<ReadyCandidate>();

        foreach (var candidate in candidates)
        {
            var resolution = resolutions[candidate.LegalEntityId];

            if (resolution.Error is { } resolutionError)
            {
                MasterDataImportSupport.AddIssue(issues, candidate.Row, resolutionError, "legalEntityId");
                continue;
            }

            var entity = resolution.Entity!;

            if (!priceLists.TryGetValue((candidate.LegalEntityId, candidate.PriceListCode), out var priceList))
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "priceListCode",
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    $"The price list {candidate.PriceListCode} does not exist for this legal entity.");
                continue;
            }

            if (!priceList.IsActive)
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "priceListCode",
                    RejectionCodes.MASTERDATA_VALUE_INVALID,
                    "The price list is inactive.");
                continue;
            }

            if (priceList.CurrencyCode != entity.BaseCurrency
                || !activeCurrencies.Contains(priceList.CurrencyCode))
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "priceListCode",
                    RejectionCodes.MASTERDATA_VALUE_INVALID,
                    $"The price-list currency must equal the legal entity base currency {entity.BaseCurrency}.");
                continue;
            }

            if (!items.TryGetValue(candidate.ItemCode, out var item))
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "itemCode",
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    $"The item {candidate.ItemCode} does not exist.");
                continue;
            }

            if (!item.IsActive)
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "itemCode",
                    RejectionCodes.MASTERDATA_VALUE_INVALID,
                    $"The item {item.Code} is inactive.");
                continue;
            }

            var uomCode = item.BaseUomCode;
            var unitPrice = candidate.UnitPrice;

            if (candidate.UomCode is { } requestedUom && requestedUom != item.BaseUomCode)
            {
                if (!activeUoms.Contains(requestedUom))
                {
                    MasterDataImportSupport.AddIssue(
                        issues,
                        candidate.Row,
                        "uomCode",
                        RejectionCodes.MASTERDATA_UOM_UNKNOWN,
                        $"The unit of measure {requestedUom} is unknown or inactive.");
                    continue;
                }

                if (!conversions.TryGetValue((item.Id, requestedUom), out var factor))
                {
                    MasterDataImportSupport.AddIssue(
                        issues,
                        candidate.Row,
                        "uomCode",
                        RejectionCodes.MASTERDATA_CONVERSION_MISSING,
                        $"The unit {requestedUom} has no conversion to the base unit {item.BaseUomCode}.");
                    continue;
                }

                unitPrice = Amounts.RoundMoney(candidate.UnitPrice * factor);
            }

            candidatesReady.Add(new ReadyCandidate(
                candidate.Row,
                new PriceListEntry
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    PriceListId = priceList.Id,
                    Version = 1,
                    ItemId = item.Id,
                    UomCode = uomCode,
                    UnitPrice = unitPrice,
                    EffectiveFrom = candidate.EffectiveFrom,
                    EffectiveTo = candidate.EffectiveTo,
                    IsActive = candidate.IsActive,
                },
                entity.LegalEntityId));
        }

        var overlapRows = FindFileOverlaps(candidatesReady);

        var listIds = candidatesReady
            .Where(candidate => candidate.Entry.IsActive)
            .Select(candidate => candidate.Entry.PriceListId)
            .Distinct()
            .ToArray();
        var entryItemIds = candidatesReady
            .Where(candidate => candidate.Entry.IsActive)
            .Select(candidate => candidate.Entry.ItemId)
            .Distinct()
            .ToArray();
        var existingWindows = listIds.Length == 0 || entryItemIds.Length == 0
            ? new List<ExistingWindow>()
            : await database.PriceListEntries
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.IsActive
                    && listIds.Contains(x.PriceListId)
                    && entryItemIds.Contains(x.ItemId))
                .Select(x => new ExistingWindow(
                    x.PriceListId,
                    x.ItemId,
                    x.UomCode,
                    x.EffectiveFrom,
                    x.EffectiveTo))
                .ToListAsync(cancellationToken);
        var existingByKey = existingWindows
            .GroupBy(x => (x.PriceListId, x.ItemId, x.UomCode))
            .ToDictionary(group => group.Key, group => group.ToList());

        var preparedEntries = new List<(PriceListEntry Entry, Guid LegalEntityId)>();

        foreach (var candidate in candidatesReady)
        {
            if (overlapRows.Contains(candidate.Row.RowNumber))
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "effectiveFrom",
                    RejectionCodes.MASTERDATA_PRICE_WINDOW_OVERLAP,
                    "This entry overlaps another active entry for the same price list, item, and unit.");
                continue;
            }

            if (candidate.Entry.IsActive
                && existingByKey.TryGetValue(
                    (candidate.Entry.PriceListId, candidate.Entry.ItemId, candidate.Entry.UomCode),
                    out var windows)
                && windows.Any(window => Overlaps(
                    candidate.Entry.EffectiveFrom,
                    candidate.Entry.EffectiveTo,
                    window.EffectiveFrom,
                    window.EffectiveTo)))
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "effectiveFrom",
                    RejectionCodes.MASTERDATA_PRICE_WINDOW_OVERLAP,
                    "An active price-list entry already covers this item and date range.");
                continue;
            }

            preparedEntries.Add((candidate.Entry, candidate.LegalEntityId));
        }

        return (preparedEntries, issues);
    }

    private static HashSet<int> FindFileOverlaps(IReadOnlyList<ReadyCandidate> candidates)
    {
        var overlapRows = new HashSet<int>();

        foreach (var group in candidates
            .Where(candidate => candidate.Entry.IsActive)
            .GroupBy(candidate => (
                candidate.Entry.PriceListId,
                candidate.Entry.ItemId,
                candidate.Entry.UomCode)))
        {
            var active = group.ToList();

            for (var leftIndex = 0; leftIndex < active.Count; leftIndex++)
            {
                for (var rightIndex = leftIndex + 1; rightIndex < active.Count; rightIndex++)
                {
                    var left = active[leftIndex];
                    var right = active[rightIndex];

                    if (!Overlaps(
                        left.Entry.EffectiveFrom,
                        left.Entry.EffectiveTo,
                        right.Entry.EffectiveFrom,
                        right.Entry.EffectiveTo))
                    {
                        continue;
                    }

                    overlapRows.Add(left.Row.RowNumber);
                    overlapRows.Add(right.Row.RowNumber);
                }
            }
        }

        return overlapRows;
    }

    private static bool Overlaps(
        DateOnly from,
        DateOnly? to,
        DateOnly otherFrom,
        DateOnly? otherTo) =>
        (otherTo is null || from <= otherTo.Value)
        && (to is null || otherFrom <= to.Value);

    private sealed record PriceEntryCandidate(
        ImportRow Row,
        Guid LegalEntityId,
        string PriceListCode,
        string ItemCode,
        string? UomCode,
        decimal UnitPrice,
        DateOnly EffectiveFrom,
        DateOnly? EffectiveTo,
        bool IsActive);

    private sealed record ReadyCandidate(
        ImportRow Row,
        PriceListEntry Entry,
        Guid LegalEntityId);

    private sealed record ExistingWindow(
        Guid PriceListId,
        Guid ItemId,
        string UomCode,
        DateOnly EffectiveFrom,
        DateOnly? EffectiveTo);
}
