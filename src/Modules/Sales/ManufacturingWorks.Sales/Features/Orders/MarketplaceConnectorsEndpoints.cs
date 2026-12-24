using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Sales;

internal sealed record MarketplaceConnectorView(
    Guid Id,
    Guid LegalEntityId,
    string Provider,
    string ExternalShopId,
    string ExternalSystem,
    string Name,
    Guid DefaultCustomerId,
    Guid DefaultWarehouseId,
    Guid? DefaultStorageLocationId,
    int DefaultRequestedDeliveryDays,
    bool Active,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int Version);

internal sealed record MarketplaceConnectorCreateRequest(
    string? Provider,
    string? ExternalShopId,
    string? Name,
    Guid? LegalEntityId,
    Guid? DefaultCustomerId,
    Guid? DefaultWarehouseId,
    Guid? DefaultStorageLocationId,
    int? DefaultRequestedDeliveryDays = null,
    bool? Active = null);

internal sealed record MarketplaceConnectorUpdateRequest(
    string? Name,
    Guid? DefaultCustomerId,
    Guid? DefaultWarehouseId,
    Guid? DefaultStorageLocationId,
    int? DefaultRequestedDeliveryDays = null,
    bool? Active = null);

internal sealed record MarketplaceOrderLineRequest(
    string? ExternalSku,
    decimal? Quantity,
    string? Uom = null,
    decimal? UnitPrice = null,
    string? DiscountPercent = null,
    string? DiscountOverrideReason = null,
    DateOnly? RequiredDate = null);

internal sealed record MarketplaceOrderRequest(
    string? ExternalShopId,
    string? ExternalOrderId,
    IReadOnlyList<MarketplaceOrderLineRequest>? Lines,
    DateOnly? OrderDate = null,
    DateOnly? RequestedDeliveryDate = null,
    string? CustomerPurchaseOrderNumber = null,
    DateOnly? CustomerPurchaseOrderDate = null,
    ShipToSnapshotPayload? ShipTo = null);

internal static class MarketplaceConnectorRules
{
    private const int MaxProviderLength = 32;
    private const int MaxShopIdLength = 80;
    private const int MaxNameLength = 120;
    private const int MaxSkuLength = 128;
    private const int MaxExternalOrderIdLength = 256;
    private const int MaxUomLength = 16;
    private const int DefaultDeliveryDays = 3;

    private static readonly IReadOnlySet<string> Providers = new HashSet<string>(StringComparer.Ordinal)
    {
        "shopee",
        "tokopedia",
        "tiktok_shop",
        "lazada",
        "woocommerce",
        "custom",
    };

    internal static string Provider(string? value)
    {
        var normalized = Required(value, "provider", MaxProviderLength, RejectionCodes.SALES_MARKETPLACE_CONNECTOR_INVALID);

        if (!Providers.Contains(normalized))
        {
            throw new Rejection(
                RejectionCodes.SALES_MARKETPLACE_CONNECTOR_INVALID,
                "The marketplace provider is not supported.",
                new Dictionary<string, string> { ["provider"] = "Use shopee, tokopedia, tiktok_shop, lazada, woocommerce, or custom." });
        }

        return normalized;
    }

    internal static string ShopId(string? value) =>
        Required(value, "externalShopId", MaxShopIdLength, RejectionCodes.SALES_MARKETPLACE_CONNECTOR_INVALID);

    internal static string Name(string? value) =>
        Required(value, "name", MaxNameLength, RejectionCodes.SALES_MARKETPLACE_CONNECTOR_INVALID);

    internal static string ExternalSystem(string provider, string externalShopId) =>
        $"marketplace:{provider}:{externalShopId}";

    internal static int DeliveryDays(int? value)
    {
        var days = value ?? DefaultDeliveryDays;

        if (days is < 1 or > 365)
        {
            throw new Rejection(
                RejectionCodes.SALES_MARKETPLACE_CONNECTOR_INVALID,
                "Default requested delivery days must be between 1 and 365.",
                new Dictionary<string, string> { ["defaultRequestedDeliveryDays"] = "Between 1 and 365." });
        }

        return days;
    }

    internal static string Required(string? value, string field, int maxLength, string code)
    {
        var normalized = (value ?? "").Trim();

        if (normalized.Length is 0 || normalized.Length > maxLength)
        {
            throw new Rejection(
                code,
                $"{field} is required and may not exceed {maxLength} characters.",
                new Dictionary<string, string> { [field] = $"Required, at most {maxLength} characters." });
        }

        return normalized;
    }

