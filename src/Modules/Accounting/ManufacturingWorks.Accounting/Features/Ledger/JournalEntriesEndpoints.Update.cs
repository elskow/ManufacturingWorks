using System.Globalization;
using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record JournalEntryUpdateRequest(
    string? Description,
    string? Reason,
    DateOnly? EntryDate);

internal static partial class JournalEntriesEndpoints
{
    internal static async Task<IResult> Update(
        Guid journalEntryId,
        JournalEntryUpdateRequest body,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        IUserDirectory users,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var entry = await LockEntryAsync(database, tenantId, journalEntryId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No journal entry matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.JournalManage, entry.LegalEntityId, cancellationToken);
        request.RequireVersion(entry.Version);

        if (entry.Status != JournalStatuses.Draft)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTED_IMMUTABLE,
                "A posted journal entry cannot be edited; correct it with a reversal entry.",
                new Dictionary<string, string>
                {
                    ["status"] = entry.Status,
                    ["number"] = entry.Number
                });
        }

        var description = entry.Description;

        if (body.Description is not null)
        {
            description = Format.Text(body.Description, "description", JournalEntry.DescriptionMaxLength, false);

            if (description.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "description may not be empty.",
                    new Dictionary<string, string> { ["description"] = "Required." });
            }
        }

        var reason = entry.Reason;

        if (body.Reason is not null)
        {
            var trimmed = body.Reason.Trim();

            if (trimmed.Length is 0 or > 512)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_REASON_REQUIRED,
                    "A journal entry reason is required and may not exceed 512 characters.",
                    new Dictionary<string, string> { ["reason"] = "Required, at most 512 characters." });
            }

            reason = trimmed;
        }

        var entryDate = entry.EntryDate;
        var fiscalPeriodId = entry.FiscalPeriodId;

        if (body.EntryDate is { } requestedDate && requestedDate != entry.EntryDate)
        {
            var period = await AccountingPeriods.LockForDateAsync(
                database,
                tenantId,
                entry.LegalEntityId,
                requestedDate,
                cancellationToken);

            if (period is null || period.Status != "open")
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PERIOD_CLOSED,
                    "No open fiscal period covers the entry date.",
                    new Dictionary<string, string> { ["entryDate"] = requestedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
            }

            entryDate = requestedDate;
            fiscalPeriodId = period.Id;
        }

        if (description == entry.Description
            && reason == entry.Reason
            && entryDate == entry.EntryDate)
        {
            await transaction.RollbackAsync(cancellationToken);
            httpContext.SetVersionHeader(entry.Version);
            return Results.Ok(await JournalEntryViews.BuildOneAsync(database, users, entry, cancellationToken));
        }

        var updated = entry with
        {
            Description = description,
            Reason = reason,
            EntryDate = entryDate,
            FiscalPeriodId = fiscalPeriodId,
            Version = entry.Version + 1
        };

        database.Entry(entry).CurrentValues.SetValues(updated);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The journal entry changed while the request was processed.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.journal.update",
                "JournalEntry",
                entry.Id,
                entry.LegalEntityId,
                new { entry.Description, entry.Reason, entry.EntryDate },
                new { updated.Description, updated.Reason, updated.EntryDate, updated.Version }),
            cancellationToken);

        httpContext.SetVersionHeader(updated.Version);
        return Results.Ok(await JournalEntryViews.BuildOneAsync(database, users, updated, cancellationToken));
    }
}
