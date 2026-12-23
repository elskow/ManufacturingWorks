using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Manufacturing;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record ReconciliationRowData(
    string ControlKind,
    string? ControlAccountCode,
    Guid? PartnerId,
    decimal ControlBalance,
    decimal SubledgerBalance,
    decimal Difference,
    string Status,
    string? Code,
    decimal? OpenReceiptValue = null,
    decimal? InvoiceClearing = null);

internal sealed record ReconciliationReport(
    Guid LegalEntityId,
    Guid FiscalPeriodId,
    string PeriodMonth,
    string Currency,
    DateOnly AsOfDate,
    IReadOnlyList<ReconciliationRowData> Rows,
    int DraftJournalCount,
    int PendingPostingRequestCount,
    int OpenBankStatementCount,
    decimal GrIrReceiptValue,
    decimal GrIrInvoiceClearing,
    decimal GrIrReturnClearing);

internal sealed record GrIrReconciliation(
    decimal ReceiptValue,
    decimal InvoiceClearing,
    decimal ReturnClearing,
    ReconciliationRowData Row);

internal sealed record CloseChecklistEvaluation(
    CloseChecklistView View,
    IReadOnlyList<ReconciliationRowData> Rows,
    int DraftJournalCount,
    int PendingPostingRequestCount,
    int ControlDifferenceCount,
    int BlockedCheckCount);

