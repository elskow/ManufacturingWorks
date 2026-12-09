using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record UomCreateRequest(string? Code, string? Name);

internal sealed record UomConversionWriteRequest(string? FromUom, string? ToUom, string? Factor, Guid? ItemId);

internal static class UomsListEndpoint
{
    internal static async Task<IResult> Handle(
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        var limit = MasterDataSupport.Limit(httpContext.Request);

        var query = database.Uoms
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (MasterDataSupport.Cursor(httpContext.Request) is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await MasterDataSupport.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var items = rows.Select(MasterDataSupport.UomView).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? MasterDataSupport.EncodeCursor(rows[^1].Id) : null;

        return Results.Ok(new UomPageResponse(items, new PageMetadata(nextCursor, hasMore)));
    }
}

internal static class UomsCreateEndpoint
{
    internal static async Task<IResult> Handle(
        UomCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.UomManage);

        var code = MasterDataSupport.Code(request.Code);
        var name = MasterDataSupport.Name(request.Name, 80);

        var uom = new Uom
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Code = code,
            Name = name,
            IsActive = true,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Uoms.Add(uom);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (MasterDataSupport.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "MASTERDATA_CODE_DUPLICATE",
                $"The code {code} already exists in this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry("uom.create", "uom", uom.Id, Guid.Empty, null, MasterDataSupport.UomView(uom)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Results.Created($"/api/v1/uoms/{uom.Id}", MasterDataSupport.UomView(uom));
    }
}

internal static class UomConversionsListEndpoint
{
    internal static async Task<IResult> Handle(
        string uomCode,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        var limit = MasterDataSupport.Limit(httpContext.Request);
        var baseUom = MasterDataSupport.Code(uomCode, "uomCode");

        await UomConversionWrite.RequireBaseUom(database, tenantId, baseUom, cancellationToken);

        var query =
            from conversion in database.ItemUomConversions.AsNoTracking()
            join item in database.Items.AsNoTracking() on conversion.ItemId equals item.Id
            where conversion.TenantId == tenantId
                  && item.TenantId == tenantId
                  && item.BaseUomCode == baseUom
            select conversion;

        if (MasterDataSupport.Cursor(httpContext.Request) is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await MasterDataSupport.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var items = rows
            .Select(x => MasterDataSupport.ConversionView(x, baseUom))
            .ToList();

        var nextCursor = hasMore && rows.Count > 0 ? MasterDataSupport.EncodeCursor(rows[^1].Id) : null;

        return Results.Ok(new UomConversionPageResponse(items, new PageMetadata(nextCursor, hasMore)));
    }
}

internal static class UomConversionsCreateEndpoint
{
    internal static async Task<IResult> Handle(
        string uomCode,
        UomConversionWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.UomManage);

        var resolved = await UomConversionWrite.Resolve(
            database,
            tenantId,
            uomCode,
            request,
            cancellationToken);

        var exists = await database.ItemUomConversions
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId && x.ItemId == resolved.Item.Id && x.UomCode == resolved.AlternateUom,
                cancellationToken);

        if (exists)
        {
            throw new Rejection(
                "MASTERDATA_CONVERSION_DUPLICATE",
                $"Item {resolved.Item.Code} already has a conversion for unit {resolved.AlternateUom}.",
                new Dictionary<string, string> { ["toUom"] = resolved.AlternateUom });
        }

        var conversion = new ItemUomConversion
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ItemId = resolved.Item.Id,
            UomCode = resolved.AlternateUom,
            Factor = resolved.Factor,
            Version = 1,
        };

        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.ItemUomConversions.Add(conversion);
        MasterDataSupport.Enqueue(
            database,
            eventId,
            tenantId,
            "UomConversionChanged",
            UomConversionWrite.Event(eventId, tenantId, conversion, resolved.Item.Code, resolved.BaseUom, false),
            now);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (MasterDataSupport.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "MASTERDATA_CONVERSION_DUPLICATE",
                $"Item {resolved.Item.Code} already has a conversion for unit {resolved.AlternateUom}.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "item.conversion.create",
                "item_uom_conversion",
                conversion.Id,
                Guid.Empty,
                null,
                MasterDataSupport.ConversionView(conversion, resolved.BaseUom)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Results.Created(
            $"/api/v1/uoms/{resolved.BaseUom}/conversions",
            MasterDataSupport.ConversionView(conversion, resolved.BaseUom));
    }
}

