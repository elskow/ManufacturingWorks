using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class OpeningStockImportHandler(
    InventoryDbContext database,
    IItemCatalog items,
    IWarehouseDirectory warehouses,
    ILegalEntityDirectory legalEntities,
    IScopeAuthorizer scopeAuthorizer,
    IUomConverter uomConverter,
    IDocumentNumbering numbering,
    IAccountingPosting accounting,
    IAuditTrail auditTrail) : IBulkImportHandler
{
    private static readonly string[] ImportColumns =
    [
        "legalEntityId",
        "warehouseCode",
        "storageLocationCode",
        "itemCode",
        "quantity",
        "uom",
        "unitCost",
        "lotCode",
        "lotExpiryDate",
        "serialCode",
        "stockStatus",
    ];

    private static readonly string[] ImportRequiredColumns =
    [
        "legalEntityId",
        "warehouseCode",
        "itemCode",
        "quantity",
        "unitCost",
    ];

    public string Kind => "inventory.opening_stock";

    public string Title => "Opening stock";

    public string Permission => InventoryPermissions.AdjustManage;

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
                "The opening-stock import has validation issues.");
        }

        var now = DateTimeOffset.UtcNow;
        var jobKey = context.JobId?.ToString("N") ?? StableDigest(context.CorrelationId)[..32];
        var auditEntries = new List<AuditEntry>();
        var adjustmentIds = new List<Guid>();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        foreach (var row in prepared.Rows)
        {
            Guid? lotId = null;
            Lot? lot = null;

            if (row.LotCode is { } lotCode)
            {
                lot = await InventoryTracking.ResolveLotAsync(
                    database,
                    context.TenantId,
                    row.Item.ItemId,
                    lotCode,
                    row.LotExpiresAt,
                    true,
                    now,
                    cancellationToken);
                lotId = lot.Id;
            }

            Guid? serialId = null;
            SerialNumber? serial = null;

            if (row.SerialCode is { } serialCode)
            {
                serial = await InventoryTracking.ResolveSerialAsync(
                    database,
                    context.TenantId,
                    row.Item.ItemId,
                    serialCode,
                    lotId,
                    true,
                    now,
                    cancellationToken);
                serialId = serial.Id;
            }

            InventoryItems.EnsureTracking(row.Item, row.BaseQuantity, lotId, serialId, lot, serial, now);

            var adjustmentId = Guid.NewGuid();
            var postingId = Guid.NewGuid();
            var idempotencyKey = $"import:{jobKey}:stock:{row.Row.RowNumber}";
            var number = (await numbering.Allocate(
                new DocumentNumberRequest("Inventory", "stock_adjustment", row.Entity.LegalEntityId, context.TenantId),
                cancellationToken)).Value;
            var instruction = new AdjustmentInstruction(
                adjustmentId,
                postingId,
                row.Entity.LegalEntityId,
                row.Item.ItemId,
                row.Warehouse.WarehouseId,
                row.StorageLocationId,
                lotId,
                serialId,
                row.StockStatus,
                row.BaseQuantity,
                row.BaseUom,
                "OPENING_STOCK",
                null,
                null,
                idempotencyKey,
                StockOwnership.Owned,
                null,
                row.UnitCost,
                true);
            var outcome = await AdjustmentPoster.PostAsync(
                database,
                instruction,
                context.TenantId,
                context.ActorUserId,
                context.CorrelationId,
                number,
                now,
                row.Entity.BaseCurrency,
                null,
                null,
                null,
                cancellationToken);

            auditEntries.Add(new AuditEntry(
                "posted",
                "StockAdjustment",
                outcome.Header.Id,
                row.Entity.LegalEntityId,
                null,
                new
                {
                    outcome.Header.Number,
                    outcome.Header.QuantityDelta,
                    outcome.Header.ValueDelta,
                    outcome.Header.ReasonCode,
                    row.Item.ItemId,
                    row.Warehouse.WarehouseId,
                    row.StorageLocationId,
                    lotId,
                    serialId,
                    jobId = context.JobId,
                }));
            adjustmentIds.Add(outcome.Header.Id);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await auditTrail.AppendMany(auditEntries, cancellationToken);

        foreach (var adjustmentId in adjustmentIds)
        {
            try
            {
                await AdjustmentAccounting.RetryAsync(
                    database,
                    legalEntities,
                    accounting,
                    context.TenantId,
                    adjustmentId,
                    cancellationToken);
            }
            catch (Rejection rejection) when (rejection.Code == RejectionCodes.INVENTORY_ACCOUNTING_PENDING)
            {
            }
        }

        return prepared.Rows.Count;
    }

    private async Task<PreparedImport> PrepareAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var issues = new List<ImportIssue>();
        var issueRows = new HashSet<int>();
        var parsed = new List<OpeningStockRow>();

        void AddRowIssue(ImportRow row, Rejection rejection, string fallbackField)
        {
            var field = rejection.Fields?.Keys.FirstOrDefault();
            issues.Add(new ImportIssue(
                row.RowNumber,
                string.IsNullOrWhiteSpace(field) ? fallbackField : field,
                rejection.Code,
                rejection.Message));
            issueRows.Add(row.RowNumber);
        }

        void AddFieldIssue(ImportRow row, string field, string code, string message)
        {
            issues.Add(new ImportIssue(row.RowNumber, field, code, message));
            issueRows.Add(row.RowNumber);
        }

        foreach (var row in rows)
        {
            try
            {
                parsed.Add(Parse(row));
            }
            catch (Rejection rejection)
            {
                AddRowIssue(row, rejection, "itemCode");
            }
        }

        var entities = new Dictionary<Guid, LegalEntitySnapshot>();
        var entityErrors = new Dictionary<Guid, Rejection>();

        foreach (var entityId in parsed.Select(row => row.LegalEntityId).Distinct().ToArray())
        {
            try
            {
                var entity = await legalEntities.GetForTenant(context.TenantId, entityId, cancellationToken);
                InventoryFormat.EnsureActive(entity);
                entities[entityId] = entity;
            }
            catch (Rejection rejection)
            {
                entityErrors[entityId] = rejection;
            }
        }

        var warehousesByKey = new Dictionary<(Guid LegalEntityId, string Code), WarehouseSnapshot>();
        var warehouseErrors = new Dictionary<(Guid LegalEntityId, string Code), Rejection>();

        foreach (var key in parsed
                     .Where(row => !entityErrors.ContainsKey(row.LegalEntityId))
                     .Select(row => (row.LegalEntityId, Code: row.WarehouseCode))
                     .Distinct()
                     .ToArray())
        {
            try
            {
                var warehouse = await warehouses.FindByCode(
                    context.TenantId,
                    key.LegalEntityId,
                    key.Code,
                    cancellationToken)
                    ?? throw new Rejection(
                        RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                        $"Warehouse {key.Code} does not exist for this legal entity.",
                        new Dictionary<string, string> { ["warehouseCode"] = key.Code });

                if (!warehouse.IsActive)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_LOCATION_INVALID,
                        "The warehouse is not active.",
                        new Dictionary<string, string> { ["warehouseCode"] = key.Code });
                }

                await scopeAuthorizer.DemandWarehouse(
                    InventoryPermissions.AdjustManage,
                    warehouse.WarehouseId,
                    cancellationToken);
                warehousesByKey[key] = warehouse;
            }
            catch (Rejection rejection)
            {
                warehouseErrors[key] = rejection;
            }
        }

        var locationsByKey = new Dictionary<(Guid WarehouseId, string? Code), Guid>();
        var locationErrors = new Dictionary<(Guid WarehouseId, string? Code), Rejection>();

        foreach (var key in parsed
                     .Where(row => !entityErrors.ContainsKey(row.LegalEntityId))
                     .Select(row => (row.LegalEntityId, row.WarehouseCode, row.StorageLocationCode))
                     .Where(key => warehousesByKey.ContainsKey((key.LegalEntityId, key.WarehouseCode)))
                     .Select(key => (WarehouseId: warehousesByKey[(key.LegalEntityId, key.WarehouseCode)].WarehouseId, key.StorageLocationCode))
                     .Distinct()
                     .ToArray())
        {
            try
            {
                Guid locationId;

                if (key.StorageLocationCode is { } locationCode)
                {
                    var location = await warehouses.FindLocationByCode(
                        context.TenantId,
                        key.WarehouseId,
                        locationCode,
                        cancellationToken)
                        ?? throw new Rejection(
                            RejectionCodes.INVENTORY_LOCATION_INVALID,
                            $"Storage location {locationCode} does not exist for the warehouse.",
                            new Dictionary<string, string> { ["storageLocationCode"] = locationCode });

                    if (!location.IsActive || location.WarehouseId != key.WarehouseId)
                    {
                        throw new Rejection(
                            RejectionCodes.INVENTORY_LOCATION_INVALID,
                            "The storage location is inactive or belongs to another warehouse.",
                            new Dictionary<string, string> { ["storageLocationCode"] = locationCode });
                    }

                    locationId = location.StorageLocationId;
                }
                else
                {
                    var warehouse = warehousesByKey.Values.First(item => item.WarehouseId == key.WarehouseId);
                    locationId = warehouse.DefaultStorageLocationId
                        ?? throw new Rejection(
                            RejectionCodes.INVENTORY_LOCATION_INVALID,
                            "The warehouse has no active default storage location.",
                            new Dictionary<string, string> { ["warehouseCode"] = "No default location." });
                }

                locationsByKey[key] = locationId;
            }
            catch (Rejection rejection)
            {
                locationErrors[key] = rejection;
            }
        }

        var itemCodes = parsed.Select(row => row.ItemCode).Distinct(StringComparer.Ordinal).ToArray();
        var itemMap = new Dictionary<string, ItemSnapshot>(StringComparer.Ordinal);

        if (itemCodes.Length > 0)
        {
            var found = await items.GetByCodes(context.TenantId, itemCodes, cancellationToken);

            foreach (var (code, snapshot) in found)
            {
                itemMap[code] = snapshot;
            }
        }

        var settings = new Dictionary<(Guid LegalEntityId, Guid ItemId), ItemCompanySettings>();
        var settingErrors = new Dictionary<(Guid LegalEntityId, Guid ItemId), Rejection>();

        foreach (var group in parsed
                     .Where(row => !entityErrors.ContainsKey(row.LegalEntityId)
                         && itemMap.ContainsKey(row.ItemCode))
                     .GroupBy(row => row.LegalEntityId))
        {
            var itemIds = group
                .Select(row => itemMap[row.ItemCode].ItemId)
                .Distinct()
                .ToArray();

            try
            {
                var rowsForEntity = await items.GetCompanySettingsMany(
                    context.TenantId,
                    itemIds,
                    group.Key,
                    cancellationToken);

                foreach (var setting in rowsForEntity)
                {
                    settings[(group.Key, setting.ItemId)] = setting;
                }
            }
            catch (Rejection)
            {
                foreach (var itemId in itemIds)
                {
                    try
                    {
                        settings[(group.Key, itemId)] = await items.GetCompanySettings(
                            context.TenantId,
                            itemId,
                            group.Key,
                            cancellationToken);
                    }
                    catch (Rejection rejection)
                    {
                        settingErrors[(group.Key, itemId)] = rejection;
                    }
                }
            }
        }

        var serialCodes = parsed
            .Where(row => row.SerialCode is not null && itemMap.ContainsKey(row.ItemCode))
            .Select(row => row.SerialCode!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var itemIdsWithSerials = parsed
            .Where(row => row.SerialCode is not null && itemMap.ContainsKey(row.ItemCode))
            .Select(row => itemMap[row.ItemCode].ItemId)
            .Distinct()
            .ToArray();
        var existingSerials = serialCodes.Length == 0 || itemIdsWithSerials.Length == 0
            ? new HashSet<(Guid ItemId, string Code)>()
            : (await database.SerialNumbers
                .AsNoTracking()
                .Where(x => x.TenantId == context.TenantId
                    && itemIdsWithSerials.Contains(x.ItemId)
                    && serialCodes.Contains(x.Code))
                .Select(x => new { x.ItemId, x.Code })
                .ToListAsync(cancellationToken))
                .Select(x => (x.ItemId, x.Code))
                .ToHashSet();
        var seenSerials = new HashSet<(Guid ItemId, string Code)>();
        var now = DateTimeOffset.UtcNow;
        var preparedRows = new List<PreparedRow>();

        foreach (var row in parsed)
        {
            if (entityErrors.TryGetValue(row.LegalEntityId, out var entityError))
            {
                AddRowIssue(row.Row, entityError, "legalEntityId");
                continue;
            }

            var warehouseKey = (row.LegalEntityId, row.WarehouseCode);

            if (warehouseErrors.TryGetValue(warehouseKey, out var warehouseError))
            {
                AddRowIssue(row.Row, warehouseError, "warehouseCode");
                continue;
            }

            var warehouse = warehousesByKey[warehouseKey];
            var locationKey = (warehouse.WarehouseId, row.StorageLocationCode);

            if (locationErrors.TryGetValue(locationKey, out var locationError))
            {
                AddRowIssue(row.Row, locationError, "storageLocationCode");
                continue;
            }

            if (!itemMap.TryGetValue(row.ItemCode, out var item))
            {
                AddFieldIssue(
                    row.Row,
                    "itemCode",
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    $"Item {row.ItemCode} does not exist.");
                continue;
            }

            if (!item.IsActive)
            {
                AddFieldIssue(
                    row.Row,
                    "itemCode",
                    RejectionCodes.INVENTORY_ITEM_INACTIVE,
                    $"Item {item.Code} is inactive.");
                continue;
            }

            var settingKey = (row.LegalEntityId, item.ItemId);

            if (settingErrors.TryGetValue(settingKey, out var settingError))
            {
                AddRowIssue(row.Row, settingError, "itemCode");
                continue;
            }

            if (!settings.TryGetValue(settingKey, out var itemSettings))
            {
                AddFieldIssue(
                    row.Row,
                    "itemCode",
                    RejectionCodes.MASTERDATA_ITEM_SETTINGS_MISSING,
                    $"Item {item.Code} has no company settings for this legal entity.");
                continue;
            }

            try
            {
                InventoryItems.EnsureStockManaged(item, itemSettings);
            }
            catch (Rejection rejection)
            {
                AddRowIssue(row.Row, rejection, "itemCode");
                continue;
            }

            decimal baseQuantity;

            try
            {
                baseQuantity = await InventoryItems.BaseQuantityAsync(
                    uomConverter,
                    context.TenantId,
                    item,
                    row.Quantity,
                    row.Uom,
                    cancellationToken);

                if (baseQuantity <= 0m)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "The converted quantity must be greater than zero.",
                        new Dictionary<string, string> { ["quantity"] = "Greater than zero." });
                }
            }
            catch (Rejection rejection)
            {
                AddRowIssue(row.Row, rejection, "quantity");
                continue;
            }

            try
            {
                ValidateTracking(row, item, baseQuantity, existingSerials, seenSerials, now);
            }
            catch (Rejection rejection)
            {
                AddRowIssue(row.Row, rejection, "itemCode");
                continue;
            }

            preparedRows.Add(new PreparedRow(
                row.Row,
                entities[row.LegalEntityId],
                warehouse,
                warehouse.WarehouseId,
                locationsByKey[locationKey],
                item,
                baseQuantity,
                item.BaseUom,
                row.UnitCost,
                row.LotCode,
                row.LotExpiresAt,
                row.SerialCode,
                row.StockStatus));
        }

        return new PreparedImport(preparedRows, issues);
    }

    private static void ValidateTracking(
        OpeningStockRow row,
        ItemSnapshot item,
        decimal baseQuantity,
        HashSet<(Guid ItemId, string Code)> existingSerials,
        HashSet<(Guid ItemId, string Code)> seenSerials,
        DateTimeOffset now)
    {
        if (!item.Tracking.LotTracked && row.LotCode is not null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_NOT_APPLICABLE,
                $"Item {item.Code} is not lot-tracked.",
                new Dictionary<string, string> { ["lotCode"] = "The item is not lot-tracked." });
        }

        if (item.Tracking.LotTracked && row.LotCode is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_REQUIRED,
                $"Item {item.Code} requires a lot code.",
                new Dictionary<string, string> { ["lotCode"] = "Required for a lot-tracked item." });
        }

        if (row.LotExpiresAt is { } expiry)
        {
            if (row.LotCode is null)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "lotExpiryDate requires a lotCode.",
                    new Dictionary<string, string> { ["lotExpiryDate"] = "Provide lotCode." });
            }

            if (expiry < now)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_EXPIRED,
                    "The lot expiry date is in the past.",
                    new Dictionary<string, string> { ["lotExpiryDate"] = "A future date." });
            }
        }

        if (item.Tracking.ExpiryRequired && row.LotExpiresAt is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_EXPIRED,
                "An expiry-controlled item requires a future lot expiry date.",
                new Dictionary<string, string> { ["lotExpiryDate"] = "Required for an expiry-controlled item." });
        }

        if (!item.Tracking.SerialTracked && row.SerialCode is not null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_NOT_APPLICABLE,
                $"Item {item.Code} is not serial-tracked.",
                new Dictionary<string, string> { ["serialCode"] = "The item is not serial-tracked." });
        }

        if (item.Tracking.SerialTracked && row.SerialCode is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_REQUIRED,
                $"Item {item.Code} requires a serial number.",
                new Dictionary<string, string> { ["serialCode"] = "Required for a serial-tracked item." });
        }

        if (item.Tracking.SerialTracked && baseQuantity != 1m)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_QUANTITY_INVALID,
                "A serial-tracked line carries a quantity of exactly one.",
                new Dictionary<string, string> { ["quantity"] = Amounts.RoundQuantity(baseQuantity).ToString(CultureInfo.InvariantCulture) });
        }

        if (row.SerialCode is { } serialCode)
        {
            if (existingSerials.Contains((item.ItemId, serialCode)))
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_DUPLICATE,
                    $"Serial number {serialCode} already exists for the item.",
                    new Dictionary<string, string> { ["serialCode"] = "Already exists." });
            }

            if (!seenSerials.Add((item.ItemId, serialCode)))
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_DUPLICATE,
                    $"Serial number {serialCode} repeats within the file.",
                    new Dictionary<string, string> { ["serialCode"] = "Repeats in the file." });
            }
        }
    }

    private static OpeningStockRow Parse(ImportRow row)
    {
        var legalEntityId = ImportParsing.RequiredGuid(row.Value("legalEntityId"), "legalEntityId");
        var warehouseCode = ImportParsing.RequiredCode(row.Value("warehouseCode"), "warehouseCode");
        var storageLocationCode = ImportParsing.OptionalCode(row.Value("storageLocationCode"), "storageLocationCode");
        var itemCode = ImportParsing.RequiredCode(row.Value("itemCode"), "itemCode");
        var quantity = Amounts.RoundQuantity(ImportParsing.Decimal(row.Value("quantity"), "quantity"));

        if (quantity <= 0m)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "quantity must be greater than zero.",
                new Dictionary<string, string> { ["quantity"] = "Greater than zero." });
        }

        var uom = ImportParsing.OptionalText(row.Value("uom"), "uom", 16)?.ToUpperInvariant();
        var rawUnitCost = ImportParsing.Decimal(row.Value("unitCost"), "unitCost");

        if (rawUnitCost < 0m)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "unitCost may not be negative.",
                new Dictionary<string, string> { ["unitCost"] = "Not negative." });
        }

        var unitCost = Valuation.RoundValue(rawUnitCost);
        var lotCode = ImportParsing.OptionalText(row.Value("lotCode"), "lotCode", 64);
        var lotExpiryDate = ImportParsing.OptionalDate(row.Value("lotExpiryDate"), "lotExpiryDate");
        var lotExpiresAt = lotExpiryDate is { } date
            ? new DateTimeOffset(date.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero)
            : (DateTimeOffset?)null;
        var serialCode = ImportParsing.OptionalText(row.Value("serialCode"), "serialCode", 64);
        var stockStatusText = ImportParsing.OptionalText(row.Value("stockStatus"), "stockStatus", 32);
        var stockStatus = stockStatusText is null
            ? StockStatuses.Available
            : StockStatusTransitions.EnsureKnown(stockStatusText);

        if (stockStatus is not (StockStatuses.Available or StockStatuses.QualityHold or StockStatuses.Blocked))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Opening stock may be available, quality_hold, or blocked.",
                new Dictionary<string, string> { ["stockStatus"] = "available, quality_hold, or blocked." });
        }

        return new OpeningStockRow(
            row,
            legalEntityId,
            warehouseCode,
            storageLocationCode,
            itemCode,
            quantity,
            uom,
            unitCost,
            lotCode,
            lotExpiresAt,
            serialCode,
            stockStatus);
    }

    private static string StableDigest(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed record OpeningStockRow(
        ImportRow Row,
        Guid LegalEntityId,
        string WarehouseCode,
        string? StorageLocationCode,
        string ItemCode,
        decimal Quantity,
        string? Uom,
        decimal UnitCost,
        string? LotCode,
        DateTimeOffset? LotExpiresAt,
        string? SerialCode,
        string StockStatus);

    private sealed record PreparedRow(
        ImportRow Row,
        LegalEntitySnapshot Entity,
        WarehouseSnapshot Warehouse,
        Guid WarehouseId,
        Guid StorageLocationId,
        ItemSnapshot Item,
        decimal BaseQuantity,
        string BaseUom,
        decimal UnitCost,
        string? LotCode,
        DateTimeOffset? LotExpiresAt,
        string? SerialCode,
        string StockStatus);

    private sealed record PreparedImport(
        IReadOnlyList<PreparedRow> Rows,
        IReadOnlyList<ImportIssue> Issues);
}
