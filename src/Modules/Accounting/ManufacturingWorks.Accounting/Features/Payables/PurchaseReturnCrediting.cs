using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed class PurchaseReturnCrediting(
    AccountingDbContext database,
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
                x => x.TenantId == request.TenantId && x.IdempotencyKey == request.IdempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            return new PurchaseReturnCreditResult(replay.Id, replay.Number);
        }

        var now = DateTimeOffset.UtcNow;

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

        if (invoice is not null)
        {
            var line = await database.SupplierInvoiceLines
                .AsNoTracking()
                .Where(x => x.TenantId == request.TenantId
                    && x.SupplierInvoiceId == invoice.Id
                    && x.ItemId == request.ItemId)
                .OrderBy(x => x.LineNo)
                .FirstOrDefaultAsync(cancellationToken);

            if (line is not null)
            {
                unitPrice = line.UnitPrice;
                taxCode = string.IsNullOrWhiteSpace(line.TaxCode) ? taxCode : line.TaxCode;
            }
        }

        var net = Amounts.RoundMoney(request.Quantity * unitPrice);
        var tax = 0m;
        var gross = net;

        if (invoice is not null && !string.IsNullOrWhiteSpace(taxCode))
        {
            var code = await database.TaxCodes
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == request.TenantId
                        && x.LegalEntityId == request.LegalEntityId
                        && x.Code == taxCode
                        && x.IsActive,
                    cancellationToken);

            if (code is not null)
            {
                (net, tax, gross) = TaxCalculation.Compute(request.Quantity, unitPrice, code);
            }
        }
        var roles = new List<string> { ControlRoles.Inventory };

        if (invoice is not null)
        {
            roles.Add(ControlRoles.Ap);
        }
        else
        {
            roles.Add(ControlRoles.GrIr);
        }

        if (tax > 0m)
        {
            roles.Add(ControlRoles.TaxInput);
        }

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
                net,
                $"{request.Reason} GR/IR reversal"));
        }

        lines.Add(Subledger.Credit(
            accounts[ControlRoles.Inventory],
            net,
            $"{request.Reason} inventory reversal"));

        if (tax > 0m)
        {
            lines.Add(Subledger.Credit(
                accounts[ControlRoles.TaxInput],
                tax,
                $"{request.Reason} input tax reversal"));
        }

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
                now),
            cancellationToken);

        if (invoice is not null)
        {
            var locked = await Subledger.LockSupplierInvoiceAsync(
                database,
                request.TenantId,
                invoice.Id,
                cancellationToken);

            if (locked is not null)
            {
                var nextOpen = Math.Max(0m, Amounts.RoundMoney(locked.OpenAmount - gross));
                var updated = locked with
                {
                    OpenAmount = nextOpen,
                    Status = Subledger.InvoiceStatus(locked.GrossAmount, nextOpen),
                    Version = locked.Version + 1,
                };

                database.Entry(locked).CurrentValues.SetValues(updated);
                await database.SaveChangesAsync(cancellationToken);
            }
        }

        await Subledger.AuditJournalAsync(auditTrail, journal.Entry, cancellationToken);

        return new PurchaseReturnCreditResult(journal.Entry.Id, journal.Entry.Number);
    }
}
