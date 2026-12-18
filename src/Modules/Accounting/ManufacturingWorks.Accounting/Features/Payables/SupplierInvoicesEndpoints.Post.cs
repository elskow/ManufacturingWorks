using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Accounting;

internal static partial class SupplierInvoicesEndpoints
{
    internal static async Task<IResult> Post(
        Guid supplierInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IPurchaseOrderInvoicing purchaseOrderInvoicing,
        IProcurementMatching procurementMatching,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;

        var existingJournal = await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (existingJournal is not null
            && (!string.Equals(existingJournal.SourceType, SubledgerDocuments.SupplierInvoice, StringComparison.Ordinal)
                || existingJournal.SourceId != supplierInvoiceId))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                "The Idempotency-Key already posted another source document.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
        }

        if (existingJournal is not null)
        {
            var alreadyPosted = await database.SupplierInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == supplierInvoiceId,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier invoice matches the identifier.");

            if (alreadyPosted.Status != SubledgerStatuses.Draft)
            {
                await scopeAuthorizer.Demand(AccountingPermissions.LedgerPost, alreadyPosted.LegalEntityId, cancellationToken);

                var postedLines = await database.SupplierInvoiceLines
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId && x.SupplierInvoiceId == alreadyPosted.Id)
                    .OrderBy(x => x.LineNo)
                    .ToListAsync(cancellationToken);

                await RecordMatchAsync(purchaseOrderInvoicing, tenantId, alreadyPosted, postedLines, cancellationToken);

                return Results.Ok(await ViewAsync(database, alreadyPosted, false, cancellationToken));
            }
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var invoice = await Subledger.LockSupplierInvoiceAsync(database, tenantId, supplierInvoiceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.LedgerPost, invoice.LegalEntityId, cancellationToken);

        if (invoice.Status != SubledgerStatuses.Draft)
        {
            var replayedJournal = existingJournal ?? await database.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                    cancellationToken);

            if (replayedJournal is not null && invoice.JournalEntryId == replayedJournal.Id)
            {
                await transaction.CommitAsync(cancellationToken);
                return Results.Ok(await ViewAsync(database, invoice, false, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_ENTRY_IMMUTABLE,
                "The supplier invoice is already posted.",
                new Dictionary<string, string> { ["status"] = invoice.Status });
        }

        request.RequireVersion(invoice.Version);

        var entity = await legalEntities.Get(invoice.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        AccountingFormat.EnsureBaseCurrency(invoice.Currency, entity.BaseCurrency);

        var lines = await database.SupplierInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SupplierInvoiceId == invoice.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        if (lines.Count == 0)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_UNBALANCED, "The supplier invoice carries no lines.");
        }

        var matchRequest = new SupplierInvoiceMatchRequest(
            tenantId,
            invoice.Id,
            invoice.SupplierInvoiceNumber,
            invoice.LegalEntityId,
            invoice.PurchaseOrderId,
            invoice.GoodsReceiptId,
            lines
                .Select(x => new SupplierInvoiceLineMatch(x.ItemId, x.Quantity, x.UnitPrice, x.Uom, x.Id))
                .ToList(),
            invoice.Currency);
        var matchResult = await procurementMatching.Evaluate(matchRequest, cancellationToken);

