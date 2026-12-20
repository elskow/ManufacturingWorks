using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record ItemCompanySettingsWriteRequest(
    bool Purchasable,
    bool Sellable,
    bool StockManaged,
    string? DefaultTaxCode,
    string? PurchasingUomCode,
    string? PurchasingTaxCode,
    string? BuyerGroup,
    string? SalesUomCode,
    Guid? PriceListId,
    string? SalesTaxCode,
    Guid? DefaultWarehouseId,
    Guid? DefaultStorageLocationId,
    string? ReceiptStockStatus,
    decimal? BaseSalesPrice,
    decimal? BasePurchasePrice,
    decimal? SafetyStockQuantity = null,
    decimal? MinimumOrderQuantity = null,
    decimal? LotMultipleQuantity = null);

internal static class ItemCompanySettingsGetEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        Guid? legalEntityId,
        MasterDataDbContext database,
        HttpContext httpContext,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);

        var entityId = legalEntityId
            ?? throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "A legal entity is required to read company settings.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });

        await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            entityId,
            MasterDataPermissions.ItemRead,
            cancellationToken);
        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);

        var settings = await database.ItemCompanySettings
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == itemId && x.LegalEntityId == entityId,
                cancellationToken);

        httpContext.SetVersionHeader(item.Version);
        return Results.Ok(new ItemReadResponse(
            MasterDataSupport.View(item),
            settings is null ? null : MasterDataSupport.SettingsView(settings)));
    }
}

internal static class ItemCompanySettingsGetByLegalEntityEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        Guid legalEntityId,
        MasterDataDbContext database,
        HttpContext httpContext,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);

        await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            legalEntityId,
            MasterDataPermissions.ItemRead,
            cancellationToken);
        await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);

        var settings = await database.ItemCompanySettings
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == itemId && x.LegalEntityId == legalEntityId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The company settings do not exist.");

        httpContext.SetVersionHeader(settings.Version);
        return Results.Ok(MasterDataSupport.SettingsView(settings));
    }
}

internal static class ItemCompanySettingsPutEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        Guid? legalEntityId,
        ItemCompanySettingsWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        ITaxCodeDirectory taxCodes,
        IWarehouseDirectory warehouses,
        CancellationToken cancellationToken)
    {
        return await ItemCompanySettingsWrite.Execute(
            itemId,
            legalEntityId ?? Guid.Empty,
            request,
            database,
            httpContext,
            auditTrail,
            legalEntities,
            scopeAuthorizer,
            taxCodes,
            warehouses,
            cancellationToken);
    }
}

internal static class ItemCompanySettingsPutByLegalEntityEndpoint
{
    internal static Task<IResult> Handle(
        Guid itemId,
        Guid legalEntityId,
        ItemCompanySettingsWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        ITaxCodeDirectory taxCodes,
        IWarehouseDirectory warehouses,
        CancellationToken cancellationToken) =>
        ItemCompanySettingsWrite.Execute(
            itemId,
            legalEntityId,
            request,
            database,
            httpContext,
            auditTrail,
            legalEntities,
            scopeAuthorizer,
            taxCodes,
            warehouses,
            cancellationToken);
}

