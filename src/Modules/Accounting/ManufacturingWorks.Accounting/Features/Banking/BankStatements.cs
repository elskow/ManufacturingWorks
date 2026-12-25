using ManufacturingWorks.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record BankStatementLineRequest(
    DateOnly ValueDate,
    MoneyPayload? Amount,
    string? Direction,
    string? Reference);

internal sealed record BankStatementCreateRequest(
    Guid LegalEntityId,
    string? BankAccountCode,
    string? Currency,
    MoneyPayload? OpeningBalance,
    MoneyPayload? ClosingBalance,
    List<BankStatementLineRequest>? Lines);

internal sealed record BankStatementMatchItem(Guid LineId, string? DocumentType, Guid DocumentId);

internal sealed record BankStatementMatchRequest(List<BankStatementMatchItem>? Matches);

internal sealed record BankStatementLineView(
    Guid Id,
    DateOnly ValueDate,
    string Direction,
    MoneyView Amount,
    string? Reference,
    string MatchStatus,
    string? MatchedDocumentType,
    Guid? MatchedDocumentId);

internal sealed record BankStatementView(
    Guid Id,
    Guid LegalEntityId,
    string BankAccountCode,
    string Currency,
    MoneyView OpeningBalance,
    MoneyView ClosingBalance,
    string Status,
    MoneyView MatchedTotal,
    int UnmatchedLineCount,
    IReadOnlyList<BankStatementLineView> UnmatchedLines,
    MoneyView Difference,
    DateTimeOffset? ClosedAt,
    int Version,
    IReadOnlyList<BankStatementLineView> Lines);

internal static partial class BankStatementsEndpoints
{

    private static async Task ApplyExplicitMatchesAsync(
        AccountingDbContext database,
        Guid tenantId,
        BankStatement statement,
        List<BankStatementLine> lines,
        IReadOnlyList<BankStatementMatchItem> matches,
        HashSet<(string Type, Guid Id)> taken,
        CancellationToken cancellationToken)
    {
        var byLine = lines.ToDictionary(x => x.Id);

        foreach (var match in matches)
        {
            if (!byLine.TryGetValue(match.LineId, out var line))
                throw new Rejection(RejectionCodes.ACCOUNTING_BANK_MATCH_INVALID, "A match references a line outside the bank statement.", "lineId", match.LineId.ToString());

            var documentType = (match.DocumentType ?? "").Trim().ToLowerInvariant();

            if (documentType is not MatchedDocumentTypes.SupplierPayment and not MatchedDocumentTypes.CustomerReceipt
                || match.DocumentId == Guid.Empty)
                throw new Rejection(RejectionCodes.ACCOUNTING_BANK_MATCH_INVALID, "A match references an unsupported document type or an empty document.", "documentType", documentType);

            if (line.MatchedDocumentId is not null)
            {
                if (line.MatchedDocumentType == documentType && line.MatchedDocumentId == match.DocumentId)
                {
                    line.Reconciled = true;
                    continue;
                }

                throw new Rejection(RejectionCodes.ACCOUNTING_BANK_ALREADY_MATCHED, "The bank statement line is already matched to another document.", "lineId", line.Id.ToString());
            }

            if (!taken.Add((documentType, match.DocumentId))
                || await DocumentMatchedAsync(database, tenantId, documentType, match.DocumentId, line.Id, cancellationToken))
                throw new Rejection(RejectionCodes.ACCOUNTING_BANK_ALREADY_MATCHED, "The document is already matched to a statement line.", "documentId", match.DocumentId.ToString());

            await ValidateDocumentAsync(
                database,
                tenantId,
                statement,
                line,
                documentType,
                match.DocumentId,
                cancellationToken);

            line.MatchedDocumentType = documentType;
            line.MatchedDocumentId = match.DocumentId;
            line.Reconciled = true;
        }
    }

