using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed class PurchaseReturnCrediting(
    AccountingDbContext database,
    ILegalEntityDirectory legalEntities,
    IExchangeRateReader fxRates,
    IDocumentNumbering numbering,
    IAuditTrail auditTrail) : IPurchaseReturnCrediting
{
    public async Task<PurchaseReturnCreditResult> CreditReturn(
        PurchaseReturnCreditRequest request,
        CancellationToken cancellationToken)
    {
        var replay = await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == request.TenantId
                    && (x.IdempotencyKey == request.IdempotencyKey
                        || (x.SourceType == SubledgerDocuments.PurchaseReturn
                            && x.SourceId == request.PurchaseReturnId)),
                cancellationToken);

        if (replay is not null)
        {
            if (replay.SourceType != SubledgerDocuments.PurchaseReturn
                || replay.SourceId != request.PurchaseReturnId)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                    "The Idempotency-Key already posted another source document.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
            }

            return new PurchaseReturnCreditResult(replay.Id, replay.Number);
        }

        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var concurrentReplay = await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == request.TenantId
                    && (x.IdempotencyKey == request.IdempotencyKey
                        || (x.SourceType == SubledgerDocuments.PurchaseReturn
                            && x.SourceId == request.PurchaseReturnId)),
                cancellationToken);

        if (concurrentReplay is not null)
        {
            if (concurrentReplay.SourceType != SubledgerDocuments.PurchaseReturn
                || concurrentReplay.SourceId != request.PurchaseReturnId)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                    "The Idempotency-Key already posted another source document.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
            }

            await transaction.CommitAsync(cancellationToken);
            return new PurchaseReturnCreditResult(concurrentReplay.Id, concurrentReplay.Number);
        }

        var invoice = await database.SupplierInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == request.TenantId
                && x.LegalEntityId == request.LegalEntityId
                && x.SupplierId == request.SupplierId
                && x.PurchaseOrderId == request.PurchaseOrderId
                && (x.Status == SubledgerStatuses.Posted || x.Status == SubledgerStatuses.PartiallyPaid))
            .OrderByDescending(x => x.InvoiceDate)
            .ThenByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var unitPrice = request.FallbackUnitPrice;
        var taxCode = request.TaxCode;
        SupplierInvoiceLine? invoiceLine = null;

        if (invoice is not null)
        {
            invoiceLine = await database.SupplierInvoiceLines
                .AsNoTracking()
                .Where(x => x.TenantId == request.TenantId
                    && x.SupplierInvoiceId == invoice.Id
                    && x.ItemId == request.ItemId)
                .OrderBy(x => x.LineNo)
                .FirstOrDefaultAsync(cancellationToken);

            if (invoiceLine is not null)
            {
                unitPrice = invoiceLine.UnitPrice;
                taxCode = string.IsNullOrWhiteSpace(invoiceLine.TaxCode) ? taxCode : invoiceLine.TaxCode;
            }
        }

        var net = Amounts.RoundMoney(request.Quantity * unitPrice);
        var tax = 0m;
        var gross = net;
        TaxCode? resolvedTaxCode = null;

        if (!string.IsNullOrWhiteSpace(taxCode))
        {
            var normalizedCode = TaxTransactions.NormalizeCode(taxCode);
            resolvedTaxCode = await database.TaxCodes
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == request.TenantId
                        && x.LegalEntityId == request.LegalEntityId
                        && x.Code == normalizedCode
                        && x.IsActive,
                    cancellationToken);

            if (resolvedTaxCode is not null)
            {
                (net, tax, gross) = TaxCalculation.Compute(request.Quantity, unitPrice, resolvedTaxCode);
            }
        }

        TaxAccountRoute? taxRoute = null;

        if (resolvedTaxCode is not null)
        {
            var routes = await TaxTransactions.ResolveRoutesAsync(
                database,
                request.TenantId,
                request.LegalEntityId,
                "input",
                [resolvedTaxCode.Code],
                cancellationToken);
            taxRoute = routes[resolvedTaxCode.Code];
        }

        var roles = new List<string> { ControlRoles.Inventory };
        roles.Add(invoice is not null ? ControlRoles.Ap : ControlRoles.GrIr);

        var accounts = await Subledger.ControlAccountsAsync(
            database,
            request.TenantId,
            request.LegalEntityId,
            roles,
            cancellationToken);

        var lines = new List<JournalLineInput>();

        if (invoice is not null)
        {
            lines.Add(new JournalLineInput(
                accounts[ControlRoles.Ap].Id,
                gross,
                0m,
                $"{request.Reason} AP reduction",
                new Dictionary<string, string> { [JournalDimensions.PartnerId] = request.SupplierId.ToString() }));
        }
        else
        {
            lines.Add(Subledger.Debit(
                accounts[ControlRoles.GrIr],
                gross,
                $"{request.Reason} GR/IR reversal"));
        }

        var inventoryValue = Amounts.RoundMoney(request.InventoryValue ?? net);
        lines.Add(Subledger.Credit(
            accounts[ControlRoles.Inventory],
            inventoryValue,
            $"{request.Reason} inventory reversal"));

        var inventoryVariance = Amounts.RoundMoney(inventoryValue - net);

        if (inventoryVariance != 0m)
        {
            var varianceAccount = await database.Accounts
                .AsNoTracking()
                .Where(x => x.TenantId == request.TenantId
                    && x.LegalEntityId == request.LegalEntityId
                    && x.Code == "5400"
                    && x.IsActive)
                .Select(x => (Guid?)x.Id)
                .FirstOrDefaultAsync(cancellationToken)
                ?? accounts[ControlRoles.Expense].Id;
            var dimensions = new Dictionary<string, string> { [JournalDimensions.PartnerId] = request.SupplierId.ToString() };
            lines.Add(inventoryVariance > 0m
                ? new JournalLineInput(
                    varianceAccount,
                    inventoryVariance,
                    0m,
                    $"{request.Reason} purchase price variance loss",
                    dimensions)
                : new JournalLineInput(
                    varianceAccount,
                    0m,
                    -inventoryVariance,
                    $"{request.Reason} purchase price variance gain",
                    dimensions));
        }

        if (tax > 0m)
        {
            lines.Add(new JournalLineInput(
                taxRoute!.AccountId,
                0m,
                tax,
                $"{request.Reason} input tax reversal"));
        }

        var entity = await legalEntities.Get(request.LegalEntityId, cancellationToken);
        var fx = await Subledger.ResolveFxAsync(fxRates, request.TenantId, request.Currency, entity.BaseCurrency, request.CreditDate, cancellationToken);

        var journal = await Subledger.PostAsync(
            database,
            numbering,
            new SubledgerPosting(
                request.TenantId,
                request.LegalEntityId,
                request.CreditDate,
                request.Currency,
                $"Purchase return {request.PurchaseReturnId}",
                new JournalSource(
                    "Accounting",
                    SubledgerDocuments.PurchaseReturn,
                    request.PurchaseReturnId,
                    SubledgerEvents.PurchaseReturnCredited),
                lines,
                request.IdempotencyKey,
                request.ActorUserId,
                request.CorrelationId,
                now,
                Fx: fx),
            cancellationToken);

        if (resolvedTaxCode is not null)
        {
            TaxTransactions.AddRange(
                database,
                request.TenantId,
                request.LegalEntityId,
                journal.Entry.Id,
                request.CreditDate,
                [new TaxTransactionDraft(
                    resolvedTaxCode.Code,
                    resolvedTaxCode.Rate,
                    resolvedTaxCode.Recoverable,
                    "input",
                    -net,
                    -tax,
                    invoiceLine?.Id ?? request.PurchaseReturnId,
                    1,
                    SubledgerDocuments.PurchaseReturn,
                    request.PurchaseReturnId,
                    journal.Entry.Number,
                    taxRoute?.AccountId ?? resolvedTaxCode.AccountId,
                    resolvedTaxCode.Jurisdiction,
                    resolvedTaxCode.ReportCode)],
                now);
        }

        if (invoice is not null)
        {
            var locked = await Subledger.LockSupplierInvoiceAsync(
                database,
                request.TenantId,
                invoice.Id,
                cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier invoice matches the identifier.");

            var nextOpen = Math.Max(0m, Amounts.RoundMoney(locked.OpenAmount - gross));
            var updated = locked with
            {
                OpenAmount = nextOpen,
                Status = Subledger.InvoiceStatus(locked.GrossAmount, nextOpen),
                Version = locked.Version + 1,
            };

            database.Entry(locked).CurrentValues.SetValues(updated);
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var raced = await database.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == request.TenantId
                        && (x.IdempotencyKey == request.IdempotencyKey
                            || (x.SourceType == SubledgerDocuments.PurchaseReturn
                                && x.SourceId == request.PurchaseReturnId)),
                    cancellationToken);

            if (raced is not null)
            {
                return new PurchaseReturnCreditResult(raced.Id, raced.Number);
            }

            throw;
        }

        await Subledger.AuditJournalAsync(auditTrail, journal.Entry, cancellationToken);

        return new PurchaseReturnCreditResult(journal.Entry.Id, journal.Entry.Number);
    }
}
