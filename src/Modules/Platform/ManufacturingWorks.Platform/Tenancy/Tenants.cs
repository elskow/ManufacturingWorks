using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

internal static class ProvisionTenant
{
    internal sealed record Request(
        string? LegalName,
        string? CountryCode,
        string? TimeZone,
        string? BaseCurrency,
        string? ProvisioningRequestKey);

    internal static async Task<IResult> Handle(
        Request request,
        PlatformDbContext database,
        ClaimsPrincipal principal,
        HttpContext http,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand("platform.tenant.provision");

        var requestKey = http.Request.Headers["Idempotency-Key"].ToString().Trim();

        if (requestKey.Length == 0 || requestKey.Length > 200)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "Idempotency-Key is required and may not exceed 200 characters.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Required, at most 200 characters." });
        }

        var legalName = TenancySupport.Name(request.LegalName, "legalName");
        var countryCode = TenancySupport.CountryCode(request.CountryCode, "countryCode");
        var timeZone = TenancySupport.TimeZone(request.TimeZone, "timeZone");
        var baseCurrency = TenancySupport.Currency(request.BaseCurrency, "baseCurrency");

        var existing = await database.Tenants
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.ProvisioningRequestKey == requestKey, cancellationToken);

        if (existing is not null)
        {
            return Replay(existing, legalName, countryCode, timeZone, baseCurrency);
        }

        var now = DateTimeOffset.UtcNow;
        var tenantId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        var legalEntityId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var storageLocationId = Guid.NewGuid();

        var tenant = new Tenant
        {
            Id = tenantId,
            Version = 1,
            LegalName = legalName,
            CountryCode = countryCode,
            TimeZone = timeZone,
            BaseCurrency = baseCurrency,
            Status = "active",
            ProvisionedAt = now,
            ProvisioningRequestKey = requestKey,
        };

        var organization = new Organization
        {
            Id = organizationId,
            TenantId = tenantId,
            Version = 1,
            Code = "HQ",
            Name = legalName,
            Status = "active",
            CreatedAt = now,
        };

        var legalEntity = new LegalEntity
        {
            Id = legalEntityId,
            TenantId = tenantId,
            OrganizationId = organizationId,
            Version = 1,
            Code = "LE1",
            Name = legalName,
            CountryCode = countryCode,
            BaseCurrency = baseCurrency,
            TimeZone = timeZone,
            Status = "active",
            CreatedAt = now,
        };

        var warehouse = new Warehouse
        {
            Id = warehouseId,
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            FacilityId = null,
            Version = 1,
            Code = "MAIN",
            Name = "Main Warehouse",
            Status = "active",
            CreatedAt = now,
        };

        var storageLocation = new StorageLocation
        {
            Id = storageLocationId,
            TenantId = tenantId,
            WarehouseId = warehouseId,
            Version = 1,
            Code = "DEFAULT",
            Name = "Default",
            IsDefault = true,
            Status = "active",
            CreatedAt = now,
        };

        var series = BuildSeries(tenantId, legalEntityId, SeriesYear(timeZone, now)).ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            database.Tenants.Add(tenant);
            database.Organizations.Add(organization);
            database.LegalEntities.Add(legalEntity);
            database.Warehouses.Add(warehouse);
            database.StorageLocations.Add(storageLocation);
            database.DocumentSeries.AddRange(series);

            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (TenancySupport.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var replay = await database.Tenants
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.ProvisioningRequestKey == requestKey, cancellationToken);

            if (replay is null)
            {
                throw new Rejection("PLATFORM_CODE_CONFLICT", "The provisioning codes already exist.");
            }

            return Replay(replay, legalName, countryCode, timeZone, baseCurrency);
        }

        var actorUserId = TenancySupport.Actor(principal);

        await TenancySupport.AuditAsync(database, services, http, tenantId, legalEntityId, actorUserId, "tenant", tenantId, "provisioned", "Tenant", tenantId, null, tenant, cancellationToken);
        await TenancySupport.AuditAsync(database, services, http, tenantId, legalEntityId, actorUserId, "organization", organizationId, "created", "Organization", organizationId, null, organization, cancellationToken);
        await TenancySupport.AuditAsync(database, services, http, tenantId, legalEntityId, actorUserId, "legal-entity", legalEntityId, "created", "LegalEntity", legalEntityId, null, legalEntity, cancellationToken);
        await TenancySupport.AuditAsync(database, services, http, tenantId, legalEntityId, actorUserId, "warehouse", warehouseId, "created", "Warehouse", warehouseId, null, warehouse, cancellationToken);

        foreach (var documentSeries in series)
        {
            await TenancySupport.AuditAsync(database, services, http, tenantId, legalEntityId, actorUserId, "document-series", documentSeries.Id, "created", "DocumentSeries", documentSeries.Id, null, documentSeries, cancellationToken);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Created($"/api/v1/tenants/{tenant.Id}", TenantView.From(tenant));
    }

    private static IResult Replay(
        Tenant existing,
        string legalName,
        string countryCode,
        string timeZone,
        string baseCurrency)
    {
        if (existing.LegalName != legalName
            || existing.CountryCode != countryCode
            || existing.TimeZone != timeZone
            || existing.BaseCurrency != baseCurrency)
        {
            throw new Rejection("PLATFORM_PROVISIONING_KEY_REUSED", "The provisioning request key is bound to a different payload.");
        }

        return Results.Ok(TenantView.From(existing));
    }

    private static int SeriesYear(string timeZone, DateTimeOffset now) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? TimeZoneInfo.ConvertTime(now, zone).Year
            : now.Year;

    private static IEnumerable<DocumentSeries> BuildSeries(Guid tenantId, Guid legalEntityId, int year)
    {
        (string Module, string DocumentType, string Prefix, bool Financial)[] types =
        [
            ("Inventory", "goods_receipt", "GRN", false),
            ("Inventory", "goods_issue", "GIN", false),
            ("Inventory", "stock_transfer", "TRF", false),
            ("Inventory", "stock_adjustment", "ADJ", false),
            ("Procurement", "purchase_requisition", "PRQ", false),
            ("Procurement", "purchase_order", "PO", false),
            ("Procurement", "purchase_return", "PRT", false),
            ("Sales", "quotation", "QTN", false),
            ("Sales", "sales_order", "SO", false),
            ("Sales", "delivery", "DO", false),
            ("Sales", "sales_return", "SRT", false),
            ("Manufacturing", "production_order", "PRO", false),
            ("Accounting", "journal_entry", "JE", true),
            ("Accounting", "supplier_invoice", "SI", true),
            ("Accounting", "customer_invoice", "CI", true),
            ("Accounting", "payment", "PAY", true),
            ("Accounting", "receipt", "RCP", true),
            ("Accounting", "customer_credit_note", "CRN", true),
            ("Quality", "inspection_plan", "QLP", false),
            ("Quality", "inspection", "QIN", false),
            ("Quality", "nonconformance", "QNC", false),
            ("Quality", "corrective_action", "QCA", false),
        ];

        foreach (var (module, documentType, prefix, financial) in types)
        {
            yield return new DocumentSeries
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = legalEntityId,
                Version = 1,
                Module = module,
                DocumentType = documentType,
                Prefix = prefix,
                Year = year,
                NextNumber = 1,
                Financial = financial,
            };
        }
    }
}

