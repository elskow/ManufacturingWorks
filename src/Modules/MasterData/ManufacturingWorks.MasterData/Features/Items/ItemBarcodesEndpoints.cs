using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record ItemBarcodeView(
    Guid Id,
    int Version,
    Guid ItemId,
    string Type,
    string Value,
    bool IsPrimary,
    DateTimeOffset CreatedAt);

internal sealed record ItemBarcodeCreateRequest(
    string? Type,
    string? Value,
    bool? IsPrimary);

internal sealed record ItemScanResponse(
    ItemResponse Item,
    string MatchedBy,
    string MatchedValue,
    string? BarcodeType,
    Guid? BarcodeId);

internal static class ItemBarcodesEndpoints
{
    internal static async Task<IResult> List(
        Guid itemId,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);

        var rows = await database.ItemBarcodes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ItemId == itemId)
            .OrderByDescending(x => x.IsPrimary)
            .ThenBy(x => x.CreatedAt)
            .ToListAsync(cancellationToken);

        return Results.Ok(rows.Select(View).ToList());
    }

    internal static async Task<IResult> Create(
        Guid itemId,
        ItemBarcodeCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);
        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "Barcodes cannot be added to an inactive item.",
                new Dictionary<string, string> { ["itemId"] = "The item is inactive." });
        }

        var type = NormalizeType(request.Type);
        var value = NormalizeValue(type, request.Value);
        var isPrimary = request.IsPrimary ?? false;

        var duplicate = await database.ItemBarcodes
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Value == value, cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                $"The barcode {value} is already assigned to an item in this tenant.",
                new Dictionary<string, string> { ["value"] = value });
        }

        var now = DateTimeOffset.UtcNow;
        var barcode = new ItemBarcode
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ItemId = itemId,
            Version = 1,
            Type = type,
            Value = value,
            IsPrimary = isPrimary,
            CreatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        if (isPrimary)
        {
            await database.ItemBarcodes
                .Where(x => x.TenantId == tenantId && x.ItemId == itemId && x.IsPrimary)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(x => x.IsPrimary, false),
                    cancellationToken);
        }

        database.ItemBarcodes.Add(barcode);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                $"The barcode {value} is already assigned to an item in this tenant.",
                new Dictionary<string, string> { ["value"] = value });
        }

        await auditTrail.Append(
            new AuditEntry("item.barcode.create", "item_barcode", barcode.Id, Guid.Empty, null, View(barcode)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(barcode.Version);
        return Results.Created($"/api/v1/items/{itemId}/barcodes/{barcode.Id}", View(barcode));
    }

    internal static async Task<IResult> Delete(
        Guid itemId,
        Guid barcodeId,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);
        await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);

        var barcode = await database.ItemBarcodes
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.ItemId == itemId && x.Id == barcodeId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The barcode does not exist.");

        database.ItemBarcodes.Remove(barcode);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry("item.barcode.delete", "item_barcode", barcode.Id, Guid.Empty, View(barcode), null),
            cancellationToken);

        return Results.NoContent();
    }

    internal static async Task<IResult> Scan(
        string? code,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        var raw = code?.Trim() ?? "";

        if (raw.Length == 0)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A barcode or item code is required.",
                new Dictionary<string, string> { ["code"] = "Required." });
        }

        if (raw.Length > 128)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The scanned code is too long.",
                new Dictionary<string, string> { ["code"] = "At most 128 characters." });
        }

        var upper = raw.ToUpperInvariant();
        var compact = upper.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);

        var barcode = await database.ItemBarcodes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && (x.Value == upper || x.Value == compact))
            .OrderByDescending(x => x.IsPrimary)
            .FirstOrDefaultAsync(cancellationToken);

        if (barcode is not null)
        {
            var item = await database.Items
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == barcode.ItemId && x.IsActive, cancellationToken);

            if (item is not null)
            {
                return Results.Ok(new ItemScanResponse(
                    MasterDataSupport.View(item),
                    "barcode",
                    barcode.Value,
                    barcode.Type,
                    barcode.Id));
            }
        }

        var byCode = await database.Items
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.IsActive && (x.Code == upper || x.Code == compact), cancellationToken);

        if (byCode is not null)
        {
            return Results.Ok(new ItemScanResponse(
                MasterDataSupport.View(byCode),
                "item_code",
                byCode.Code,
                null,
                null));
        }

        throw new Rejection(
            RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
            $"No active item matches the scanned code {raw}.",
            new Dictionary<string, string> { ["code"] = "No matching barcode or item code." });
    }

    private static ItemBarcodeView View(ItemBarcode barcode) => new(
        barcode.Id,
        barcode.Version,
        barcode.ItemId,
        barcode.Type,
        barcode.Value,
        barcode.IsPrimary,
        barcode.CreatedAt);

    private static string NormalizeType(string? value)
    {
        var type = value?.Trim().ToLowerInvariant() ?? "";
        var normalized = type switch
        {
            "gtin-8" or "gtin8" or "gtin_8" or "ean8" or "ean-8" => "gtin-8",
            "gtin-12" or "gtin12" or "gtin_12" or "upc" or "upca" or "upc-a" => "gtin-12",
            "gtin-13" or "gtin13" or "gtin_13" or "ean" or "ean13" or "ean-13" => "gtin-13",
            "gtin-14" or "gtin14" or "gtin_14" or "itf14" or "itf-14" => "gtin-14",
            "barcode" or "code" or "sku" => "barcode",
            _ => "",
        };

        if (normalized.Length == 0)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "Barcode type must be gtin-8, gtin-12, gtin-13, gtin-14, or barcode.",
                new Dictionary<string, string> { ["type"] = "Unsupported barcode type." });
        }

        return normalized;
    }

    private static string NormalizeValue(string type, string? value)
    {
        var raw = value?.Trim() ?? "";

        if (raw.Length == 0)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A barcode value is required.",
                new Dictionary<string, string> { ["value"] = "Required." });
        }

        if (type.StartsWith("gtin-", StringComparison.Ordinal))
        {
            var digits = raw
                .Replace(" ", "", StringComparison.Ordinal)
                .Replace("-", "", StringComparison.Ordinal);

            var requiredLength = type switch
            {
                "gtin-8" => 8,
                "gtin-12" => 12,
                "gtin-13" => 13,
                _ => 14,
            };

            if (digits.Length != requiredLength
                || !digits.All(char.IsAsciiDigit)
                || !GtinCheckDigitValid(digits))
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_VALUE_INVALID,
                    $"A {type.ToUpperInvariant()} value must have {requiredLength} digits and a valid GS1 check digit.",
                    new Dictionary<string, string> { ["value"] = $"Use {requiredLength} digits with a valid check digit." });
            }

            return digits;
        }

        if (raw.Length > 64 || raw.Any(character => character < 0x20 || character > 0x7E))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A barcode value must be 1 to 64 printable ASCII characters.",
                new Dictionary<string, string> { ["value"] = "1 to 64 printable ASCII characters." });
        }

        return raw.ToUpperInvariant();
    }

    private static bool GtinCheckDigitValid(string digits)
    {
        var sum = 0;
        var weight = 3;

        for (var index = digits.Length - 2; index >= 0; index--)
        {
            sum += (digits[index] - '0') * weight;
            weight = weight == 3 ? 1 : 3;
        }

        var check = (10 - (sum % 10)) % 10;
        return check == digits[^1] - '0';
    }
}