    private static async Task ApplyAutoMatchesAsync(
        AccountingDbContext database,
        Guid tenantId,
        BankStatement statement,
        List<BankStatementLine> lines,
        HashSet<(string Type, Guid Id)> taken,
        CancellationToken cancellationToken)
    {
        var unmatchedLines = lines.Where(x => x.MatchedDocumentId is null).ToList();

        if (unmatchedLines.Count == 0)
        {
            return;
        }

        var inAmounts = unmatchedLines.Where(x => BankDirections.IsIn(x.Direction)).Select(x => x.Amount).Distinct().ToList();
        var outAmounts = unmatchedLines.Where(x => !BankDirections.IsIn(x.Direction)).Select(x => x.Amount).Distinct().ToList();

        var receiptsByAmount = inAmounts.Count == 0
            ? new Dictionary<decimal, List<Guid>>()
            : (await database.CustomerReceipts.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.LegalEntityId == statement.LegalEntityId
                    && x.BankAccountCode == statement.BankAccountCode && x.Currency == statement.Currency
                    && x.Status == SubledgerStatuses.Posted && inAmounts.Contains(x.Amount))
                .OrderBy(x => x.ValueDate).ThenBy(x => x.Id).Select(x => new { x.Amount, x.Id })
                .ToListAsync(cancellationToken))
                .GroupBy(x => x.Amount)
                .ToDictionary(group => group.Key, group => group.Select(x => x.Id).ToList());

