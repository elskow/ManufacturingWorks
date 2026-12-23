using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class PartnerImportHandler(
    MasterDataDbContext database,
    IAuditTrail auditTrail,
    ILegalEntityDirectory legalEntities) : IBulkImportHandler
{
    private static readonly string[] ImportColumns =
    [
        "code",
        "name",
        "countryCode",
        "isCustomer",
        "isSupplier",
        "legalEntityId",
    ];

    private static readonly string[] ImportRequiredColumns =
    [
        "code",
        "name",
        "countryCode",
    ];

    public string Kind => "masterdata.partners";

    public string Title => "Business partners";

    public string Permission => MasterDataPermissions.PartnerManage;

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
                "The partner import has validation issues.");
        }

        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.BusinessPartners.AddRange(prepared.Partners);

        foreach (var partner in prepared.Partners)
        {
            MasterDataSupport.EnqueuePartnerUpdated(
                database,
                Guid.NewGuid(),
                context.TenantId,
                partner,
                now,
                null,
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
                "A business partner code already exists in this tenant.");
        }

        await auditTrail.AppendMany(
            prepared.Partners
                .Select(partner => new AuditEntry(
                    "business-partner.create",
                    "business_partner",
                    partner.Id,
                    Guid.Empty,
                    null,
                    MasterDataSupport.PartnerView(partner, false, false)))
                .ToList(),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return prepared.Partners.Count;
    }

    private async Task<(List<BusinessPartner> Partners, List<ImportIssue> Issues)> PrepareAsync(
        Guid tenantId,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var issues = new List<ImportIssue>();
        var candidates = new List<PartnerCandidate>();

        foreach (var row in rows)
        {
            try
            {
                candidates.Add(new PartnerCandidate(
                    row,
                    MasterDataSupport.Code(row.Value("code")),
                    MasterDataSupport.Name(row.Value("name"), 200),
                    MasterDataSupport.CountryCode(row.Value("countryCode")),
                    MasterDataImportSupport.Bool(row.Value("isCustomer"), "isCustomer", false),
                    MasterDataImportSupport.Bool(row.Value("isSupplier"), "isSupplier", false),
                    MasterDataImportSupport.OptionalGuid(row.Value("legalEntityId"), "legalEntityId")));
            }
            catch (Rejection rejection)
            {
                MasterDataImportSupport.AddIssue(issues, row, rejection, "code");
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unique = new List<PartnerCandidate>();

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
            : (await database.BusinessPartners
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && codes.Contains(x.Code))
                .Select(x => x.Code)
                .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);

        var entityIds = unique
            .Where(candidate => candidate.LegalEntityId is not null)
            .Select(candidate => candidate.LegalEntityId!.Value)
            .Distinct()
            .ToArray();
        var entityErrors = new Dictionary<Guid, Rejection>();

        foreach (var entityId in entityIds)
        {
            try
            {
                _ = await legalEntities.GetForTenant(tenantId, entityId, cancellationToken);
            }
            catch (Rejection rejection)
            {
                entityErrors[entityId] = rejection;
            }
        }

        var now = DateTimeOffset.UtcNow;
        var partners = new List<BusinessPartner>();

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

            if (candidate.LegalEntityId is { } entityId && entityErrors.TryGetValue(entityId, out var entityError))
            {
                MasterDataImportSupport.AddIssue(issues, candidate.Row, entityError, "legalEntityId");
                continue;
            }

            partners.Add(new BusinessPartner
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Version = 1,
                Code = candidate.Code,
                Name = candidate.Name,
                CountryCode = candidate.CountryCode,
                IsCustomer = candidate.IsCustomer,
                IsSupplier = candidate.IsSupplier,
                LegalEntityId = candidate.LegalEntityId,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        return (partners, issues);
    }

    private sealed record PartnerCandidate(
        ImportRow Row,
        string Code,
        string Name,
        string CountryCode,
        bool IsCustomer,
        bool IsSupplier,
        Guid? LegalEntityId);
}