    internal static string ExternalOrderId(string? value) =>
        Required(value, "externalOrderId", MaxExternalOrderIdLength, RejectionCodes.SALES_MARKETPLACE_ORDER_INVALID);

    internal static string ExternalSku(string? value) =>
        Required(value, "externalSku", MaxSkuLength, RejectionCodes.SALES_MARKETPLACE_ORDER_INVALID);

    internal static string Uom(string? value, string fallback)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

        if (normalized.Length is 0 or > MaxUomLength)
        {
            throw new Rejection(
                RejectionCodes.SALES_MARKETPLACE_ORDER_INVALID,
                "A unit of measure is required and may not exceed 16 characters.",
                new Dictionary<string, string> { ["uom"] = "Required, at most 16 characters." });
        }

        return normalized;
    }
}

internal static class MarketplaceConnectorsEndpoints
{
    private static readonly JsonSerializerOptions IntegrationJson = new(JsonSerializerDefaults.Web);

    internal static async Task<IResult> List(
        ClaimsPrincipal principal,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        HttpRequest request,
        Guid? legalEntityId,
        string? provider,
        string? active,
        CancellationToken cancellationToken)
    {
        var tenantId = await AuthorizeManageAsync(principal, scopeAuthorizer, cancellationToken);
        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = database.MarketplaceConnectors
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entityId)
        {
            query = query.Where(x => x.LegalEntityId == entityId);
        }

        if (!string.IsNullOrWhiteSpace(provider))
        {
            var normalizedProvider = MarketplaceConnectorRules.Provider(provider);
            query = query.Where(x => x.Provider == normalizedProvider);
        }

        if (!string.IsNullOrWhiteSpace(active))
        {
            var normalizedActive = active.Trim().ToLowerInvariant();

            if (normalizedActive is not ("true" or "false"))
            {
                throw new Rejection(
                    RejectionCodes.SALES_MARKETPLACE_CONNECTOR_INVALID,
                    "active must be true or false.",
                    new Dictionary<string, string> { ["active"] = "true or false." });
            }

            var isActive = normalizedActive == "true";
            query = query.Where(x => x.Active == isActive);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var page = new PageMetaView(hasMore && items.Count > 0 ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<MarketplaceConnectorView>(
            items.Select(View).ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid connectorId,
        ClaimsPrincipal principal,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var tenantId = await AuthorizeManageAsync(principal, scopeAuthorizer, cancellationToken);
        var connector = await database.MarketplaceConnectors
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == connectorId && x.TenantId == tenantId, cancellationToken)
            ?? throw NotFound();

        http.SetVersionHeader(connector.Version);
        return Results.Ok(View(connector));
    }

    internal static async Task<IResult> Create(
        MarketplaceConnectorCreateRequest body,
        ClaimsPrincipal principal,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings customerCreditSettings,
        IWarehouseDirectory warehouses,
        IAuditTrail auditTrail,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var tenantId = await AuthorizeManageAsync(principal, scopeAuthorizer, cancellationToken);
        var provider = MarketplaceConnectorRules.Provider(body.Provider);
        var externalShopId = MarketplaceConnectorRules.ShopId(body.ExternalShopId);
        var name = MarketplaceConnectorRules.Name(body.Name);
        var legalEntityId = body.LegalEntityId ?? Guid.Empty;
        var customerId = body.DefaultCustomerId ?? Guid.Empty;
        var warehouseId = body.DefaultWarehouseId ?? Guid.Empty;
        var deliveryDays = MarketplaceConnectorRules.DeliveryDays(body.DefaultRequestedDeliveryDays);

        if (legalEntityId == Guid.Empty || customerId == Guid.Empty || warehouseId == Guid.Empty)
        {
            throw Invalid(
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = "Required.",
                    ["defaultCustomerId"] = "Required.",
                    ["defaultWarehouseId"] = "Required.",
                });
        }

        await ValidateTargetsAsync(
            tenantId,
            legalEntityId,
            customerId,
            warehouseId,
            body.DefaultStorageLocationId,
            legalEntities,
            partners,
            customerCreditSettings,
            warehouses,
            cancellationToken);

        var exists = await database.MarketplaceConnectors
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId && x.Provider == provider && x.ExternalShopId == externalShopId,
                cancellationToken);

        if (exists)
        {
            throw Exists();
        }