internal sealed class PeriodCloseService(
    AccountingDbContext database,
    IInventoryControlFactsReader inventoryFacts,
    IWipControlFactsReader wipFacts)
{
    internal const decimal Tolerance = 0.0100m;

    private static readonly string[] PartnerControlKinds = [ControlRoles.Ap, ControlRoles.Ar];

    internal static DateOnly PeriodEnd(FiscalPeriod period) =>
        new(period.Year, period.Month, DateTime.DaysInMonth(period.Year, period.Month));

    internal static bool IsImmediatelyPreceding(FiscalPeriod earlier, FiscalPeriod later) =>
        (earlier.Year == later.Year && earlier.Month + 1 == later.Month)
        || (earlier.Year + 1 == later.Year && earlier.Month == 12 && later.Month == 1);

    internal async Task<ReconciliationReport> ReconcileAsync(
        Guid tenantId,
        LegalEntitySnapshot entity,
        FiscalPeriod period,
        CancellationToken cancellationToken)
    {
        var asOfDate = PeriodEnd(period);
        var (periodStartUtc, periodEndUtc) = PeriodRange(entity.TimeZone, period);
        var accounts = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == period.LegalEntityId
                && x.IsControl
                && x.IsActive)
            .OrderBy(x => x.Code)
            .ToListAsync(cancellationToken);

        var rows = new List<ReconciliationRowData>();

        foreach (var kind in PartnerControlKinds)
        {
            var account = FindControl(accounts, kind);
            var subledger = kind == ControlRoles.Ap
                ? await ApSubledgerAsync(tenantId, period.LegalEntityId, asOfDate, cancellationToken)
                : await ArSubledgerAsync(tenantId, period.LegalEntityId, asOfDate, cancellationToken);

            if (account is null)
            {
                var subledgerTotal = Amounts.RoundMoney(subledger.Values.Sum());

                rows.Add(new ReconciliationRowData(
                    kind,
                    null,
                    null,
                    0m,
                    subledgerTotal,
                    Amounts.RoundMoney(-subledgerTotal),
                    "control_account_missing",
                    RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_MISSING));
                continue;
            }

            var controlLines = await LoadControlLinesAsync(tenantId, period.LegalEntityId, account, asOfDate, cancellationToken);
            var partnerBySource = await LoadPartnerMapAsync(tenantId, period.LegalEntityId, controlLines, cancellationToken);
            var controlByPartner = new Dictionary<Guid, decimal>();
            var unattributedControl = 0m;

            foreach (var line in controlLines)
            {
                var signed = Signed(line.Debit, line.Credit, account.NormalBalance);
                var partnerId = PartnerFromDimensions(line.Dimensions);

                if (partnerId is null && partnerBySource.TryGetValue((line.SourceType, line.SourceId), out var mapped))
                {
                    partnerId = mapped;
                }

                if (partnerId is { } partner)
                {
                    controlByPartner[partner] = controlByPartner.GetValueOrDefault(partner) + signed;
                }
                else
                {
                    unattributedControl += signed;
                }
            }

            rows.AddRange(BuildPartnerRows(kind, account, controlByPartner, unattributedControl, subledger));
        }

        var inventoryAccount = FindControl(accounts, ControlRoles.Inventory);
        var inventory = await inventoryFacts.Get(
            tenantId,
            period.LegalEntityId,
            periodStartUtc,
            periodEndUtc,
            cancellationToken);
        rows.Add(await BuildSingleRowAsync(
            tenantId,
            period.LegalEntityId,
            "inventory",
            inventoryAccount,
            inventory.Valuation,
            asOfDate,
            cancellationToken));

        var wipAccount = FindControl(accounts, ControlRoles.Wip);
        var wipValue = await wipFacts.GetWipValue(
            tenantId,
            period.LegalEntityId,
            periodEndUtc,
            cancellationToken);
        rows.Add(await BuildSingleRowAsync(
            tenantId,
            period.LegalEntityId,
            "wip",
            wipAccount,
            wipValue,
            asOfDate,
            cancellationToken));

        var grIrAccount = FindControl(accounts, ControlRoles.GrIr);
        var grIr = await GrIrReconcileAsync(
            tenantId,
            period.LegalEntityId,
            grIrAccount,
            asOfDate,
            cancellationToken);
        rows.Add(grIr.Row);

        var draftJournals = await database.JournalEntries
            .AsNoTracking()
            .CountAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == period.LegalEntityId
                    && x.FiscalPeriodId == period.Id
                    && x.Status == JournalStatuses.Draft,
                cancellationToken);

        var openBankStatements = await database.BankStatements
            .AsNoTracking()
            .CountAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == period.LegalEntityId
                    && x.Status == SubledgerStatuses.Open,
                cancellationToken);

        return new ReconciliationReport(
            period.LegalEntityId,
            period.Id,
            AccountingFormat.PeriodMonth(period.Year, period.Month),
            entity.BaseCurrency,
            asOfDate,
            rows,
            draftJournals,
            inventory.PendingPostingCount,
            openBankStatements,
            grIr.ReceiptValue,
            grIr.InvoiceClearing,
            grIr.ReturnClearing);
    }

    internal CloseChecklistEvaluation BuildChecklist(FiscalPeriod period, ReconciliationReport report)
    {
        var checks = new List<CloseCheckItemView>
        {
            new(
                "draft_journals",
                "Draft journals posted",
                "Financial accountant",
                report.DraftJournalCount == 0 ? "clear" : "blocked",
                true,
                report.DraftJournalCount,
                report.DraftJournalCount == 0
                    ? "No draft journals remain in the period."
                    : $"{report.DraftJournalCount} draft journal(s) remain in the period."),
            new(
                "unposted_posting_requests",
                "Unposted posting requests cleared",
                "Inventory",
                report.PendingPostingRequestCount == 0 ? "clear" : "blocked",
                true,
                report.PendingPostingRequestCount,
                report.PendingPostingRequestCount == 0
                    ? "No stock posting is waiting for accounting."
                    : $"{report.PendingPostingRequestCount} stock posting(s) are waiting for accounting."),
        };

        checks.Add(ReconciliationCheck(report, ControlRoles.Ap, "AP control reconciled to open items", "Accounts payable"));
        checks.Add(ReconciliationCheck(report, ControlRoles.Ar, "AR control reconciled to open items", "Accounts receivable"));
        checks.Add(ReconciliationCheck(report, "inventory", "Inventory valuation reconciled to control", "Cost accountant"));
        checks.Add(ReconciliationCheck(report, ControlRoles.Wip, "WIP value reconciled to control", "Cost accountant"));
        checks.Add(GrIrReconciliationCheck(report));
        checks.Add(new CloseCheckItemView(
            "bank_reconciliation",
            "Bank statements reconciled",
            "Finance",
            report.OpenBankStatementCount == 0 ? "clear" : "attention",
            false,
            report.OpenBankStatementCount,
            report.OpenBankStatementCount == 0
                ? "No open bank statements remain for the legal entity."
                : $"{report.OpenBankStatementCount} bank statement(s) remain open."));

        var controlDifferenceCount = report.Rows.Count(x => x.Code is not null);
        var blockedCheckCount = checks.Count(x => x.Blocking && x.Status != "clear");
        var rows = report.Rows.Select(row => ToView(row, report.Currency)).ToList();
        var view = new CloseChecklistView(
            period.Id,
            period.LegalEntityId,
            report.PeriodMonth,
            period.Status,
            report.Currency,
            report.AsOfDate,
            period.Status == "open" && blockedCheckCount == 0,
            period.Version,
            checks,
            rows);

        return new CloseChecklistEvaluation(
            view,
            report.Rows,
            report.DraftJournalCount,
            report.PendingPostingRequestCount,
            controlDifferenceCount,
            blockedCheckCount);
    }

    internal ControlReconciliationView BuildReconciliationView(FiscalPeriod period, ReconciliationReport report)
    {
        var visible = report.Rows
            .Where(row => row.ControlBalance != 0m || row.SubledgerBalance != 0m)
            .ToList();

        if (visible.Count == 0)
        {
            visible = report.Rows.ToList();
        }

        var rows = visible.Select(row => ToView(row, report.Currency)).ToList();
        var status = rows.Any(row => row.Code is not null) ? "mismatch" : "reconciled";

        return new ControlReconciliationView(
            period.LegalEntityId,
            period.Id,
            report.PeriodMonth,
            report.Currency,
            report.AsOfDate,
            status,
            rows);
    }

    internal async Task RecordControlDiscrepanciesAsync(
        FiscalPeriod period,
        CloseChecklistEvaluation evaluation,
        Guid actorUserId,
        string correlationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var existing = await database.ReconciliationDiscrepancies
            .Where(x => x.TenantId == period.TenantId && x.FiscalPeriodId == period.Id)
            .ToListAsync(cancellationToken);

        if (existing.Count > 0)
        {
            database.ReconciliationDiscrepancies.RemoveRange(existing);
        }

        var periodMonth = AccountingFormat.PeriodMonth(period.Year, period.Month);

        foreach (var row in evaluation.Rows.Where(x => string.Equals(x.Code, RejectionCodes.ACCOUNTING_CONTROL_MISMATCH, StringComparison.Ordinal)))
        {
            database.ReconciliationDiscrepancies.Add(new ReconciliationDiscrepancy
            {
                Id = Guid.NewGuid(),
                TenantId = period.TenantId,
                LegalEntityId = period.LegalEntityId,
                FiscalPeriodId = period.Id,
                ControlKind = row.ControlKind,
                ControlAccountCode = row.ControlAccountCode ?? "",
                PartnerId = row.PartnerId,
                ControlBalance = row.ControlBalance,
                SubledgerBalance = row.SubledgerBalance,
                Difference = row.Difference,
                Code = row.Code!,
                RecordedByUserId = actorUserId,
                RecordedAt = now,
            });

            var eventId = Guid.NewGuid();

            Outbox.Add(
                database,
                Outbox.Create(
                    period.TenantId,
                    eventId,
                    "ControlMismatchDetected",
                    new
                    {
                        eventId,
                        tenantId = period.TenantId,
                        legalEntityId = period.LegalEntityId,
                        fiscalPeriodId = period.Id,
                        periodMonth,
                        controlKind = row.ControlKind,
                        controlAccountCode = row.ControlAccountCode ?? "",
                        partnerId = row.PartnerId,
                        controlBalance = row.ControlBalance,
                        subledgerBalance = row.SubledgerBalance,
                        difference = row.Difference,
                        code = row.Code,
                        occurredAt = now,
                    },
                    now,
                    correlationId));
        }
    }

    internal static IReadOnlyDictionary<string, string> CloseRejectionFields(CloseChecklistEvaluation evaluation)
    {
        var fields = new Dictionary<string, string>
        {
            ["blockedChecks"] = string.Join(", ", evaluation.View.Checks
                .Where(x => x.Blocking && x.Status != "clear")
                .Select(x => x.Key)),
            ["draftJournals"] = evaluation.DraftJournalCount.ToString(CultureInfo.InvariantCulture),
            ["unpostedPostingRequests"] = evaluation.PendingPostingRequestCount.ToString(CultureInfo.InvariantCulture),
            ["controlDifferences"] = evaluation.ControlDifferenceCount.ToString(CultureInfo.InvariantCulture),
        };

        return fields;
    }

    private static CloseCheckItemView ReconciliationCheck(
        ReconciliationReport report,
        string controlKind,
        string label,
        string owner)
    {
        var rows = report.Rows.Where(x => string.Equals(x.ControlKind, controlKind, StringComparison.Ordinal)).ToList();
        var controlTotal = Amounts.RoundMoney(rows.Sum(x => x.ControlBalance));
        var subledgerTotal = Amounts.RoundMoney(rows.Sum(x => x.SubledgerBalance));
        var differenceTotal = Amounts.RoundMoney(rows.Sum(x => x.Difference));
        var missingAccount = rows.Any(x => string.Equals(x.Code, RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_MISSING, StringComparison.Ordinal));
        var mismatches = rows.Count(x => string.Equals(x.Code, RejectionCodes.ACCOUNTING_CONTROL_MISMATCH, StringComparison.Ordinal));
        var blocked = missingAccount || mismatches > 0;
        var blockerCount = missingAccount ? 1 : mismatches;

        string detail;

        if (missingAccount)
        {
            detail = "No active control account is configured for this role.";
        }
        else if (blocked)
        {
            detail = string.Create(
                CultureInfo.InvariantCulture,
                $"Control {controlTotal:0.0000}, subledger {subledgerTotal:0.0000}, difference {differenceTotal:0.0000} across {blockerCount} line(s).");
        }
        else
        {
            detail = string.Create(
                CultureInfo.InvariantCulture,
                $"Control {controlTotal:0.0000} equals subledger {subledgerTotal:0.0000}.");
        }

        return new CloseCheckItemView(
            $"{controlKind}_control_reconciliation",
            label,
            owner,
            blocked ? "blocked" : "clear",
            true,
            blockerCount,
            detail);
    }

    private static CloseCheckItemView GrIrReconciliationCheck(ReconciliationReport report)
    {
        var rows = report.Rows
            .Where(x => string.Equals(x.ControlKind, ControlRoles.GrIr, StringComparison.Ordinal))
            .ToList();
        var controlTotal = Amounts.RoundMoney(rows.Sum(x => x.ControlBalance));
        var subledgerTotal = Amounts.RoundMoney(rows.Sum(x => x.SubledgerBalance));
        var differenceTotal = Amounts.RoundMoney(rows.Sum(x => x.Difference));
        var missingAccount = rows.Any(x => string.Equals(x.Code, RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_MISSING, StringComparison.Ordinal));
        var mismatches = rows.Count(x => string.Equals(x.Code, RejectionCodes.ACCOUNTING_CONTROL_MISMATCH, StringComparison.Ordinal));
        var blocked = missingAccount || mismatches > 0;
        var blockerCount = missingAccount ? 1 : mismatches;

        var detail = missingAccount
            ? "No active control account is configured for this role."
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Open receipt value {report.GrIrReceiptValue:0.0000}, posted supplier invoice clearing {report.GrIrInvoiceClearing:0.0000}, purchase return clearing {report.GrIrReturnClearing:0.0000}; open GR/IR {subledgerTotal:0.0000}, control {controlTotal:0.0000}, difference {differenceTotal:0.0000}.");

        return new CloseCheckItemView(
            "gr_ir_control_reconciliation",
            "GR/IR reconciled to receipts and invoice clearing",
            "Accounts payable",
            blocked ? "blocked" : "clear",
            true,
            blockerCount,
            detail);
    }

    private static ControlReconciliationRowView ToView(ReconciliationRowData row, string currency) =>
        new(
            row.ControlKind,
            row.ControlAccountCode,
            row.PartnerId,
            Format.Money(row.ControlBalance, currency),
            Format.Money(row.SubledgerBalance, currency),
            Format.Money(row.Difference, currency),
            row.Status,
            row.Code,
            row.OpenReceiptValue is { } receipt ? Format.Money(receipt, currency) : null,
            row.InvoiceClearing is { } clearing ? Format.Money(clearing, currency) : null);

    private static Account? FindControl(IReadOnlyList<Account> accounts, string kind) =>
        accounts.FirstOrDefault(x => string.Equals(x.ControlKind?.Trim(), kind, StringComparison.OrdinalIgnoreCase));

    private async Task<ReconciliationRowData> BuildSingleRowAsync(
        Guid tenantId,
        Guid legalEntityId,
        string kind,
        Account? account,
        decimal subledgerBalance,
        DateOnly asOfDate,
        CancellationToken cancellationToken)
    {
        var roundedSubledger = Amounts.RoundMoney(subledgerBalance);

        if (account is null)
        {
            return new ReconciliationRowData(
                kind,
                null,
                null,
                0m,
                roundedSubledger,
                Amounts.RoundMoney(-roundedSubledger),
                "control_account_missing",
                RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_MISSING);
        }

        var controlBalance = await ControlBalanceAsync(tenantId, legalEntityId, account, asOfDate, cancellationToken);
        var difference = Amounts.RoundMoney(controlBalance - roundedSubledger);
        var mismatch = Math.Abs(difference) > Tolerance;

        return new ReconciliationRowData(
            kind,
            account.Code,
            null,
            controlBalance,
            roundedSubledger,
            difference,
            mismatch ? "mismatch" : "reconciled",
            mismatch ? RejectionCodes.ACCOUNTING_CONTROL_MISMATCH : null);
    }

    private static List<ReconciliationRowData> BuildPartnerRows(
        string kind,
        Account account,
        IReadOnlyDictionary<Guid, decimal> controlByPartner,
        decimal unattributedControl,
        IReadOnlyDictionary<Guid, decimal> subledger)
    {
        var partnerIds = controlByPartner.Keys
            .Concat(subledger.Keys)
            .Distinct()
            .Where(partnerId => controlByPartner.GetValueOrDefault(partnerId) != 0m
                || subledger.GetValueOrDefault(partnerId) != 0m)
            .OrderBy(partnerId => partnerId)
            .ToList();

        var rows = new List<ReconciliationRowData>(partnerIds.Count + 1);

        foreach (var partnerId in partnerIds)
        {
            var control = Amounts.RoundMoney(controlByPartner.GetValueOrDefault(partnerId));
            var sub = Amounts.RoundMoney(subledger.GetValueOrDefault(partnerId));
            var difference = Amounts.RoundMoney(control - sub);
            var mismatch = Math.Abs(difference) > Tolerance;

            rows.Add(new ReconciliationRowData(
                kind,
                account.Code,
                partnerId,
                control,
                sub,
                difference,
                mismatch ? "mismatch" : "reconciled",
                mismatch ? RejectionCodes.ACCOUNTING_CONTROL_MISMATCH : null));
        }

        var residual = Amounts.RoundMoney(unattributedControl);

        if (residual != 0m)
        {
            var mismatch = Math.Abs(residual) > Tolerance;

            rows.Add(new ReconciliationRowData(
                kind,
                account.Code,
                null,
                residual,
                0m,
                residual,
                mismatch ? "mismatch" : "reconciled",
                mismatch ? RejectionCodes.ACCOUNTING_CONTROL_MISMATCH : null));
        }

        if (rows.Count == 0)
        {
            rows.Add(new ReconciliationRowData(kind, account.Code, null, 0m, 0m, 0m, "reconciled", null));
        }

        return rows;
    }

    private async Task<GrIrReconciliation> GrIrReconcileAsync(
        Guid tenantId,
        Guid legalEntityId,
        Account? account,
        DateOnly asOfDate,
        CancellationToken cancellationToken)
    {
        if (account is null)
        {
            var missing = new ReconciliationRowData(
                ControlRoles.GrIr,
                null,
                null,
                0m,
                0m,
                0m,
                "control_account_missing",
                RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_MISSING,
                0m,
                0m);

            return new GrIrReconciliation(0m, 0m, 0m, missing);
        }

        var rows = await (
                from line in database.JournalLines.AsNoTracking()
                join entry in database.JournalEntries.AsNoTracking() on line.JournalEntryId equals entry.Id
                where line.TenantId == tenantId
                    && line.AccountId == account.Id
                    && entry.TenantId == tenantId
                    && entry.LegalEntityId == legalEntityId
                    && entry.Status == JournalStatuses.Posted
                    && entry.EntryDate <= asOfDate
                select new
                {
                    line.Debit,
                    line.Credit,
                    entry.SourceType,
                    entry.EventType,
                })
            .ToListAsync(cancellationToken);

        var receiptValue = 0m;
        var invoiceClearing = 0m;
        var returnClearing = 0m;
        var control = 0m;

        foreach (var row in rows)
        {
            control += Signed(row.Debit, row.Credit, account.NormalBalance);

            if (string.Equals(row.EventType, "inventory.goods_receipt", StringComparison.Ordinal))
            {
                receiptValue += row.Credit - row.Debit;
            }
            else if (row.SourceType is SubledgerDocuments.SupplierInvoice
                or SubledgerDocuments.SupplierCreditNote
                or SubledgerDocuments.SupplierDebitNote)
            {
                invoiceClearing += row.Debit - row.Credit;
            }
            else if (string.Equals(row.SourceType, SubledgerDocuments.PurchaseReturn, StringComparison.Ordinal))
            {
                returnClearing += row.Debit - row.Credit;
            }
        }

        receiptValue = Amounts.RoundMoney(receiptValue);
        invoiceClearing = Amounts.RoundMoney(invoiceClearing);
        returnClearing = Amounts.RoundMoney(returnClearing);
        var controlBalance = Amounts.RoundMoney(control);
        var subledgerBalance = Amounts.RoundMoney(receiptValue - invoiceClearing - returnClearing);
        var difference = Amounts.RoundMoney(controlBalance - subledgerBalance);
        var mismatch = Math.Abs(difference) > Tolerance;
        var data = new ReconciliationRowData(
            ControlRoles.GrIr,
            account.Code,
            null,
            controlBalance,
            subledgerBalance,
            difference,
            mismatch ? "mismatch" : "reconciled",
            mismatch ? RejectionCodes.ACCOUNTING_CONTROL_MISMATCH : null,
            receiptValue,
            invoiceClearing);

        return new GrIrReconciliation(receiptValue, invoiceClearing, returnClearing, data);
    }

    private async Task<decimal> ControlBalanceAsync(
        Guid tenantId,
        Guid legalEntityId,
        Account account,
        DateOnly asOfDate,
        CancellationToken cancellationToken)
    {
        var lines = await LoadControlLinesAsync(tenantId, legalEntityId, account, asOfDate, cancellationToken);
        var total = lines.Sum(line => Signed(line.Debit, line.Credit, account.NormalBalance));
        return Amounts.RoundMoney(total);
    }

    private async Task<List<ControlLineData>> LoadControlLinesAsync(
        Guid tenantId,
        Guid legalEntityId,
        Account account,
        DateOnly asOfDate,
        CancellationToken cancellationToken)
    {
        var rows = await (
                from line in database.JournalLines.AsNoTracking()
                join entry in database.JournalEntries.AsNoTracking() on line.JournalEntryId equals entry.Id
                where line.TenantId == tenantId
                    && line.AccountId == account.Id
                    && entry.TenantId == tenantId
                    && entry.LegalEntityId == legalEntityId
                    && entry.Status == JournalStatuses.Posted
                    && entry.EntryDate <= asOfDate
                select new
                {
                    line.Debit,
                    line.Credit,
                    entry.SourceType,
                    entry.SourceId,
                    line.Dimensions,
                })
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new ControlLineData(
                row.Debit,
                row.Credit,
                row.SourceType,
                row.SourceId,
                row.Dimensions))
            .ToList();
    }

    private async Task<Dictionary<(string Type, Guid Id), Guid>> LoadPartnerMapAsync(
        Guid tenantId,
        Guid legalEntityId,
        IReadOnlyList<ControlLineData> lines,
        CancellationToken cancellationToken)
    {
        var map = new Dictionary<(string Type, Guid Id), Guid>();

        foreach (var group in lines.GroupBy(x => x.SourceType, StringComparer.Ordinal))
        {
            var ids = group.Select(x => x.SourceId).Distinct().ToList();

            switch (group.Key)
            {
                case SubledgerDocuments.SupplierInvoice:
                    await AddMapAsync(
                        database.SupplierInvoices.AsNoTracking()
                            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && ids.Contains(x.Id))
                            .Select(x => new Pair(x.Id, x.SupplierId)),
                        group.Key,
                        map,
                        cancellationToken);
                    break;
                case SubledgerDocuments.SupplierPayment:
                    await AddMapAsync(
                        database.SupplierPayments.AsNoTracking()
                            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && ids.Contains(x.Id))
                            .Select(x => new Pair(x.Id, x.SupplierId)),
                        group.Key,
                        map,
                        cancellationToken);
                    break;
                case SubledgerDocuments.SupplierCreditNote:
                case SubledgerDocuments.SupplierDebitNote:
                    await AddMapAsync(
                        database.SupplierNotes.AsNoTracking()
                            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && ids.Contains(x.Id))
                            .Select(x => new Pair(x.Id, x.SupplierId)),
                        group.Key,
                        map,
                        cancellationToken);
                    break;
                case SubledgerDocuments.CustomerInvoice:
                    await AddMapAsync(
                        database.CustomerInvoices.AsNoTracking()
                            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && ids.Contains(x.Id))
                            .Select(x => new Pair(x.Id, x.CustomerId)),
                        group.Key,
                        map,
                        cancellationToken);
                    break;
                case SubledgerDocuments.CustomerCreditNote:
                    await AddMapAsync(
                        database.CustomerCreditNotes.AsNoTracking()
                            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && ids.Contains(x.Id))
                            .Select(x => new Pair(x.Id, x.CustomerId)),
                        group.Key,
                        map,
                        cancellationToken);
                    break;
                case SubledgerDocuments.CustomerReceipt:
                    await AddMapAsync(
                        database.CustomerReceipts.AsNoTracking()
                            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && ids.Contains(x.Id))
                            .Select(x => new Pair(x.Id, x.CustomerId)),
                        group.Key,
                        map,
                        cancellationToken);
                    break;
            }
        }

        return map;
    }

    private static async Task AddMapAsync(
        IQueryable<Pair> query,
        string sourceType,
        Dictionary<(string Type, Guid Id), Guid> map,
        CancellationToken cancellationToken)
    {
        var rows = await query.ToListAsync(cancellationToken);

        foreach (var row in rows)
        {
            map[(sourceType, row.Id)] = row.PartnerId;
        }
    }

    private async Task<Dictionary<Guid, decimal>> ApSubledgerAsync(
        Guid tenantId,
        Guid legalEntityId,
        DateOnly asOfDate,
        CancellationToken cancellationToken)
    {
        var invoices = await database.SupplierInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status != SubledgerStatuses.Draft
                && x.InvoiceDate <= asOfDate)
            .GroupBy(x => x.SupplierId)
            .Select(group => new { PartnerId = group.Key, Amount = group.Sum(x => x.GrossAmount) })
            .ToListAsync(cancellationToken);

        var payments = await database.SupplierPayments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == SubledgerStatuses.Posted
                && x.PaymentDate <= asOfDate)
            .GroupBy(x => x.SupplierId)
            .Select(group => new { PartnerId = group.Key, Amount = group.Sum(x => x.Amount) })
            .ToListAsync(cancellationToken);

        var notes = await database.SupplierNotes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == SubledgerStatuses.Posted
                && x.NoteDate <= asOfDate)
            .GroupBy(x => new { x.SupplierId, x.Kind })
            .Select(group => new { group.Key.SupplierId, group.Key.Kind, Amount = group.Sum(x => x.GrossAmount) })
            .ToListAsync(cancellationToken);
        var returns = await ApPurchaseReturnDebitsAsync(tenantId, legalEntityId, asOfDate, cancellationToken);
        var balances = new Dictionary<Guid, decimal>();

        foreach (var row in invoices)
        {
            balances[row.PartnerId] = balances.GetValueOrDefault(row.PartnerId) + row.Amount;
        }

        foreach (var row in payments)
        {
            balances[row.PartnerId] = balances.GetValueOrDefault(row.PartnerId) - row.Amount;
        }

        foreach (var row in notes)
        {
            var delta = row.Kind == SupplierNoteKinds.Credit ? -row.Amount : row.Amount;
            balances[row.SupplierId] = balances.GetValueOrDefault(row.SupplierId) + delta;
        }

        foreach (var (partnerId, amount) in returns)
        {
            balances[partnerId] = balances.GetValueOrDefault(partnerId) - amount;
        }

        return balances;
    }

    private async Task<Dictionary<Guid, decimal>> ArSubledgerAsync(
        Guid tenantId,
        Guid legalEntityId,
        DateOnly asOfDate,
        CancellationToken cancellationToken)
    {
        var invoices = await database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status != SubledgerStatuses.Draft
                && x.InvoiceDate <= asOfDate)
            .GroupBy(x => x.CustomerId)
            .Select(group => new { PartnerId = group.Key, Amount = group.Sum(x => x.GrossAmount) })
            .ToListAsync(cancellationToken);

        var creditNotes = await database.CustomerCreditNotes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == SubledgerStatuses.Posted
                && x.CreditDate <= asOfDate)
            .GroupBy(x => x.CustomerId)
            .Select(group => new { PartnerId = group.Key, Amount = group.Sum(x => x.GrossAmount) })
            .ToListAsync(cancellationToken);

        var receipts = await database.CustomerReceipts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == SubledgerStatuses.Posted
                && x.ValueDate <= asOfDate)
            .GroupBy(x => x.CustomerId)
            .Select(group => new { PartnerId = group.Key, Amount = group.Sum(x => x.Amount) })
            .ToListAsync(cancellationToken);

        var balances = new Dictionary<Guid, decimal>();

        foreach (var row in invoices)
        {
            balances[row.PartnerId] = balances.GetValueOrDefault(row.PartnerId) + row.Amount;
        }

        foreach (var row in creditNotes)
        {
            balances[row.PartnerId] = balances.GetValueOrDefault(row.PartnerId) - row.Amount;
        }

        foreach (var row in receipts)
        {
            balances[row.PartnerId] = balances.GetValueOrDefault(row.PartnerId) - row.Amount;
        }

        return balances;
    }

    private async Task<Dictionary<Guid, decimal>> ApPurchaseReturnDebitsAsync(
        Guid tenantId,
        Guid legalEntityId,
        DateOnly asOfDate,
        CancellationToken cancellationToken)
    {
        var apAccountIds = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.ControlKind == ControlRoles.Ap)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);

        if (apAccountIds.Count == 0)
        {
            return new Dictionary<Guid, decimal>();
        }

        var rows = await (
                from line in database.JournalLines.AsNoTracking()
                join entry in database.JournalEntries.AsNoTracking() on line.JournalEntryId equals entry.Id
                where line.TenantId == tenantId
                    && entry.TenantId == tenantId
                    && entry.LegalEntityId == legalEntityId
                    && entry.Status == JournalStatuses.Posted
                    && entry.SourceType == SubledgerDocuments.PurchaseReturn
                    && entry.EntryDate <= asOfDate
                    && apAccountIds.Contains(line.AccountId)
                select new { line.Debit, line.Credit, line.Dimensions })
            .ToListAsync(cancellationToken);

        var balances = new Dictionary<Guid, decimal>();

        foreach (var row in rows)
        {
            if (PartnerFromDimensions(row.Dimensions) is not { } partnerId)
            {
                continue;
            }

            balances[partnerId] = balances.GetValueOrDefault(partnerId) + row.Debit - row.Credit;
        }

        return balances;
    }

    private static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) PeriodRange(string timeZone, FiscalPeriod period)
    {
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var found) ? found : TimeZoneInfo.Utc;
        var localStart = new DateTime(period.Year, period.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var localEnd = localStart.AddMonths(1);
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(localStart, zone);
        var endUtc = TimeZoneInfo.ConvertTimeToUtc(localEnd, zone);

        return (new DateTimeOffset(startUtc), new DateTimeOffset(endUtc));
    }

    private static decimal Signed(decimal debit, decimal credit, string normalBalance) =>
        string.Equals(normalBalance, NormalBalances.Credit, StringComparison.Ordinal)
            ? credit - debit
            : debit - credit;

    private static Guid? PartnerFromDimensions(string? json)
    {
        var dimensions = AccountingJson.DeserializeDimensions(json);

        return dimensions.TryGetValue(JournalDimensions.PartnerId, out var raw)
            && Guid.TryParse(raw, out var partnerId)
            && partnerId != Guid.Empty
            ? partnerId
            : null;
    }

    private sealed record ControlLineData(
        decimal Debit,
        decimal Credit,
        string SourceType,
        Guid SourceId,
        string? Dimensions);

    private sealed record Pair(Guid Id, Guid PartnerId);
}