internal static class ItemCompanySettingsWrite
{
    private static decimal? OptionalQuantity(decimal? value, string field)
    {
        if (value is not { } quantity)
        {
            return null;
        }

        if (quantity < 0 || decimal.Round(quantity, 6) != quantity)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"{field} must be a non-negative quantity with at most six decimal places.",
                new Dictionary<string, string> { [field] = "Non-negative, at most six decimal places." });
        }

        return Amounts.RoundQuantity(quantity);
    }

    internal static async Task<IResult> Execute(
        Guid itemId,
        Guid legalEntityId,
        ItemCompanySettingsWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        ITaxCodeDirectory taxCodes,
        IWarehouseDirectory warehouses,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);
        var entity = await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            legalEntityId,
            MasterDataPermissions.ItemManage,
            cancellationToken);
        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);

        var defaultTaxCode = await MasterDataSupport.ResolveTaxCodeAsync(
            taxCodes,
            tenantId,
            legalEntityId,
            request.DefaultTaxCode,
            "defaultTaxCode",
            cancellationToken);
        var purchasingTaxCode = await MasterDataSupport.ResolveTaxCodeAsync(
            taxCodes,
            tenantId,
            legalEntityId,
            request.PurchasingTaxCode,
            "purchasingTaxCode",
            cancellationToken);
        var salesTaxCode = await MasterDataSupport.ResolveTaxCodeAsync(
            taxCodes,
            tenantId,
            legalEntityId,
            request.SalesTaxCode,
            "salesTaxCode",
            cancellationToken);
        var buyerGroup = MasterDataSupport.OptionalText(request.BuyerGroup, 64, "buyerGroup");
        var purchasingUomCode = await MasterDataSupport.SettingsUomAsync(
            database,
            tenantId,
            item,
            request.PurchasingUomCode,
            "purchasingUomCode",
            cancellationToken);
        var salesUomCode = await MasterDataSupport.SettingsUomAsync(
            database,
            tenantId,
            item,
            request.SalesUomCode,
            "salesUomCode",
            cancellationToken);
        var priceList = await MasterDataSupport.ResolvePriceListAsync(
            database,
            tenantId,
            legalEntityId,
            request.PriceListId,
            "priceListId",
            cancellationToken);
        await MasterDataSupport.ValidateWarehouseAndLocationAsync(
            warehouses,
            legalEntityId,
            request.DefaultWarehouseId,
            request.DefaultStorageLocationId,
            cancellationToken);

        string? receiptStockStatus = null;

        if (!string.IsNullOrWhiteSpace(request.ReceiptStockStatus))
        {
            receiptStockStatus = MasterDataSupport.ReceiptStockStatus(request.ReceiptStockStatus);
        }
        else if (item.CategoryId is { } categoryId)
        {
            receiptStockStatus = await database.ItemCategories
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == categoryId)
                .Select(x => x.DefaultReceiptStockStatus)
                .SingleOrDefaultAsync(cancellationToken);
        }

        var baseSalesPrice = MasterDataSupport.OptionalPrice(request.BaseSalesPrice, "baseSalesPrice");
        var basePurchasePrice = MasterDataSupport.OptionalPrice(request.BasePurchasePrice, "basePurchasePrice");
        var safetyStockQuantity = OptionalQuantity(request.SafetyStockQuantity, "safetyStockQuantity");
        var minimumOrderQuantity = OptionalQuantity(request.MinimumOrderQuantity, "minimumOrderQuantity");
        var lotMultipleQuantity = OptionalQuantity(request.LotMultipleQuantity, "lotMultipleQuantity");

        if (baseSalesPrice is not null || basePurchasePrice is not null)
        {
            await CurrencyCatalog.RequireActiveAsync(
                database,
                tenantId,
                entity.BaseCurrency,
                "currency",
                cancellationToken);
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var existing = await database.ItemCompanySettings
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == itemId && x.LegalEntityId == legalEntityId,
                cancellationToken);

        ItemCompanySetting settings;
        object? before = null;

        if (existing is null)
        {
            settings = new ItemCompanySetting
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ItemId = itemId,
                LegalEntityId = legalEntityId,
                Purchasable = request.Purchasable,
                Sellable = request.Sellable,
                StockManaged = request.StockManaged,
                DefaultTaxCode = defaultTaxCode,
                PurchasingUomCode = purchasingUomCode,
                PurchasingTaxCode = purchasingTaxCode,
                BuyerGroup = buyerGroup,
                SalesUomCode = salesUomCode,
                PriceListId = priceList?.Id,
                SalesTaxCode = salesTaxCode,
                DefaultWarehouseId = request.DefaultWarehouseId,
                DefaultStorageLocationId = request.DefaultStorageLocationId,
                ReceiptStockStatus = receiptStockStatus,
                BaseSalesPrice = baseSalesPrice,
                BasePurchasePrice = basePurchasePrice,
                SafetyStockQuantity = safetyStockQuantity,
                MinimumOrderQuantity = minimumOrderQuantity,
                LotMultipleQuantity = lotMultipleQuantity,
                Version = 1,
            };

            database.ItemCompanySettings.Add(settings);

            try
            {
                await database.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
                throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The company settings were created concurrently.");
            }
        }
        else
        {
            var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);
            before = MasterDataSupport.SettingsView(existing);

            if (existing.Purchasable == request.Purchasable
                && existing.Sellable == request.Sellable
                && existing.StockManaged == request.StockManaged
                && existing.DefaultTaxCode == defaultTaxCode
                && existing.PurchasingUomCode == purchasingUomCode
                && existing.PurchasingTaxCode == purchasingTaxCode
                && existing.BuyerGroup == buyerGroup
                && existing.SalesUomCode == salesUomCode
                && existing.PriceListId == priceList?.Id
                && existing.SalesTaxCode == salesTaxCode
                && existing.DefaultWarehouseId == request.DefaultWarehouseId
                && existing.DefaultStorageLocationId == request.DefaultStorageLocationId
                && existing.ReceiptStockStatus == receiptStockStatus
                && existing.BaseSalesPrice == baseSalesPrice
                && existing.BasePurchasePrice == basePurchasePrice
                && existing.SafetyStockQuantity == safetyStockQuantity
                && existing.MinimumOrderQuantity == minimumOrderQuantity
                && existing.LotMultipleQuantity == lotMultipleQuantity)
            {
                await transaction.CommitAsync(cancellationToken);
                httpContext.SetVersionHeader(existing.Version);
                return Results.Ok(MasterDataSupport.SettingsView(existing));
            }

            settings = existing with
            {
                Purchasable = request.Purchasable,
                Sellable = request.Sellable,
                StockManaged = request.StockManaged,
                DefaultTaxCode = defaultTaxCode,
                PurchasingUomCode = purchasingUomCode,
                PurchasingTaxCode = purchasingTaxCode,
                BuyerGroup = buyerGroup,
                SalesUomCode = salesUomCode,
                PriceListId = priceList?.Id,
                SalesTaxCode = salesTaxCode,
                DefaultWarehouseId = request.DefaultWarehouseId,
                DefaultStorageLocationId = request.DefaultStorageLocationId,
                ReceiptStockStatus = receiptStockStatus,
                BaseSalesPrice = baseSalesPrice,
                BasePurchasePrice = basePurchasePrice,
                SafetyStockQuantity = safetyStockQuantity,
                MinimumOrderQuantity = minimumOrderQuantity,
                LotMultipleQuantity = lotMultipleQuantity,
                Version = existing.Version + 1,
            };

            var updated = await database.ItemCompanySettings
                .Where(x => x.Id == existing.Id && x.TenantId == tenantId && x.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Purchasable, settings.Purchasable)
                        .SetProperty(x => x.Sellable, settings.Sellable)
                        .SetProperty(x => x.StockManaged, settings.StockManaged)
                        .SetProperty(x => x.DefaultTaxCode, settings.DefaultTaxCode)
                        .SetProperty(x => x.PurchasingUomCode, settings.PurchasingUomCode)
                        .SetProperty(x => x.PurchasingTaxCode, settings.PurchasingTaxCode)
                        .SetProperty(x => x.BuyerGroup, settings.BuyerGroup)
                        .SetProperty(x => x.SalesUomCode, settings.SalesUomCode)
                        .SetProperty(x => x.PriceListId, settings.PriceListId)
                        .SetProperty(x => x.SalesTaxCode, settings.SalesTaxCode)
                        .SetProperty(x => x.DefaultWarehouseId, settings.DefaultWarehouseId)
                        .SetProperty(x => x.DefaultStorageLocationId, settings.DefaultStorageLocationId)
                        .SetProperty(x => x.ReceiptStockStatus, settings.ReceiptStockStatus)
                        .SetProperty(x => x.BaseSalesPrice, settings.BaseSalesPrice)
                        .SetProperty(x => x.BasePurchasePrice, settings.BasePurchasePrice)
                        .SetProperty(x => x.SafetyStockQuantity, settings.SafetyStockQuantity)
                        .SetProperty(x => x.MinimumOrderQuantity, settings.MinimumOrderQuantity)
                        .SetProperty(x => x.LotMultipleQuantity, settings.LotMultipleQuantity)
                        .SetProperty(x => x.Version, settings.Version),
                    cancellationToken);

            if (updated == 0)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                    $"The record is at version {existing.Version}.",
                    new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
            }
        }

        await auditTrail.Append(
            new AuditEntry(
                "item.company-settings.upsert",
                "item_company_settings",
                settings.Id,
                legalEntityId,
                before,
                MasterDataSupport.SettingsView(settings)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(settings.Version);
        return Results.Ok(MasterDataSupport.SettingsView(settings));
    }
}
