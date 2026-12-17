using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class FiscalPeriodsEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        FiscalPeriodCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.JournalPost);
        var tenantId = session.RequiredTenantId;

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var (year, month) = ParseMonth(body.PeriodMonth);

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var lockKey = $"{tenantId:N}:{body.LegalEntityId:N}";

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
            cancellationToken);

        var duplicate = await database.FiscalPeriods
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.Year == year
                    && x.Month == month,
                cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_EXISTS,
                "The fiscal period already exists for the legal entity.",
                new Dictionary<string, string> { ["periodMonth"] = AccountingFormat.PeriodMonth(year, month) });
        }

        var openExists = await database.FiscalPeriods
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.Status == "open",
                cancellationToken);

        if (openExists)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_OPEN_EXISTS,
                "The legal entity already has an open fiscal period.",
                new Dictionary<string, string> { ["legalEntityId"] = body.LegalEntityId.ToString() });
        }

        var period = new FiscalPeriod
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            Year = year,
            Month = month,
            Status = "open",
            Version = 1,
        };

        database.FiscalPeriods.Add(period);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_EXISTS,
                "The fiscal period already exists for the legal entity.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.period.open",
                "FiscalPeriod",
                period.Id,
                period.LegalEntityId,
                null,
                new { period.Year, period.Month, period.Status }),
            cancellationToken);

        httpContext.SetVersionHeader(period.Version);
        return Results.Created($"/api/v1/fiscal-periods/{period.Id}", View(period));
    }

}
