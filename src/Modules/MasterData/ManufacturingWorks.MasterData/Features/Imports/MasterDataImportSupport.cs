using System.Globalization;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal static class MasterDataImportSupport
{
    internal static void AddIssue(
        List<ImportIssue> issues,
        ImportRow row,
        Rejection rejection,
        string fallbackField)
    {
        var field = rejection.Fields?.Keys.FirstOrDefault();
        issues.Add(new ImportIssue(
            row.RowNumber,
            string.IsNullOrWhiteSpace(field) ? fallbackField : field,
            rejection.Code,
            rejection.Message));
    }

    internal static void AddIssue(
        List<ImportIssue> issues,
        ImportRow row,
        string field,
        string code,
        string message) =>
        issues.Add(new ImportIssue(row.RowNumber, field, code, message));

    internal static bool Bool(string? value, string field, bool defaultValue)
    {
        var text = value?.Trim().ToLowerInvariant();

        if (string.IsNullOrEmpty(text))
        {
            return defaultValue;
        }

        return text switch
        {
            "true" or "1" or "yes" => true,
            "false" or "0" or "no" => false,
            _ => throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"{field} must be true or false.",
                new Dictionary<string, string> { [field] = "true or false." }),
        };
    }

    internal static int? OptionalInt(string? value, string field)
    {
        var text = value?.Trim();

        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"{field} must be a whole number.",
                new Dictionary<string, string> { [field] = "A whole number." });
        }

        return number;
    }

    internal static decimal Decimal(string? value, string field)
    {
        var text = value?.Trim() ?? "";

        if (text.Length == 0
            || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"{field} must be a number with at most four decimals.",
                new Dictionary<string, string> { [field] = "A number with at most four decimals." });
        }

        return number;
    }

    internal static DateOnly Date(string? value, string field)
    {
        var text = value?.Trim() ?? "";

        if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"{field} must be a yyyy-MM-dd date.",
                new Dictionary<string, string> { [field] = "yyyy-MM-dd." });
        }

        return date;
    }

    internal static DateOnly? OptionalDate(string? value, string field)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : Date(text, field);
    }

    internal static Guid RequiredGuid(string? value, string field)
    {
        var text = value?.Trim() ?? "";

        if (!Guid.TryParse(text, out var id) || id == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"{field} must be a valid identifier.",
                new Dictionary<string, string> { [field] = "A non-empty identifier." });
        }

        return id;
    }

    internal static Guid? OptionalGuid(string? value, string field)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : RequiredGuid(text, field);
    }

    internal static string? OptionalText(string? value)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    internal static string? OptionalCode(string? value, string field)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : MasterDataSupport.Code(text, field);
    }

    internal static async Task<HashSet<string>> ActiveCurrencyCodesAsync(
        MasterDataDbContext database,
        Guid tenantId,
        IEnumerable<string> codes,
        CancellationToken cancellationToken)
    {
        var requested = codes.Distinct(StringComparer.Ordinal).ToArray();

        if (requested.Length == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var hasCatalog = await database.Currencies
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId, cancellationToken);

        if (!hasCatalog)
        {
            return requested
                .Where(CurrencyCatalog.IsDefault)
                .ToHashSet(StringComparer.Ordinal);
        }

        return (await database.Currencies
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsActive && requested.Contains(x.Code))
            .Select(x => x.Code)
            .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
    }

    internal static async Task<Dictionary<Guid, ImportEntityResolution>> ResolveAuthorizedEntitiesAsync(
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        Guid tenantId,
        string permission,
        IReadOnlyCollection<Guid> entityIds,
        CancellationToken cancellationToken)
    {
        var resolutions = new Dictionary<Guid, ImportEntityResolution>();

        foreach (var entityId in entityIds.Distinct())
        {
            try
            {
                var entity = await MasterDataSupport.AuthorizeLegalEntity(
                    legalEntities,
                    scopeAuthorizer,
                    tenantId,
                    entityId,
                    permission,
                    cancellationToken);
                resolutions[entityId] = new ImportEntityResolution(entity, null);
            }
            catch (Rejection rejection)
            {
                resolutions[entityId] = new ImportEntityResolution(null, rejection);
            }
        }

        return resolutions;
    }
}

internal sealed record ImportEntityResolution(
    LegalEntitySnapshot? Entity,
    Rejection? Error);