        var now = DateTimeOffset.UtcNow;
        var connector = new MarketplaceConnector
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            Provider = provider,
            ExternalShopId = externalShopId,
            Name = name,
            DefaultCustomerId = customerId,
            DefaultWarehouseId = warehouseId,
            DefaultStorageLocationId = body.DefaultStorageLocationId,
            DefaultRequestedDeliveryDays = deliveryDays,
            Active = body.Active ?? true,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

        database.MarketplaceConnectors.Add(connector);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw Exists();
        }

        await auditTrail.Append(
            new AuditEntry(
                "created",
                nameof(MarketplaceConnector),
                connector.Id,
                connector.LegalEntityId,
                null,
                new
                {
                    connector.Provider,
                    connector.ExternalShopId,
                    connector.Name,
                    connector.DefaultCustomerId,
                    connector.DefaultWarehouseId,
                    connector.DefaultStorageLocationId,
                    connector.DefaultRequestedDeliveryDays,
                    connector.Active,
                }),
            cancellationToken);

        http.SetVersionHeader(connector.Version);
        return Results.Created($"/api/v1/integration/marketplace-connectors/{connector.Id}", View(connector));
    }

    internal static async Task<IResult> Update(
        Guid connectorId,
        MarketplaceConnectorUpdateRequest body,
        ClaimsPrincipal principal,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings customerCreditSettings,
        IWarehouseDirectory warehouses,
        IAuditTrail auditTrail,
        HttpRequest request,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var tenantId = await AuthorizeManageAsync(principal, scopeAuthorizer, cancellationToken);
        var connector = await database.MarketplaceConnectors
            .FirstOrDefaultAsync(x => x.Id == connectorId && x.TenantId == tenantId, cancellationToken)
            ?? throw NotFound();

        var version = request.RequireVersion(connector.Version);
        var name = MarketplaceConnectorRules.Name(body.Name);
        var customerId = body.DefaultCustomerId ?? Guid.Empty;
        var warehouseId = body.DefaultWarehouseId ?? Guid.Empty;
        var deliveryDays = MarketplaceConnectorRules.DeliveryDays(body.DefaultRequestedDeliveryDays);

        if (customerId == Guid.Empty || warehouseId == Guid.Empty)
        {
            throw Invalid(
                new Dictionary<string, string>
                {
                    ["defaultCustomerId"] = "Required.",
                    ["defaultWarehouseId"] = "Required.",
                });
        }

        await ValidateTargetsAsync(
            tenantId,
            connector.LegalEntityId,
            customerId,
            warehouseId,
            body.DefaultStorageLocationId,
            legalEntities,
            partners,
            customerCreditSettings,
            warehouses,
            cancellationToken);

        var active = body.Active ?? connector.Active;

        if (name == connector.Name
            && customerId == connector.DefaultCustomerId
            && warehouseId == connector.DefaultWarehouseId
            && body.DefaultStorageLocationId == connector.DefaultStorageLocationId
            && deliveryDays == connector.DefaultRequestedDeliveryDays
            && active == connector.Active)
        {
            http.SetVersionHeader(connector.Version);
            return Results.Ok(View(connector));
        }

        var updated = connector with
        {
            Name = name,
            DefaultCustomerId = customerId,
            DefaultWarehouseId = warehouseId,
            DefaultStorageLocationId = body.DefaultStorageLocationId,
            DefaultRequestedDeliveryDays = deliveryDays,
            Active = active,
            Version = version + 1,
            UpdatedAt = DateTimeOffset.UtcNow,
        };

        database.Entry(connector).CurrentValues.SetValues(updated);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The marketplace connector changed while the request was processed.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "updated",
                nameof(MarketplaceConnector),
                connector.Id,
                connector.LegalEntityId,
                new
                {
                    connector.Name,
                    connector.DefaultCustomerId,
                    connector.DefaultWarehouseId,
                    connector.DefaultStorageLocationId,
                    connector.DefaultRequestedDeliveryDays,
                    connector.Active,
                },
                new
                {
                    updated.Name,
                    updated.DefaultCustomerId,
                    updated.DefaultWarehouseId,
                    updated.DefaultStorageLocationId,
                    updated.DefaultRequestedDeliveryDays,
                    updated.Active,
                }),
            cancellationToken);

        http.SetVersionHeader(updated.Version);
        return Results.Ok(View(updated));
    }

    internal static async Task<IResult> Intake(
        string provider,
        MarketplaceOrderRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IWarehouseDirectory warehouses,
        ILotContextReader lotContexts,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IUomConverter uomConverter,
        ICustomerCreditSettings customerCreditSettings,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        IConfiguration configuration,
        IInboundIntegrationInbox inbox,
        IExternalReferenceRegistry references,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var normalizedProvider = MarketplaceConnectorRules.Provider(provider);
        var externalShopId = MarketplaceConnectorRules.ShopId(body.ExternalShopId);
        var externalOrderId = MarketplaceConnectorRules.ExternalOrderId(body.ExternalOrderId);
        var externalSystem = MarketplaceConnectorRules.ExternalSystem(normalizedProvider, externalShopId);
        var payload = JsonSerializer.Serialize(body, IntegrationJson);

        return await SalesOrderIntakeEndpoint.ProcessResolvedAsync(
            externalSystem,
            externalOrderId,
            payload,
            async ct =>
            {
                if (body.Lines is not { Count: > 0 })
                {
                    throw new Rejection(
                        RejectionCodes.SALES_MARKETPLACE_ORDER_INVALID,
                        "A marketplace order requires at least one line.",
                        new Dictionary<string, string> { ["lines"] = "At least one line." });
                }

                var connector = await database.MarketplaceConnectors
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId
                            && x.Provider == normalizedProvider
                            && x.ExternalShopId == externalShopId,
                        ct)
                    ?? throw new Rejection(
                        RejectionCodes.SALES_MARKETPLACE_CONNECTOR_NOT_FOUND,
                        "No marketplace connector matches the provider and shop.");

                if (!connector.Active)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_MARKETPLACE_CONNECTOR_INACTIVE,
                        "The marketplace connector is inactive.",
                        new Dictionary<string, string> { ["connectorId"] = connector.Id.ToString() });
                }

                await scopeAuthorizer.Demand(SalesPermissions.OrderManage, connector.LegalEntityId, ct);
                var entity = await legalEntities.GetForTenant(tenantId, connector.LegalEntityId, ct);
                var lines = new List<InboundSalesOrderLine>(body.Lines.Count);

                for (var index = 0; index < body.Lines.Count; index++)
                {
                    var line = body.Lines[index];
                    var field = $"lines[{index}]";
                    var externalSku = MarketplaceConnectorRules.ExternalSku(line.ExternalSku);

                    if (line.Quantity is not { } quantity || quantity <= 0m)
                    {
                        throw new Rejection(
                            RejectionCodes.SALES_MARKETPLACE_ORDER_INVALID,
                            "Every marketplace order line requires a positive quantity.",
                            new Dictionary<string, string> { [$"{field}.quantity"] = "Greater than zero." });
                    }

                    if (line.UnitPrice is < 0m)
                    {
                        throw new Rejection(
                            RejectionCodes.SALES_MARKETPLACE_ORDER_INVALID,
                            "A marketplace unit price may not be negative.",
                            new Dictionary<string, string> { [$"{field}.unitPrice"] = "Not negative." });
                    }

                    var itemId = await ResolveItemAsync(
                        tenantId,
                        externalSystem,
                        externalSku,
                        references,
                        items,
                        field,
                        ct);
                    var item = (await items.GetMany(tenantId, [itemId], ct)).FirstOrDefault()
                        ?? throw Unmapped(field, externalSku);
                    var uom = MarketplaceConnectorRules.Uom(line.Uom, item.BaseUom);
                    var quantityPayload = new QuantityPayload(
                        quantity.ToString("0.############################", CultureInfo.InvariantCulture),
                        uom);
                    var pricePayload = line.UnitPrice is { } price
                        ? new MoneyPayload(price.ToString("0.############################", CultureInfo.InvariantCulture), null)
                        : null;

                    lines.Add(new InboundSalesOrderLine(
                        itemId,
                        quantityPayload,
                        uom,
                        connector.DefaultWarehouseId,
                        connector.DefaultStorageLocationId,
                        null,
                        null,
                        line.RequiredDate,
                        pricePayload,
                        line.DiscountPercent,
                        line.DiscountOverrideReason));
                }

                var now = DateTimeOffset.UtcNow;
                var orderDate = body.OrderDate ?? Format.BusinessDate(entity.TimeZone, now);
                var requestedDeliveryDate = body.RequestedDeliveryDate ?? orderDate.AddDays(connector.DefaultRequestedDeliveryDays);

                return new InboundSalesOrderRequest(
                    externalSystem,
                    externalOrderId,
                    connector.LegalEntityId,
                    connector.DefaultCustomerId,
                    orderDate,
                    requestedDeliveryDate,
                    lines,
                    body.CustomerPurchaseOrderNumber,
                    body.CustomerPurchaseOrderDate,
                    body.ShipTo);
            },
            database,
            scopeAuthorizer,
            legalEntities,
            partners,
            warehouses,
            lotContexts,
            items,
            priceResolver,
            uomConverter,
            customerCreditSettings,
            numbering,
            auditTrail,
            httpContextAccessor,
            configuration,
            inbox,
            references,
            principal,
            context,
            cancellationToken);
    }

    private static async Task<Guid> ResolveItemAsync(
        Guid tenantId,
        string externalSystem,
        string externalSku,
        IExternalReferenceRegistry references,
        IItemCatalog items,
        string field,
        CancellationToken cancellationToken)
    {
        var reference = await references.FindAsync(
            tenantId,
            "masterdata",
            "Item",
            externalSystem,
            externalSku,
            cancellationToken);

        if (reference is not null)
        {
            return reference.EntityId;
        }

        var matches = await items.GetByCodes(tenantId, [externalSku], cancellationToken);
        var matched = matches.Values.FirstOrDefault(
            item => string.Equals(item.Code, externalSku, StringComparison.OrdinalIgnoreCase));

        return matched?.ItemId ?? throw Unmapped(field, externalSku);
    }

    private static async Task<Guid> AuthorizeManageAsync(
        ClaimsPrincipal principal,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        session.Demand(SalesPermissions.IntegrationManage);
        await scopeAuthorizer.DemandScope(
            SalesPermissions.IntegrationManage,
            ScopeType.Tenant,
            tenantId,
            cancellationToken);

        return tenantId;
    }

    private static async Task ValidateTargetsAsync(
        Guid tenantId,
        Guid legalEntityId,
        Guid customerId,
        Guid warehouseId,
        Guid? storageLocationId,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings customerCreditSettings,
        IWarehouseDirectory warehouses,
        CancellationToken cancellationToken)
    {
        var entity = await legalEntities.GetForTenant(tenantId, legalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.SALES_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        await SalesPartners.EnsureCustomerAsync(
            partners,
            customerCreditSettings,
            tenantId,
            customerId,
            legalEntityId,
            cancellationToken);

        var warehouse = await warehouses.Resolve(warehouseId, storageLocationId, cancellationToken)
            ?? throw Invalid(new Dictionary<string, string> { ["defaultWarehouseId"] = "Unknown warehouse." });

        if (warehouse.TenantId != tenantId
            || warehouse.LegalEntityId != legalEntityId
            || !warehouse.IsWarehouseActive)
        {
            throw Invalid(new Dictionary<string, string> { ["defaultWarehouseId"] = "Active warehouse in the legal entity is required." });
        }

        if (storageLocationId is not null
            && (warehouse.RequestedLocation is null || !warehouse.RequestedLocation.IsActive))
        {
            throw Invalid(new Dictionary<string, string> { ["defaultStorageLocationId"] = "Active location in the warehouse is required." });
        }
    }

    private static MarketplaceConnectorView View(MarketplaceConnector connector) => new(
        connector.Id,
        connector.LegalEntityId,
        connector.Provider,
        connector.ExternalShopId,
        MarketplaceConnectorRules.ExternalSystem(connector.Provider, connector.ExternalShopId),
        connector.Name,
        connector.DefaultCustomerId,
        connector.DefaultWarehouseId,
        connector.DefaultStorageLocationId,
        connector.DefaultRequestedDeliveryDays,
        connector.Active,
        connector.CreatedAt,
        connector.UpdatedAt,
        connector.Version);

    private static Rejection NotFound() =>
        new(RejectionCodes.SALES_MARKETPLACE_CONNECTOR_NOT_FOUND, "No marketplace connector matches the identifier.");

    private static Rejection Exists() =>
        new(RejectionCodes.SALES_MARKETPLACE_CONNECTOR_EXISTS, "A marketplace connector already exists for the provider and shop.");

    private static Rejection Unmapped(string field, string externalSku) =>
        new(
            RejectionCodes.SALES_MARKETPLACE_SKU_UNMAPPED,
            "The marketplace SKU is not mapped to an item.",
            new Dictionary<string, string> { [$"{field}.externalSku"] = externalSku });

    private static Rejection Invalid(IReadOnlyDictionary<string, string> fields) =>
        new(
            RejectionCodes.SALES_MARKETPLACE_CONNECTOR_INVALID,
            "The marketplace connector settings are invalid.",
            fields);
}
