using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class SupplierPaymentsEndpoints
{
    internal static Task<IResult> Post(
        Guid supplierPaymentId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IExchangeRateReader fxRates,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        SubledgerPostingWorkflow.PostAsync(
            database,
            scopeAuthorizer,
            legalEntities,
            fxRates,
            auditTrail,
            httpContextAccessor,
            principal,
            request,
            httpContext,
            new SubledgerPostConfig<SupplierPayment, SupplierPaymentView>(
                supplierPaymentId,
                [SubledgerDocuments.SupplierPayment],
                "No supplier payment matches the identifier.",
                "The supplier payment is already posted.",
                "The supplier payment changed while the request was processed.",
                "The supplier payment was posted concurrently under another identity.",
                "accounting.supplier_payment.post",
                "SupplierPayment",
                FindReadOnlyAsync: (db, tenantId, paymentId, ct) =>
                    db.SupplierPayments
                        .AsNoTracking()
                        .FirstOrDefaultAsync(
                            x => x.TenantId == tenantId && x.Id == paymentId,
                            ct),
                LockAsync: Subledger.LockSupplierPaymentAsync,
                GetLegalEntityId: payment => payment.LegalEntityId,
                GetStatus: payment => payment.Status,
                GetVersion: payment => payment.Version,
                GetJournalEntryId: payment => payment.JournalEntryId,
                GetCurrency: payment => payment.Currency,
                GetPostingDate: payment => payment.PaymentDate,
                BuildViewAsync: (db, payment, ct) => ViewAsync(db, payment, ct),
                ExecuteAsync: async (payment, context, ct) =>
                {
                    var allocations = await database.SupplierPaymentAllocations
                        .AsNoTracking()
                        .Where(x => x.TenantId == context.TenantId && x.SupplierPaymentId == payment.Id)
                        .ToListAsync(ct);

                    if (allocations.Count == 0)
                    {
                        throw new Rejection(
                            RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                            "A supplier payment requires at least one allocation.");
                    }

                    var totalAllocated = Amounts.RoundMoney(allocations.Sum(x => x.Amount));

                    if (totalAllocated > payment.Amount)
                    {
                        throw new Rejection(
                            RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                            "The allocations exceed the payment amount.",
                            new Dictionary<string, string>
                            {
                                ["amount"] = payment.Amount.ToString("0.0000", CultureInfo.InvariantCulture),
                                ["allocated"] = totalAllocated.ToString("0.0000", CultureInfo.InvariantCulture)
                            });
                    }

                    var invoices = await Subledger.LockSupplierInvoicesAsync(
                        database,
                        context.TenantId,
                        allocations.Select(x => x.SupplierInvoiceId).Distinct().ToList(),
                        ct);

                    var byId = invoices.ToDictionary(x => x.Id);

                    foreach (var allocation in allocations)
                    {
                        if (!byId.TryGetValue(allocation.SupplierInvoiceId, out var invoice))
                        {
                            throw new Rejection(
                                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                                "No supplier invoice matches an allocation.");
                        }

                        ValidateAllocation(
                            invoice,
                            payment.LegalEntityId,
                            payment.SupplierId,
                            payment.Currency,
                            allocation.Amount);

                        var open = Amounts.RoundMoney(invoice.OpenAmount - allocation.Amount);

                        var updated = invoice with
                        {
                            OpenAmount = open,
                            Status = Subledger.InvoiceStatus(invoice.GrossAmount, open),
                            Version = invoice.Version + 1
                        };

                        database.Entry(invoice).CurrentValues.SetValues(updated);
                    }

                    var withholdingAmount = payment.WithholdingTaxAmount;
                    var withholdingAccountId = payment.WithholdingAccountId;
                    TaxCode? withholdingCode = null;

                    if (withholdingAmount is { } taxAmount)
                    {
                        if (taxAmount <= 0m
                            || taxAmount >= payment.Amount
                            || payment.WithholdingTaxBase is not { } taxBase
                            || taxBase <= 0m
                            || withholdingAccountId is null
                            || string.IsNullOrWhiteSpace(payment.WithholdingTaxCode))
                        {
                            throw new Rejection(
                                RejectionCodes.ACCOUNTING_WITHHOLDING_INVALID,
                                "The supplier payment carries invalid withholding tax details.",
                                "supplierPaymentId",
                                payment.Id.ToString());
                        }

                        var code = TaxTransactions.NormalizeCode(payment.WithholdingTaxCode);
                        var taxCodes = await TaxTransactions.LoadTaxCodesAsync(
                            database,
                            context.TenantId,
                            payment.LegalEntityId,
                            [code],
                            ct);

                        if (!taxCodes.TryGetValue(code, out var loaded)
                            || !string.Equals(loaded.Kind, "withholding", StringComparison.Ordinal))
                        {
                            throw new Rejection(
                                RejectionCodes.ACCOUNTING_WITHHOLDING_INVALID,
                                "The supplier payment's withholding tax code is not an available withholding tax code.",
                                "withholdingTaxCode",
                                code);
                        }

                        withholdingCode = loaded;
                    }

                    var hasWithholding = withholdingAmount is not null;
                    var withheldAmount = withholdingAmount ?? 0m;

                    var accounts = await Subledger.ControlAccountsAsync(
                        database,
                        context.TenantId,
                        payment.LegalEntityId,
                        [ControlRoles.Ap, ControlRoles.Bank],
                        ct);

                    var journalLines = new List<JournalLineInput>();

                    if (context.Fx is null)
                    {
                        journalLines.Add(Subledger.Debit(
                            accounts[ControlRoles.Ap],
                            payment.Amount,
                            $"{payment.Number} supplier payment"));
                        journalLines.Add(Subledger.Credit(
                            accounts[ControlRoles.Bank],
                            payment.NetCashAmount,
                            $"{payment.Number} supplier payment"));

                        if (hasWithholding)
                        {
                            journalLines.Add(new JournalLineInput(
                                withholdingAccountId!.Value,
                                0m,
                                withheldAmount,
                                $"{payment.Number} withholding tax {payment.WithholdingTaxCode}"));
                        }
                    }
                    else
                    {
                        var invoiceRates = await Subledger.LoadExchangeRatesAsync(
                            database,
                            context.TenantId,
                            invoices.Select(x => x.JournalEntryId),
                            ct);

                        var settlement = SettlementCalculator.ComputeFx(
                            payment.Amount,
                            totalAllocated,
                            allocations
                                .Select(x => (
                                    x.Amount,
                                    Subledger.InvoiceRate(
                                        byId[x.SupplierInvoiceId].JournalEntryId,
                                        invoiceRates)))
                                .ToList(),
                            context.Fx.Rate,
                            isReceivable: false);

                        journalLines.Add(Subledger.Debit(
                            accounts[ControlRoles.Ap],
                            settlement.ControlAmount,
                            $"{payment.Number} supplier payment"));

                        if (hasWithholding)
                        {
                            var withholdingBase = Amounts.ConvertCurrency(
                                withheldAmount,
                                context.Fx.Rate);
                            var bankBase = Amounts.RoundMoney(
                                settlement.SettlementBase - withholdingBase);

                            journalLines.Add(Subledger.Credit(
                                accounts[ControlRoles.Bank],
                                bankBase,
                                $"{payment.Number} supplier payment"));
                            journalLines.Add(new JournalLineInput(
                                withholdingAccountId!.Value,
                                0m,
                                withholdingBase,
                                $"{payment.Number} withholding tax {payment.WithholdingTaxCode}"));
                        }
                        else
                        {
                            journalLines.Add(Subledger.Credit(
                                accounts[ControlRoles.Bank],
                                settlement.SettlementBase,
                                $"{payment.Number} supplier payment"));
                        }

                        if (settlement.FxDifference != 0m)
                        {
                            var fxAccount = await Subledger.FxGainLossAccountAsync(
                                database,
                                context.TenantId,
                                payment.LegalEntityId,
                                ct);

                            journalLines.Add(SettlementCalculator.FxDifferenceLine(
                                fxAccount,
                                settlement.FxDifference,
                                payment.Number));
                        }
                    }

                    var journal = await Subledger.PostAsync(
                        database,
                        numbering,
                        new SubledgerPosting(
                            context.TenantId,
                            payment.LegalEntityId,
                            payment.PaymentDate,
                            payment.Currency,
                            $"Supplier payment {payment.Number}",
                            new JournalSource(
                                "Accounting",
                                SubledgerDocuments.SupplierPayment,
                                payment.Id,
                                SubledgerEvents.SupplierPaymentPosted),
                            journalLines,
                            context.IdempotencyKey,
                            context.UserId,
                            context.CorrelationId,
                            context.Now,
                            Fx: context.Fx is null ? null : context.Fx with { ConvertLines = false }),
                        ct);

                    var posted = payment with
                    {
                        Status = SubledgerStatuses.Posted,
                        JournalEntryId = journal.Entry.Id,
                        PostedAt = context.Now,
                        PostedByUserId = context.UserId,
                        Version = payment.Version + 1
                    };

                    database.Entry(payment).CurrentValues.SetValues(posted);

                    if (hasWithholding && withholdingCode is { } taxCode)
                    {
                        TaxTransactions.AddRange(
                            database,
                            context.TenantId,
                            payment.LegalEntityId,
                            journal.Entry.Id,
                            payment.PaymentDate,
                            [
                                new TaxTransactionDraft(
                                    taxCode.Code,
                                    taxCode.Rate,
                                    false,
                                    "withholding",
                                    payment.WithholdingTaxBase!.Value,
                                    withheldAmount,
                                    payment.Id,
                                    1,
                                    SubledgerDocuments.SupplierPayment,
                                    payment.Id,
                                    payment.Number,
                                    withholdingAccountId,
                                    taxCode.Jurisdiction,
                                    taxCode.ReportCode)
                            ],
                            context.Now);
                    }

                    Subledger.Publish(
                        database,
                        context.TenantId,
                        "SupplierPaymentPosted",
                        eventId => new
                        {
                            eventId,
                            tenantId = context.TenantId,
                            legalEntityId = payment.LegalEntityId,
                            paymentId = payment.Id,
                            supplierId = payment.SupplierId,
                            documentNumber = payment.Number,
                            paidAmount = payment.Amount,
                            netCashAmount = payment.NetCashAmount,
                            withholdingTaxCode = payment.WithholdingTaxCode,
                            withholdingTaxAmount = payment.WithholdingTaxAmount,
                            currencyCode = payment.Currency,
                            allocationCount = allocations.Count,
                            occurredAt = context.Now
                        },
                        context.Now,
                        context.CorrelationId);

                    return new SubledgerPostOutcome<SupplierPaymentView>(
                        journal.Entry,
                        posted.Version,
                        new
                        {
                            payment.Number,
                            status = posted.Status,
                            posted.JournalEntryId,
                            netCashAmount = payment.NetCashAmount,
                            withholdingTaxCode = payment.WithholdingTaxCode,
                            withholdingTaxAmount = payment.WithholdingTaxAmount,
                            allocationCount = allocations.Count
                        },
                        await ViewAsync(database, posted, ct));
                }),
            cancellationToken);
}
