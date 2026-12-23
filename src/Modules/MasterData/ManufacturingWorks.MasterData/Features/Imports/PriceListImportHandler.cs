using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class PriceListImportHandler(
    MasterDataDbContext database,
    IAuditTrail auditTrail,
    ILegalEntityDirectory legalEntities,
    IScopeAuthorizer scopeAuthorizer) : IBulkImportHandler
{
    private static readonly string[] ImportColumns =
    [
        "legalEntityId",
        "code",
        "name",
        "currencyCode",
    ];

    private static readonly string[] ImportRequiredColumns =
    [
        "legalEntityId",
        "code",
        "name",
    ];

    public string Kind => "masterdata.price_lists";

    public string Title => "Price lists";

    public string Permission => MasterDataPermissions.ItemManage;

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
                "The price-list import has validation issues.");
        }

        await CurrencyCatalog.SeedAsync(database, context.TenantId, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.PriceLists.AddRange(prepared.PriceLists);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                "A price-list code already exists for this legal entity.");
        }

        await auditTrail.AppendMany(
            prepared.PriceLists
                .Select(priceList => new AuditEntry(
                    "price-list.create",
                    "price_list",
                    priceList.Id,
                    priceList.LegalEntityId,
                    null,
                    MasterDataSupport.PriceListView(priceList)))
                .ToList(),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return prepared.PriceLists.Count;
    }

    private async Task<(List<PriceList> PriceLists, List<ImportIssue> Issues)> PrepareAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var issues = new List<ImportIssue>();
        var candidates = new List<PriceListCandidate>();

        foreach (var row in rows)
        {
            try
            {
                candidates.Add(new PriceListCandidate(
                    row,
                    MasterDataImportSupport.RequiredGuid(row.Value("legalEntityId"), "legalEntityId"),
                    MasterDataSupport.Code(row.Value("code")),
                    MasterDataSupport.Name(row.Value("name"), 200),
                    MasterDataImportSupport.OptionalText(row.Value("currencyCode"))?.ToUpperInvariant()));
            }
            catch (Rejection rejection)
            {
                MasterDataImportSupport.AddIssue(issues, row, rejection, "code");
            }
        }

        var seen = new HashSet<(Guid LegalEntityId, string Code)>();
        var unique = new List<PriceListCandidate>();

        foreach (var candidate in candidates)
        {
            if (!seen.Add((candidate.LegalEntityId, candidate.Code)))
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "code",
                    RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                    $"The price-list code {candidate.Code} repeats for this legal entity in the file.");
                continue;
            }

            unique.Add(candidate);
        }

        var resolutions = await MasterDataImportSupport.ResolveAuthorizedEntitiesAsync(
            legalEntities,
            scopeAuthorizer,
            context.TenantId,
            MasterDataPermissions.ItemManage,
            unique.Select(candidate => candidate.LegalEntityId).Distinct().ToArray(),
            cancellationToken);

        var entityIds = unique
            .Select(candidate => candidate.LegalEntityId)
            .Where(id => resolutions[id].Entity is not null)
            .Distinct()
            .ToArray();
        var codes = unique.Select(candidate => candidate.Code).Distinct().ToArray();
        var existing = entityIds.Length == 0 || codes.Length == 0
            ? new HashSet<(Guid LegalEntityId, string Code)>()
            : (await database.PriceLists
                .AsNoTracking()
                .Where(x => x.TenantId == context.TenantId
                    && entityIds.Contains(x.LegalEntityId)
                    && codes.Contains(x.Code))
                .Select(x => new { x.LegalEntityId, x.Code })
                .ToListAsync(cancellationToken))
                .Select(x => (x.LegalEntityId, x.Code))
                .ToHashSet();

        var requestedCurrencies = unique
            .Where(candidate => resolutions[candidate.LegalEntityId].Entity is not null)
            .Select(candidate => candidate.CurrencyCode
                ?? resolutions[candidate.LegalEntityId].Entity!.BaseCurrency);
        var activeCurrencies = await MasterDataImportSupport.ActiveCurrencyCodesAsync(
            database,
            context.TenantId,
            requestedCurrencies,
            cancellationToken);

        var priceLists = new List<PriceList>();

        foreach (var candidate in unique)
        {
            var resolution = resolutions[candidate.LegalEntityId];

            if (resolution.Error is { } error)
            {
                MasterDataImportSupport.AddIssue(issues, candidate.Row, error, "legalEntityId");
                continue;
            }

            var entity = resolution.Entity!;

            if (candidate.CurrencyCode is { } requestedCurrency)
            {
                if (!activeCurrencies.Contains(requestedCurrency))
                {
                    MasterDataImportSupport.AddIssue(
                        issues,
                        candidate.Row,
                        "currencyCode",
                        RejectionCodes.MASTERDATA_CURRENCY_UNKNOWN,
                        $"The currency {requestedCurrency} is unknown or inactive.");
                    continue;
                }

                if (requestedCurrency != entity.BaseCurrency)
                {
                    MasterDataImportSupport.AddIssue(
                        issues,
                        candidate.Row,
                        "currencyCode",
                        RejectionCodes.MASTERDATA_VALUE_INVALID,
                        $"The price-list currency must equal the legal entity base currency {entity.BaseCurrency}.");
                    continue;
                }
            }

            if (!activeCurrencies.Contains(entity.BaseCurrency))
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "currencyCode",
                    RejectionCodes.MASTERDATA_CURRENCY_UNKNOWN,
                    $"The legal entity base currency {entity.BaseCurrency} is unknown or inactive.");
                continue;
            }

            if (existing.Contains((candidate.LegalEntityId, candidate.Code)))
            {
                MasterDataImportSupport.AddIssue(
                    issues,
                    candidate.Row,
                    "code",
                    RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                    $"The price-list code {candidate.Code} already exists for this legal entity.");
                continue;
            }

            priceLists.Add(new PriceList
            {
                Id = Guid.NewGuid(),
                TenantId = context.TenantId,
                LegalEntityId = candidate.LegalEntityId,
                Version = 1,
                Code = candidate.Code,
                Name = candidate.Name,
                CurrencyCode = entity.BaseCurrency,
                IsActive = true,
            });
        }

        return (priceLists, issues);
    }

    private sealed record PriceListCandidate(
        ImportRow Row,
        Guid LegalEntityId,
        string Code,
        string Name,
        string? CurrencyCode);
}
