using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class ItemImportHandler(
    MasterDataDbContext database,
    IAuditTrail auditTrail) : IBulkImportHandler
{
    private static readonly string[] ImportColumns =
    [
        "code",
        "name",
        "itemType",
        "baseUom",
        "categoryCode",
        "trackingPolicy",
        "expiryRequired",
        "shelfLifeDays",
        "description",
    ];

    private static readonly string[] ImportRequiredColumns =
    [
        "code",
        "name",
        "itemType",
        "baseUom",
    ];

    public string Kind => "masterdata.items";

    public string Title => "Items";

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
                "The item import has validation issues.");
        }

        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.Items.AddRange(prepared.Items);

        foreach (var item in prepared.Items)
        {
            var eventId = Guid.NewGuid();
            MasterDataSupport.Enqueue(
                database,
                eventId,
                context.TenantId,
                "ItemCreated",
                MasterDataSupport.ItemEvent(eventId, context.TenantId, item),
                now,
                context.CorrelationId);
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                "An item code already exists in this tenant.");
        }

        await auditTrail.AppendMany(
            prepared.Items
                .Select(item => new AuditEntry(
                    "item.create",
                    "item",
                    item.Id,
                    Guid.Empty,
                    null,
                    MasterDataSupport.View(item)))
                .ToList(),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return prepared.Items.Count;
    }

    private async Task<(List<Item> Items, List<ImportIssue> Issues)> PrepareAsync(
        Guid tenantId,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var issues = new List<ImportIssue>();
        var candidates = new List<ItemCandidate>();

        foreach (var row in rows)
        {
            try
            {
                var trackingText = row.Value("trackingPolicy");
                candidates.Add(new ItemCandidate(
                    row,
                    MasterDataSupport.Code(row.Value("code")),
                    MasterDataSupport.Name(row.Value("name"), 200),
                    MasterDataSupport.Description(row.Value("description")),
                    MasterDataSupport.ItemType(row.Value("itemType")),
                    MasterDataSupport.Code(row.Value("baseUom"), "baseUom"),
                    MasterDataImportSupport.OptionalCode(row.Value("categoryCode"), "categoryCode"),
                    string.IsNullOrWhiteSpace(trackingText) ? null : MasterDataSupport.TrackingPolicy(trackingText),
                    MasterDataImportSupport.Bool(row.Value("expiryRequired"), "expiryRequired", false),
                    MasterDataSupport.ShelfLifeDays(
                        MasterDataImportSupport.OptionalInt(row.Value("shelfLifeDays"), "shelfLifeDays"))));
            }
            catch (Rejection rejection)
            {
                MasterDataImportSupport.AddIssue(issues, row, rejection, "code");
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unique = new List<ItemCandidate>();

        foreach (var candidate in candidates)
        {
            if (!seen.Add(candidate.Code))
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "code",
                    RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                    $"The code {candidate.Code} repeats within this file.");
                continue;
            }

            unique.Add(candidate);
        }

        var codes = unique.Select(candidate => candidate.Code).ToArray();
        var existing = codes.Length == 0
            ? new HashSet<string>(StringComparer.Ordinal)
            : (await database.Items
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && codes.Contains(x.Code))
                .Select(x => x.Code)
                .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);

        var uomCodes = unique.Select(candidate => candidate.BaseUom).Distinct().ToArray();
        var activeUoms = uomCodes.Length == 0
            ? new HashSet<string>(StringComparer.Ordinal)
            : (await database.Uoms
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.IsActive && uomCodes.Contains(x.Code))
                .Select(x => x.Code)
                .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);

        var categoryCodes = unique
            .Where(candidate => candidate.CategoryCode is not null)
            .Select(candidate => candidate.CategoryCode!)
            .Distinct()
            .ToArray();
        var categories = categoryCodes.Length == 0
            ? new Dictionary<string, ItemCategory>(StringComparer.Ordinal)
            : (await database.ItemCategories
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.IsActive && categoryCodes.Contains(x.Code))
                .ToListAsync(cancellationToken))
                .ToDictionary(x => x.Code, StringComparer.Ordinal);

        var items = new List<Item>();

        foreach (var candidate in unique)
        {
            if (existing.Contains(candidate.Code))
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "code",
                    RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                    $"The code {candidate.Code} already exists in this tenant.");
                continue;
            }

            if (!activeUoms.Contains(candidate.BaseUom))
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "baseUom",
                    RejectionCodes.MASTERDATA_UOM_UNKNOWN,
                    $"The unit of measure {candidate.BaseUom} is unknown or inactive.");
                continue;
            }

            ItemCategory? category = null;

            if (candidate.CategoryCode is { } categoryCode && !categories.TryGetValue(categoryCode, out category))
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "categoryCode",
                    RejectionCodes.MASTERDATA_CATEGORY_NOT_FOUND,
                    $"The item category {categoryCode} is unknown or inactive.");
                continue;
            }

            var trackingPolicy = candidate.TrackingPolicy
                ?? category?.DefaultTrackingPolicy
                ?? TrackingPolicies.None;

            if (candidate.ExpiryRequired && trackingPolicy != TrackingPolicies.Lot)
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "expiryRequired",
                    RejectionCodes.MASTERDATA_TRACKING_POLICY_INVALID,
                    "Required expiry needs lot tracking.");
                continue;
            }

            items.Add(new Item
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Version = 1,
                Code = candidate.Code,
                Name = candidate.Name,
                Description = candidate.Description,
                ItemType = candidate.ItemType,
                BaseUomCode = candidate.BaseUom,
                CategoryId = category?.Id,
                LotTracked = trackingPolicy == TrackingPolicies.Lot,
                SerialTracked = trackingPolicy == TrackingPolicies.Serial,
                ExpiryRequired = candidate.ExpiryRequired,
                ShelfLifeDays = candidate.ShelfLifeDays,
                IsActive = true,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
        }

        return (items, issues);
    }

    private sealed record ItemCandidate(
        ImportRow Row,
        string Code,
        string Name,
        string? Description,
        string ItemType,
        string BaseUom,
        string? CategoryCode,
        string? TrackingPolicy,
        bool ExpiryRequired,
        int? ShelfLifeDays);
}
