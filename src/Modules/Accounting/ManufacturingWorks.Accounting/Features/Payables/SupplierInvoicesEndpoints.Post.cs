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
        IExchangeRateReader fxRates,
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

        var fx = await Subledger.ResolveFxAsync(fxRates, tenantId, invoice.Currency, entity.BaseCurrency, invoice.InvoiceDate, cancellationToken);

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
            invoice.SupplierId,
            invoice.PurchaseOrderId,
            invoice.GoodsReceiptId,
            lines
                .Select(x => new SupplierInvoiceLineMatch(x.ItemId, x.Quantity, x.UnitPrice, x.Uom, x.Id))
                .ToList(),
            invoice.Currency,
            invoice.InvoiceDate);
        var matchResult = await procurementMatching.Evaluate(matchRequest, cancellationToken);

        if (matchResult.Status == "exception")
        {
            throw MatchExceptionOpen(matchResult);
        }

        var taxRoutes = await TaxTransactions.ResolveRoutesAsync(
            database,
            tenantId,
            invoice.LegalEntityId,
            "input",
            lines.Select(x => x.TaxCode),
            cancellationToken);
        var roles = new List<string> { ControlRoles.Ap };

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
                var route = taxRoutes[TaxTransactions.NormalizeCode(line.TaxCode)];
                journalLines.Add(new JournalLineInput(
                    route.AccountId,
                    line.TaxAmount,
                    0m,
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
                now,
                Fx: fx),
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

        TaxTransactions.AddRange(
            database,
            tenantId,
            invoice.LegalEntityId,
            journal.Entry.Id,
            invoice.InvoiceDate,
            lines.Select(line =>
            {
                var route = taxRoutes[TaxTransactions.NormalizeCode(line.TaxCode)];

                return new TaxTransactionDraft(
                    line.TaxCode,
                    line.TaxRate,
                    route.TaxCode?.Recoverable ?? false,
                    "input",
                    line.NetAmount,
                    line.TaxAmount,
                    line.Id,
                    line.LineNo,
                    SubledgerDocuments.SupplierInvoice,
                    invoice.Id,
                    invoice.Number,
                    route.AccountId,
                    route.TaxCode?.Jurisdiction ?? "",
                    route.TaxCode?.ReportCode ?? "");
            }).ToList(),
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
                invoice.SupplierId,
                invoice.PurchaseOrderId,
                invoice.GoodsReceiptId,
                lines
                    .Select(x => new SupplierInvoiceLineMatch(x.ItemId, x.Quantity, x.UnitPrice, x.Uom, x.Id))
                    .ToList(),
                invoice.Currency,
                invoice.InvoiceDate),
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
            "The supplier invoice has an open three-way match exception. Clear it through the procurement match endpoint before posting.",
            new Dictionary<string, string>
            {
                ["matchResultId"] = matchResult.Id.ToString(),
                ["supplierInvoiceId"] = matchResult.SupplierInvoiceId.ToString(),
                ["exceptionLines"] = string.Join(",", exceptionLines),
            });
    }
}