        if (matchResult.Status == "exception")
        {
            var overrideReason = string.IsNullOrWhiteSpace(invoice.OverrideReason)
                ? null
                : invoice.OverrideReason.Trim();

            if (overrideReason is null)
            {
                throw MatchExceptionOpen(matchResult);
            }

            if (!await scopeAuthorizer.Allows(
                    AccountingPermissions.ProcurementMatchOverride,
                    invoice.LegalEntityId,
                    cancellationToken))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_MATCH_OVERRIDE_FORBIDDEN,
                    "Clearing a three-way match exception requires the procurement.match.override permission.",
                    new Dictionary<string, string>
                    {
                        ["matchResultId"] = matchResult.Id.ToString(),
                        ["supplierInvoiceId"] = invoice.Id.ToString(),
                    });
            }

            matchResult = await procurementMatching.Evaluate(
                matchRequest with
                {
                    OverrideReason = overrideReason,
                    OverrideActorUserId = session.UserId,
                },
                cancellationToken);

            if (matchResult.Status == "exception")
            {
                throw MatchExceptionOpen(matchResult);
            }
        }

        var roles = new List<string> { ControlRoles.Ap };

        if (lines.Any(x => x.TaxAmount > 0m))
        {
            roles.Add(ControlRoles.TaxInput);
        }

        roles.AddRange(lines
            .Select(x => x.AccountRole.Length > 0 ? x.AccountRole : ControlRoles.Expense)
            .Distinct(StringComparer.Ordinal));

        var accounts = await Subledger.ControlAccountsAsync(
            database,
            tenantId,
            invoice.LegalEntityId,
            roles,
            cancellationToken);

        var journalLines = new List<JournalLineInput>(lines.Count * 2 + 1);

        foreach (var line in lines)
        {
            var role = line.AccountRole.Length > 0 ? line.AccountRole : ControlRoles.Expense;
            var debitAccount = accounts[role];

            if (line.NetAmount > 0m)
            {
                journalLines.Add(Subledger.Debit(
                    debitAccount,
                    line.NetAmount,
                    $"{invoice.Number} {line.Description ?? line.ItemId.ToString()}"));
            }

            if (line.TaxAmount > 0m)
            {
                journalLines.Add(Subledger.Debit(
                    accounts[ControlRoles.TaxInput],
                    line.TaxAmount,
                    $"{invoice.Number} tax {line.TaxCode}"));
            }
        }

        journalLines.Add(Subledger.Credit(
            accounts[ControlRoles.Ap],
            invoice.GrossAmount,
            $"{invoice.Number} {invoice.SupplierInvoiceNumber}"));

        var journal = await Subledger.PostAsync(
            database,
            numbering,
            new SubledgerPosting(
                tenantId,
                invoice.LegalEntityId,
                invoice.InvoiceDate,
                invoice.Currency,
                $"Supplier invoice {invoice.Number}",
                new JournalSource(
                    "Accounting",
                    SubledgerDocuments.SupplierInvoice,
                    invoice.Id,
                    SubledgerEvents.SupplierInvoicePosted,
                    MatchReferenceId: matchResult.Id),
                journalLines,
                idempotencyKey,
                session.UserId,
                correlationId,
                now),
            cancellationToken);

        var postedInvoice = invoice with
        {
            Status = SubledgerStatuses.Posted,
            OpenAmount = invoice.GrossAmount,
            MatchReferenceId = matchResult.Id,
            JournalEntryId = journal.Entry.Id,
            PostedAt = now,
            PostedByUserId = session.UserId,
            Version = invoice.Version + 1,
        };

        database.Entry(invoice).CurrentValues.SetValues(postedInvoice);

        var taxCodes = await TaxTransactions.LoadTaxCodesAsync(
            database,
            tenantId,
            invoice.LegalEntityId,
            lines.Select(x => x.TaxCode),
            cancellationToken);
        TaxTransactions.AddRange(
            database,
            tenantId,
            invoice.LegalEntityId,
            journal.Entry.Id,
            invoice.InvoiceDate,
            lines.Select(line => new TaxTransactionDraft(
                line.TaxCode,
                line.TaxRate,
                taxCodes.GetValueOrDefault(line.TaxCode)?.Recoverable ?? false,
                "input",
                line.NetAmount,
                line.TaxAmount,
                line.Id,
                line.LineNo,
                SubledgerDocuments.SupplierInvoice,
                invoice.Id,
                invoice.Number)).ToList(),
            now);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "SupplierInvoicePosted",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = invoice.LegalEntityId,
                    supplierInvoiceId = invoice.Id,
                    supplierId = invoice.SupplierId,
                    supplierInvoiceNumber = invoice.SupplierInvoiceNumber,
                    documentNumber = invoice.Number,
                    outstandingAmount = invoice.GrossAmount,
                    currencyCode = invoice.Currency,
                    dueDate = invoice.DueDate,
                    occurredAt = now,
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The supplier invoice changed while the request was processed.");
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var current = await database.SupplierInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == supplierInvoiceId,
                    cancellationToken);

            if (current is not null && current.Status != SubledgerStatuses.Draft)
            {
                return Results.Ok(await ViewAsync(database, current, false, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The supplier invoice was posted concurrently under another identity.");
        }

        await RecordMatchAsync(purchaseOrderInvoicing, tenantId, postedInvoice, lines, cancellationToken);

        await Subledger.AuditJournalAsync(auditTrail, journal.Entry, cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "accounting.supplier_invoice.post",
                "SupplierInvoice",
                invoice.Id,
                invoice.LegalEntityId,
                new { status = SubledgerStatuses.Draft },
                new
                {
                    invoice.Number,
                    status = postedInvoice.Status,
                    postedInvoice.OpenAmount,
                    journalEntryId = journal.Entry.Id,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(postedInvoice.Version);
        return Results.Ok(await ViewAsync(database, postedInvoice, false, cancellationToken));
    }

    private static async Task RecordMatchAsync(
        IPurchaseOrderInvoicing purchaseOrderInvoicing,
        Guid tenantId,
        SupplierInvoice invoice,
        IReadOnlyList<SupplierInvoiceLine> lines,
        CancellationToken cancellationToken)
    {
        if (invoice.PurchaseOrderId is null && invoice.GoodsReceiptId is null)
        {
            return;
        }

        await purchaseOrderInvoicing.RecordSupplierInvoice(
            new SupplierInvoiceMatchRequest(
                tenantId,
                invoice.Id,
                invoice.SupplierInvoiceNumber,
                invoice.LegalEntityId,
                invoice.PurchaseOrderId,
                invoice.GoodsReceiptId,
                lines
                    .Select(x => new SupplierInvoiceLineMatch(x.ItemId, x.Quantity, x.UnitPrice, x.Uom, x.Id))
                    .ToList(),
                invoice.Currency),
            cancellationToken);
    }

    private static Rejection MatchExceptionOpen(MatchResult matchResult)
    {
        var exceptionLines = matchResult.Lines
            .Where(x => x.Status == "exception")
            .Select(x => x.PurchaseOrderLineId?.ToString() ?? x.ItemId.ToString())
            .ToList();

        return new Rejection(
            RejectionCodes.PROCUREMENT_MATCH_EXCEPTION_OPEN,
            "The supplier invoice has an open three-way match exception.",
            new Dictionary<string, string>
            {
                ["matchResultId"] = matchResult.Id.ToString(),
                ["supplierInvoiceId"] = matchResult.SupplierInvoiceId.ToString(),
                ["exceptionLines"] = string.Join(",", exceptionLines),
            });
    }
}