internal static class UomConversionsPutEndpoint
{
    internal static async Task<IResult> Handle(
        string uomCode,
        UomConversionWriteRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.UomManage);

        var resolved = await UomConversionWrite.Resolve(
            database,
            tenantId,
            uomCode,
            request,
            cancellationToken);

        var existing = await database.ItemUomConversions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == resolved.Item.Id && x.UomCode == resolved.AlternateUom,
                cancellationToken);

        var now = DateTimeOffset.UtcNow;

        if (existing is not null)
        {
            if (existing.Factor == resolved.Factor)
            {
                return Results.Ok(MasterDataSupport.ConversionView(existing, resolved.BaseUom));
            }

            var after = existing with
            {
                Factor = resolved.Factor,
                Version = existing.Version + 1,
            };

            var eventId = Guid.NewGuid();

            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            var updated = await database.ItemUomConversions
                .Where(x => x.Id == existing.Id && x.TenantId == tenantId && x.Version == existing.Version)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.Factor, after.Factor)
                        .SetProperty(x => x.Version, after.Version),
                    cancellationToken);

            if (updated == 0)
            {
                throw new Rejection(
                    "PLATFORM_CONCURRENCY_CONFLICT",
                    $"The record is at version {existing.Version}.",
                    new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
            }

            MasterDataSupport.Enqueue(
                database,
                eventId,
                tenantId,
                "UomConversionChanged",
                UomConversionWrite.Event(eventId, tenantId, after, resolved.Item.Code, resolved.BaseUom, false),
                now);

            await database.SaveChangesAsync(cancellationToken);
            await auditTrail.Append(
                new AuditEntry(
                    "item.conversion.update",
                    "item_uom_conversion",
                    existing.Id,
                    Guid.Empty,
                    MasterDataSupport.ConversionView(existing, resolved.BaseUom),
                    MasterDataSupport.ConversionView(after, resolved.BaseUom)),
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.Ok(MasterDataSupport.ConversionView(after, resolved.BaseUom));
        }

        var conversion = new ItemUomConversion
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ItemId = resolved.Item.Id,
            UomCode = resolved.AlternateUom,
            Factor = resolved.Factor,
            Version = 1,
        };

        var createdEventId = Guid.NewGuid();

        await using var createTransaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.ItemUomConversions.Add(conversion);
        MasterDataSupport.Enqueue(
            database,
            createdEventId,
            tenantId,
            "UomConversionChanged",
            UomConversionWrite.Event(createdEventId, tenantId, conversion, resolved.Item.Code, resolved.BaseUom, false),
            now);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (MasterDataSupport.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "MASTERDATA_CONVERSION_DUPLICATE",
                $"Item {resolved.Item.Code} already has a conversion for unit {resolved.AlternateUom}.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "item.conversion.create",
                "item_uom_conversion",
                conversion.Id,
                Guid.Empty,
                null,
                MasterDataSupport.ConversionView(conversion, resolved.BaseUom)),
            cancellationToken);

        await createTransaction.CommitAsync(cancellationToken);

        return Results.Ok(MasterDataSupport.ConversionView(conversion, resolved.BaseUom));
    }
}

internal static class UomConversionsDeleteEndpoint
{
    internal static async Task<IResult> Handle(
        string uomCode,
        Guid? itemId,
        string? toUom,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.UomManage);

        var baseUom = MasterDataSupport.Code(uomCode, "uomCode");
        var alternateUom = MasterDataSupport.Code(toUom, "toUom");

        if (itemId is not { } id)
        {
            throw new Rejection(
                "MASTERDATA_CONVERSION_NOT_FOUND",
                "An item is required to remove a conversion.",
                new Dictionary<string, string> { ["itemId"] = "Required." });
        }

        await UomConversionWrite.RequireBaseUom(database, tenantId, baseUom, cancellationToken);

        var item = await database.Items
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection("MASTERDATA_CONVERSION_NOT_FOUND", "The item does not exist.");