        var paymentsByAmount = outAmounts.Count == 0
            ? new Dictionary<decimal, List<Guid>>()
            : (await database.SupplierPayments.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.LegalEntityId == statement.LegalEntityId
                    && x.BankAccountCode == statement.BankAccountCode && x.Currency == statement.Currency
                    && x.Status == SubledgerStatuses.Posted && outAmounts.Contains(x.Amount))
                .OrderBy(x => x.PaymentDate).ThenBy(x => x.Id).Select(x => new { x.Amount, x.Id })
                .ToListAsync(cancellationToken))
                .GroupBy(x => x.Amount)
                .ToDictionary(group => group.Key, group => group.Select(x => x.Id).ToList());

        var candidateIds = receiptsByAmount.Values.SelectMany(x => x)
            .Concat(paymentsByAmount.Values.SelectMany(x => x)).Distinct().ToList();

        if (candidateIds.Count == 0)
        {
            return;
        }

        var existingMatches = await database.BankStatementLines.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.MatchedDocumentType != null
                && x.MatchedDocumentId != null && candidateIds.Contains(x.MatchedDocumentId.Value))
            .Select(x => new { x.MatchedDocumentType, x.MatchedDocumentId })
            .ToListAsync(cancellationToken);

        foreach (var match in existingMatches)
        {
            taken.Add((match.MatchedDocumentType!, match.MatchedDocumentId!.Value));
        }

        foreach (var line in unmatchedLines)
        {
            var incoming = BankDirections.IsIn(line.Direction);
            MatchLine(
                line,
                incoming ? MatchedDocumentTypes.CustomerReceipt : MatchedDocumentTypes.SupplierPayment,
                incoming ? receiptsByAmount : paymentsByAmount,
                taken);
        }
    }

    private static void MatchLine(
        BankStatementLine line, string documentType,
        IReadOnlyDictionary<decimal, List<Guid>> candidatesByAmount, HashSet<(string Type, Guid Id)> taken)
    {
        if (!candidatesByAmount.TryGetValue(line.Amount, out var candidates))
        {
            return;
        }

        foreach (var documentId in candidates)
        {
            if (taken.Add((documentType, documentId)))
            {
                line.MatchedDocumentType = documentType;
                line.MatchedDocumentId = documentId;
                line.Reconciled = true;
                return;
            }
        }
    }

    private static async Task<bool> DocumentMatchedAsync(
        AccountingDbContext database,
        Guid tenantId,
        string documentType,
        Guid documentId,
        Guid exceptLineId,
        CancellationToken cancellationToken) =>
        await database.BankStatementLines
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.MatchedDocumentType == documentType
                    && x.MatchedDocumentId == documentId
                    && x.Id != exceptLineId,
                cancellationToken);

    private static async Task ValidateDocumentAsync(
        AccountingDbContext database, Guid tenantId, BankStatement statement,
        BankStatementLine line, string documentType, Guid documentId, CancellationToken cancellationToken)
    {
        if (documentType == MatchedDocumentTypes.SupplierPayment)
        {
            if (BankDirections.IsIn(line.Direction))
                throw new Rejection(RejectionCodes.ACCOUNTING_BANK_MATCH_INVALID, "A supplier payment matches money leaving the bank.");

            var payment = await database.SupplierPayments.AsNoTracking()
                .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == documentId, cancellationToken);

            if (payment is null || payment.Status != SubledgerStatuses.Posted
                || payment.LegalEntityId != statement.LegalEntityId || payment.BankAccountCode != statement.BankAccountCode
                || payment.Currency != statement.Currency || payment.Amount != line.Amount)
                throw new Rejection(RejectionCodes.ACCOUNTING_BANK_MATCH_INVALID, "The supplier payment does not match the line amount, direction, bank account, or currency.", "documentId", documentId.ToString());

            return;
        }

        if (!BankDirections.IsIn(line.Direction))
            throw new Rejection(RejectionCodes.ACCOUNTING_BANK_MATCH_INVALID, "A customer receipt matches money entering the bank.");

        var receipt = await database.CustomerReceipts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == documentId, cancellationToken);

        if (receipt is null || receipt.Status != SubledgerStatuses.Posted
            || receipt.LegalEntityId != statement.LegalEntityId || receipt.BankAccountCode != statement.BankAccountCode
            || receipt.Currency != statement.Currency || receipt.Amount != line.Amount)
            throw new Rejection(RejectionCodes.ACCOUNTING_BANK_MATCH_INVALID, "The customer receipt does not match the line amount, direction, bank account, or currency.", "documentId", documentId.ToString());
    }

    private static decimal SignedAmount(string direction, decimal amount) =>
        BankDirections.IsIn(direction) ? amount : -amount;

    private static async Task<Dictionary<Guid, List<BankStatementLine>>> LinesAsync(
        AccountingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> statementIds,
        CancellationToken cancellationToken)
    {
        if (statementIds.Count == 0)
        {
            return [];
        }

        var lines = await database.BankStatementLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && statementIds.Contains(x.BankStatementId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        return lines
            .GroupBy(x => x.BankStatementId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    private static Task<List<BankStatementLine>> StatementLinesAsync(
        AccountingDbContext database, Guid tenantId, Guid bankStatementId, CancellationToken cancellationToken) =>
        database.BankStatementLines
            .Where(x => x.TenantId == tenantId && x.BankStatementId == bankStatementId)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

    private static void AddMatchedOutbox(
        AccountingDbContext database, Guid tenantId, BankStatement statement,
        IReadOnlyList<BankStatementLine> lines, decimal matchedTotal, decimal difference,
        DateTimeOffset now, string correlationId) =>
        Subledger.Publish(
            database,
            tenantId,
            "BankStatementMatched",
            eventId => new
            {
                eventId,
                tenantId,
                legalEntityId = statement.LegalEntityId,
                bankStatementId = statement.Id,
                matchedLineCount = lines.Count(x => x.MatchedDocumentId is not null),
                unmatchedLineCount = lines.Count(x => x.MatchedDocumentId is null),
                matchedTotal,
                difference,
                occurredAt = now
            },
            now,
            correlationId);

    private static void AddClosedOutbox(
        AccountingDbContext database, Guid tenantId, BankStatement statement,
        decimal matchedTotal, decimal difference, int unmatchedLineCount,
        Guid closedByUserId, DateTimeOffset now, string correlationId) =>
        Subledger.Publish(
            database,
            tenantId,
            "BankStatementClosed",
            eventId => new
            {
                eventId,
                tenantId,
                legalEntityId = statement.LegalEntityId,
                bankStatementId = statement.Id,
                statement.BankAccountCode,
                matchedTotal,
                difference,
                unmatchedLineCount,
                closedBy = closedByUserId,
                closedAt = now,
                occurredAt = now
            },
            now,
            correlationId);

    private static BankStatementView View(
        BankStatement statement,
        IReadOnlyList<BankStatementLine> lines)
    {
        var lineViews = lines.Select(line => new BankStatementLineView(
            line.Id, line.ValueDate, line.Direction, Format.Money(line.Amount, statement.Currency),
            line.Reference, line.MatchedDocumentId is not null && line.Reconciled ? "matched" : "unmatched",
            line.MatchedDocumentType, line.MatchedDocumentId)).ToList();
        var unmatched = lineViews.Where(line => string.Equals(line.MatchStatus, "unmatched", StringComparison.Ordinal)).ToList();

        return new BankStatementView(
            statement.Id, statement.LegalEntityId, statement.BankAccountCode, statement.Currency,
            Format.Money(statement.OpeningBalance, statement.Currency), Format.Money(statement.ClosingBalance, statement.Currency),
            statement.Status, Format.Money(statement.MatchedTotal, statement.Currency), unmatched.Count, unmatched,
            Format.Money(statement.Difference, statement.Currency), statement.ClosedAt, statement.Version, lineViews);
    }
}