internal static class ListTenants
{
    internal static async Task<IResult> Handle(
        PlatformDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand("platform.tenant.read");

        var limit = TenancySupport.Limit(request);
        var cursor = TenancySupport.Cursor(request);

        var query = database.Tenants.AsNoTracking();

        if (session.TenantId is { } ownTenantId)
        {
            query = query.Where(x => x.Id == ownTenantId);
        }
        else if (!session.IsPlatformOperator)
        {
            throw new Rejection("PLATFORM_SCOPE_FORBIDDEN", "The session reaches no tenant.");
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await TenancySupport.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(hasMore ? TenancySupport.EncodeCursor(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<TenantView>(items.Select(TenantView.From).ToList(), page));
    }
}

internal static class GetTenant
{
    internal static async Task<IResult> Handle(
        Guid tenantId,
        PlatformDbContext database,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand("platform.tenant.read");

        if (session.TenantId is { } ownTenantId && ownTenantId != tenantId)
        {
            throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No tenant matches the identifier.");
        }

        if (session.TenantId is null && !session.IsPlatformOperator)
        {
            throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No tenant matches the identifier.");
        }

        var tenant = await database.Tenants
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == tenantId, cancellationToken);

        if (tenant is null)
        {
            throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No tenant matches the identifier.");
        }

        http.Response.Headers.ETag = tenant.Version.ToString();

        return Results.Ok(TenantView.From(tenant));
    }
}