        if (item.BaseUomCode != baseUom || alternateUom == baseUom)
        {
            throw new Rejection(
                "MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED",
                "The conversion is not anchored on the item base unit.");
        }

        var conversion = await database.ItemUomConversions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == id && x.UomCode == alternateUom,
                cancellationToken)
            ?? throw new Rejection(
                "MASTERDATA_CONVERSION_NOT_FOUND",
                $"Item {item.Code} has no conversion for unit {alternateUom}.");

        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var deleted = await database.ItemUomConversions
            .Where(x => x.Id == conversion.Id && x.TenantId == tenantId)
            .ExecuteDeleteAsync(cancellationToken);

        if (deleted == 0)
        {
            throw new Rejection("MASTERDATA_CONVERSION_NOT_FOUND", "The conversion no longer exists.");
        }

        MasterDataSupport.Enqueue(
            database,
            eventId,
            tenantId,
            "UomConversionChanged",
            UomConversionWrite.Event(eventId, tenantId, conversion, item.Code, baseUom, true),
            now);

        await database.SaveChangesAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "item.conversion.delete",
                "item_uom_conversion",
                conversion.Id,
                Guid.Empty,
                MasterDataSupport.ConversionView(conversion, baseUom),
                null),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.NoContent();
    }
}

internal static class UomConversionWrite
{
    internal sealed record Resolved(Item Item, string BaseUom, string AlternateUom, decimal Factor);

    internal static async Task<Resolved> Resolve(
        MasterDataDbContext database,
        Guid tenantId,
        string uomCode,
        UomConversionWriteRequest request,
        CancellationToken cancellationToken)
    {
        var baseUom = MasterDataSupport.Code(uomCode, "uomCode");
        await RequireBaseUom(database, tenantId, baseUom, cancellationToken);

        if (request.ItemId is not { } itemId)
        {
            throw new Rejection(
                "MASTERDATA_CONVERSION_NOT_FOUND",
                "An item is required for a conversion.",
                new Dictionary<string, string> { ["itemId"] = "Required." });
        }

        var item = await database.Items
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == itemId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection("MASTERDATA_CONVERSION_NOT_FOUND", "The item does not exist.");

        var fromUom = string.IsNullOrWhiteSpace(request.FromUom)
            ? baseUom
            : MasterDataSupport.Code(request.FromUom, "fromUom");
        var toUom = MasterDataSupport.Code(request.ToUom, "toUom");
        var factor = MasterDataSupport.Factor(request.Factor);

        if (fromUom == toUom)
        {
            throw new Rejection(
                "MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED",
                "A conversion needs two different units.");
        }

        if (item.BaseUomCode != baseUom)
        {
            throw new Rejection(
                "MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED",
                "The conversion is not anchored on the item base unit.");
        }

        string alternateUom;
        decimal storedFactor;

        if (fromUom == baseUom)
        {
            alternateUom = toUom;
            storedFactor = factor;
        }
        else if (toUom == baseUom)
        {
            alternateUom = fromUom;
            storedFactor = MasterDataSupport.Invert(factor);
        }
        else
        {
            throw new Rejection(
                "MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED",
                "A conversion is only possible between the item base unit and one alternate unit.");
        }

        if (alternateUom == baseUom)
        {
            throw new Rejection(
                "MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED",
                "A conversion needs one alternate unit.");
        }

        await MasterDataSupport.RequireUom(database, tenantId, alternateUom, cancellationToken);

        return new Resolved(item, baseUom, alternateUom, storedFactor);
    }

    internal static UomConversionEventPayload Event(
        Guid eventId,
        Guid tenantId,
        ItemUomConversion conversion,
        string itemCode,
        string baseUom,
        bool deleted) => new(
        eventId,
        tenantId,
        conversion.Id,
        conversion.ItemId,
        itemCode,
        baseUom,
        conversion.UomCode,
        conversion.Factor,
        deleted);

    internal static async Task RequireBaseUom(
        MasterDataDbContext database,
        Guid tenantId,
        string baseUom,
        CancellationToken cancellationToken)
    {
        var exists = await database.Uoms
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Code == baseUom && x.IsActive, cancellationToken);

        if (!exists)
        {
            throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The unit of measure does not exist.");
        }
    }
}
