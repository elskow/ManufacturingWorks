using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class UomImportHandler(
    MasterDataDbContext database,
    IAuditTrail auditTrail) : IBulkImportHandler
{
    private static readonly string[] ImportColumns = ["code", "name"];

    public string Kind => "masterdata.uoms";

    public string Title => "Units of measure";

    public string Permission => MasterDataPermissions.UomManage;

    public IReadOnlyList<string> Columns => ImportColumns;

    public IReadOnlyList<string> RequiredColumns => ImportColumns;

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
                "The units-of-measure import has validation issues.");
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.Uoms.AddRange(prepared.Items);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                "A unit code already exists in this tenant.");
        }

        await auditTrail.AppendMany(
            prepared.Items
                .Select(uom => new AuditEntry(
                    "uom.create",
                    "uom",
                    uom.Id,
                    Guid.Empty,
                    null,
                    MasterDataSupport.UomView(uom)))
                .ToList(),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return prepared.Items.Count;
    }

    private async Task<(List<Uom> Items, List<ImportIssue> Issues)> PrepareAsync(
        Guid tenantId,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var issues = new List<ImportIssue>();
        var candidates = new List<(ImportRow Row, string Code, string Name)>();

        foreach (var row in rows)
        {
            try
            {
                var code = MasterDataSupport.Code(row.Value("code"));
                var name = MasterDataSupport.Name(row.Value("name"), 80);
                candidates.Add((row, code, name));
            }
            catch (Rejection rejection)
            {
                MasterDataImportSupport.AddIssue(issues, row, rejection, "code");
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unique = new List<(ImportRow Row, string Code, string Name)>();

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
            : (await database.Uoms
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && codes.Contains(x.Code))
                .Select(x => x.Code)
                .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);

        var items = new List<Uom>();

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

            items.Add(new Uom
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Version = 1,
                Code = candidate.Code,
                Name = candidate.Name,
                IsActive = true,
            });
        }

        return (items, issues);
    }
}
