using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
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
    MoneyView Difference,
    DateTimeOffset? ClosedAt,
    int Version,
    IReadOnlyList<BankStatementLineView> Lines);

internal static class BankStatementsEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        BankStatementCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.SubledgerManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        AccountingFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(body.Currency, "currency");
        AccountingFormat.EnsureBaseCurrency(currency, entity.BaseCurrency);

        var bankAccountCode = Subledger.RequiredText(body.BankAccountCode, "bankAccountCode", 32);
        var openingBalance = AccountingFormat.ParseSignedAmount(body.OpeningBalance, "openingBalance");
        var closingBalance = AccountingFormat.ParseSignedAmount(body.ClosingBalance, "closingBalance");

        Subledger.EnsureAmountCurrency(body.OpeningBalance, currency, "openingBalance");
        Subledger.EnsureAmountCurrency(body.ClosingBalance, currency, "closingBalance");

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A bank statement requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var statementId = Guid.NewGuid();
        var lines = new List<BankStatementLine>(body.Lines.Count);

        for (var index = 0; index < body.Lines.Count; index++)
        {
            var line = body.Lines[index] ?? throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A bank statement line may not be null.",
                new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });

            Subledger.EnsureDate(line.ValueDate, $"lines[{index}].valueDate");

            var direction = (line.Direction ?? "").Trim().ToLowerInvariant();

            if (!BankDirections.All.Contains(direction))
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A bank statement line direction must be in or out.",
                    new Dictionary<string, string> { [$"lines[{index}].direction"] = "in or out." });
            }

            var amount = AccountingFormat.ParseAmount(line.Amount, $"lines[{index}].amount");
            Subledger.EnsureAmountCurrency(line.Amount, currency, $"lines[{index}].amount");

            if (amount <= 0m)
            {
                throw new Rejection(
                    "ACCOUNTING_AMOUNT_SIGN_INVALID",
                    "A bank statement line requires a positive amount.",
                    new Dictionary<string, string> { [$"lines[{index}].amount"] = "Greater than zero." });
            }

            var reference = string.IsNullOrWhiteSpace(line.Reference) ? null : line.Reference.Trim();

            if (reference is { Length: > 140 })
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A bank statement line reference may not exceed 140 characters.",
                    new Dictionary<string, string> { [$"lines[{index}].reference"] = "At most 140 characters." });
            }

            lines.Add(new BankStatementLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BankStatementId = statementId,
                LineNo = index + 1,
                ValueDate = line.ValueDate,
                Direction = direction,
                Amount = amount,
                Reference = reference,
                Reconciled = false,
            });
        }

        var statement = new BankStatement
        {
            Id = statementId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            BankAccountCode = bankAccountCode,
            Currency = currency,
            OpeningBalance = openingBalance,
            ClosingBalance = closingBalance,
            Status = SubledgerStatuses.Open,
            MatchedTotal = 0m,
            Difference = AccountingFormat.RoundMoney(closingBalance - openingBalance),
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        database.BankStatements.Add(statement);
        database.BankStatementLines.AddRange(lines);

        await database.SaveChangesAsync(cancellationToken);

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.bank_statement.import",
                "BankStatement",
                statement.Id,
                statement.LegalEntityId,
                null,
                new
                {
                    statement.BankAccountCode,
                    statement.Currency,
                    statement.OpeningBalance,
                    statement.ClosingBalance,
                    statement.Difference,
                    lineCount = lines.Count,
                }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{statement.Version}\"";
        return Results.Created(
            $"/api/v1/bank-statements/{statement.Id}",
            View(statement, lines));
    }

    internal static async Task<IResult> List(
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = AccountingRequest.Limit(request);
        var cursor = AccountingRequest.JournalCursorValue(request);

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var query = database.BankStatements
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (!SubledgerStatuses.BankStatement.Contains(normalized))
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "status is not a bank statement status.",
                    new Dictionary<string, string> { ["status"] = "open or closed." });
            }

            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x =>
                x.CreatedAt > after.CreatedAt
                || (x.CreatedAt == after.CreatedAt && x.Id > after.Id));
        }

        var (rows, hasMore) = await AccountingPaging.PageAsync(
            query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0
                ? AccountingRequest.EncodeJournalCursor(rows[^1].CreatedAt, rows[^1].Id)
                : null,
            hasMore);

        var lines = await LinesAsync(database, tenantId, rows.Select(x => x.Id).ToList(), cancellationToken);
        var views = rows
            .Select(statement => View(statement, lines.GetValueOrDefault(statement.Id) ?? []))
            .ToList();

        return Results.Ok(new PageView<BankStatementView>(views, page));
    }

    internal static async Task<IResult> Match(
        Guid bankStatementId,
        AccountingDbContext database,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        BankStatementMatchRequest? body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.SubledgerManage);
        var tenantId = session.RequiredTenantId;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var statement = await Subledger.LockBankStatementAsync(database, tenantId, bankStatementId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No bank statement matches the identifier.");

        if (statement.Status == SubledgerStatuses.Closed)
        {
            throw new Rejection(
                "ACCOUNTING_BANK_STATEMENT_CLOSED",
                "A closed bank statement cannot be matched again.",
                new Dictionary<string, string> { ["status"] = statement.Status });
        }

        AccountingRequest.RequireVersion(request, statement.Version);

        var lines = await database.BankStatementLines
            .Where(x => x.TenantId == tenantId && x.BankStatementId == statement.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        if (lines.Count == 0)
        {
            throw new Rejection("ACCOUNTING_BANK_STATEMENT_OPEN_LINES", "The bank statement carries no lines.");
        }

        var taken = new HashSet<(string Type, Guid Id)>();

        if (body?.Matches is { Count: > 0 } matches)
        {
            await ApplyExplicitMatchesAsync(
                database,
                tenantId,
                statement,
                lines,
                matches,
                taken,
                cancellationToken);
        }
        else
        {
            await ApplyAutoMatchesAsync(
                database,
                tenantId,
                statement,
                lines,
                taken,
                cancellationToken);
        }

        var matchedTotal = AccountingFormat.RoundMoney(lines
            .Where(x => x.MatchedDocumentId is not null)
            .Sum(x => SignedAmount(x.Direction, x.Amount)));

        var difference = AccountingFormat.RoundMoney(
            statement.ClosingBalance - (statement.OpeningBalance + matchedTotal));

        var updated = statement with
        {
            MatchedTotal = matchedTotal,
            Difference = difference,
            Version = statement.Version + 1,
        };

        database.Entry(statement).CurrentValues.SetValues(updated);

        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "BankStatementMatched",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = statement.LegalEntityId,
                    bankStatementId = statement.Id,
                    matchedLineCount = lines.Count(x => x.MatchedDocumentId is not null),
                    unmatchedLineCount = lines.Count(x => x.MatchedDocumentId is null),
                    matchedTotal,
                    difference,
                    occurredAt = now,
                },
                now,
                httpContext.TraceIdentifier));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.bank_statement.match",
                "BankStatement",
                statement.Id,
                statement.LegalEntityId,
                new { matchedTotal = statement.MatchedTotal, statement.Difference },
                new
                {
                    matchedTotal,
                    difference,
                    matchedLineCount = lines.Count(x => x.MatchedDocumentId is not null),
                }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{updated.Version}\"";
        return Results.Ok(View(updated, lines));
    }

    internal static async Task<IResult> Close(
        Guid bankStatementId,
        AccountingDbContext database,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.SubledgerManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var statement = await Subledger.LockBankStatementAsync(database, tenantId, bankStatementId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No bank statement matches the identifier.");

        var lines = await database.BankStatementLines
            .Where(x => x.TenantId == tenantId && x.BankStatementId == statement.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        if (statement.Status == SubledgerStatuses.Closed)
        {
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(View(statement, lines));
        }

        AccountingRequest.RequireVersion(request, statement.Version);

        if (lines.Count == 0 || lines.Any(x => x.MatchedDocumentId is null || !x.Reconciled))
        {
            throw new Rejection(
                "ACCOUNTING_BANK_STATEMENT_OPEN_LINES",
                "Every bank statement line must be matched before the statement closes.",
                new Dictionary<string, string>
                {
                    ["unmatchedLineCount"] = lines.Count(x => x.MatchedDocumentId is null || !x.Reconciled)
                        .ToString(System.Globalization.CultureInfo.InvariantCulture),
                });
        }

        var matchedTotal = AccountingFormat.RoundMoney(lines.Sum(x => SignedAmount(x.Direction, x.Amount)));
        var difference = AccountingFormat.RoundMoney(
            statement.ClosingBalance - (statement.OpeningBalance + matchedTotal));

        if (difference != 0m)
        {
            throw new Rejection(
                "ACCOUNTING_RECONCILIATION_DIFFERENCE",
                "The statement closing balance differs from its opening balance plus matched movement.",
                new Dictionary<string, string>
                {
                    ["difference"] = difference.ToString("0.0000"),
                    ["matchedTotal"] = matchedTotal.ToString("0.0000"),
                });
        }

        var closed = statement with
        {
            Status = SubledgerStatuses.Closed,
            MatchedTotal = matchedTotal,
            Difference = difference,
            ClosedAt = now,
            ClosedByUserId = session.UserId,
            Version = statement.Version + 1,
        };

        database.Entry(statement).CurrentValues.SetValues(closed);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "BankStatementClosed",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = statement.LegalEntityId,
                    bankStatementId = statement.Id,
                    statement.BankAccountCode,
                    matchedTotal,
                    difference,
                    closedBy = session.UserId,
                    closedAt = now,
                    occurredAt = now,
                },
                now,
                httpContext.TraceIdentifier));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection("PLATFORM_CONCURRENCY_CONFLICT", "The bank statement changed while the request was processed.");
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.bank_statement.close",
                "BankStatement",
                statement.Id,
                statement.LegalEntityId,
                new { status = SubledgerStatuses.Open },
                new
                {
                    status = SubledgerStatuses.Closed,
                    matchedTotal,
                    difference,
                    closedBy = session.UserId,
                    closedAt = now,
                }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{closed.Version}\"";
        return Results.Ok(View(closed, lines));
    }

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
            {
                throw new Rejection(
                    "ACCOUNTING_BANK_MATCH_INVALID",
                    "A match references a line outside the bank statement.",
                    new Dictionary<string, string> { ["lineId"] = match.LineId.ToString() });
            }

            var documentType = (match.DocumentType ?? "").Trim().ToLowerInvariant();

            if (documentType is not MatchedDocumentTypes.SupplierPayment and not MatchedDocumentTypes.CustomerReceipt
                || match.DocumentId == Guid.Empty)
            {
                throw new Rejection(
                    "ACCOUNTING_BANK_MATCH_INVALID",
                    "A match references an unsupported document type or an empty document.",
                    new Dictionary<string, string> { ["documentType"] = documentType });
            }

            if (line.MatchedDocumentId is not null)
            {
                if (line.MatchedDocumentType == documentType && line.MatchedDocumentId == match.DocumentId)
                {
                    line.Reconciled = true;
                    continue;
                }

                throw new Rejection(
                    "ACCOUNTING_BANK_ALREADY_MATCHED",
                    "The bank statement line is already matched to another document.",
                    new Dictionary<string, string> { ["lineId"] = line.Id.ToString() });
            }

            if (!taken.Add((documentType, match.DocumentId))
                || await DocumentMatchedAsync(database, tenantId, documentType, match.DocumentId, line.Id, cancellationToken))
            {
                throw new Rejection(
                    "ACCOUNTING_BANK_ALREADY_MATCHED",
                    "The document is already matched to a statement line.",
                    new Dictionary<string, string> { ["documentId"] = match.DocumentId.ToString() });
            }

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
        foreach (var line in lines.Where(x => x.MatchedDocumentId is null))
        {
            if (BankDirections.IsIn(line.Direction))
            {
                var receipts = await database.CustomerReceipts
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId
                        && x.LegalEntityId == statement.LegalEntityId
                        && x.BankAccountCode == statement.BankAccountCode
                        && x.Currency == statement.Currency
                        && x.Amount == line.Amount
                        && x.Status == SubledgerStatuses.Posted
                        && !database.BankStatementLines.Any(b =>
                            b.TenantId == tenantId
                            && b.MatchedDocumentType == MatchedDocumentTypes.CustomerReceipt
                            && b.MatchedDocumentId == x.Id))
                    .OrderBy(x => x.ValueDate)
                    .ThenBy(x => x.Id)
                    .ToListAsync(cancellationToken);

                var receipt = receipts.FirstOrDefault(x =>
                    !taken.Contains((MatchedDocumentTypes.CustomerReceipt, x.Id)));

                if (receipt is not null)
                {
                    line.MatchedDocumentType = MatchedDocumentTypes.CustomerReceipt;
                    line.MatchedDocumentId = receipt.Id;
                    line.Reconciled = true;
                    taken.Add((MatchedDocumentTypes.CustomerReceipt, receipt.Id));
                }

                continue;
            }

            var payments = await database.SupplierPayments
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.LegalEntityId == statement.LegalEntityId
                    && x.BankAccountCode == statement.BankAccountCode
                    && x.Currency == statement.Currency
                    && x.Amount == line.Amount
                    && x.Status == SubledgerStatuses.Posted
                    && !database.BankStatementLines.Any(b =>
                        b.TenantId == tenantId
                        && b.MatchedDocumentType == MatchedDocumentTypes.SupplierPayment
                        && b.MatchedDocumentId == x.Id))
                .OrderBy(x => x.PaymentDate)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken);

            var payment = payments.FirstOrDefault(x =>
                !taken.Contains((MatchedDocumentTypes.SupplierPayment, x.Id)));

            if (payment is not null)
            {
                line.MatchedDocumentType = MatchedDocumentTypes.SupplierPayment;
                line.MatchedDocumentId = payment.Id;
                line.Reconciled = true;
                taken.Add((MatchedDocumentTypes.SupplierPayment, payment.Id));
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
        AccountingDbContext database,
        Guid tenantId,
        BankStatement statement,
        BankStatementLine line,
        string documentType,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        if (documentType == MatchedDocumentTypes.SupplierPayment)
        {
            if (BankDirections.IsIn(line.Direction))
            {
                throw new Rejection("ACCOUNTING_BANK_MATCH_INVALID", "A supplier payment matches money leaving the bank.");
            }

            var payment = await database.SupplierPayments
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == documentId,
                    cancellationToken);

            if (payment is null
                || payment.Status != SubledgerStatuses.Posted
                || payment.LegalEntityId != statement.LegalEntityId
                || payment.BankAccountCode != statement.BankAccountCode
                || payment.Currency != statement.Currency
                || payment.Amount != line.Amount)
            {
                throw new Rejection(
                    "ACCOUNTING_BANK_MATCH_INVALID",
                    "The supplier payment does not match the line amount, direction, bank account, or currency.",
                    new Dictionary<string, string> { ["documentId"] = documentId.ToString() });
            }

            return;
        }

        if (!BankDirections.IsIn(line.Direction))
        {
            throw new Rejection("ACCOUNTING_BANK_MATCH_INVALID", "A customer receipt matches money entering the bank.");
        }

        var receipt = await database.CustomerReceipts
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == documentId,
                cancellationToken);

        if (receipt is null
            || receipt.Status != SubledgerStatuses.Posted
            || receipt.LegalEntityId != statement.LegalEntityId
            || receipt.BankAccountCode != statement.BankAccountCode
            || receipt.Currency != statement.Currency
            || receipt.Amount != line.Amount)
        {
            throw new Rejection(
                "ACCOUNTING_BANK_MATCH_INVALID",
                "The customer receipt does not match the line amount, direction, bank account, or currency.",
                new Dictionary<string, string> { ["documentId"] = documentId.ToString() });
        }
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

        var identifiers = statementIds.ToList();
        var lines = await database.BankStatementLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.BankStatementId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        return lines
            .GroupBy(x => x.BankStatementId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    private static BankStatementView View(
        BankStatement statement,
        IReadOnlyList<BankStatementLine> lines) => new(
        statement.Id,
        statement.LegalEntityId,
        statement.BankAccountCode,
        statement.Currency,
        AccountingFormat.Money(statement.OpeningBalance, statement.Currency),
        AccountingFormat.Money(statement.ClosingBalance, statement.Currency),
        statement.Status,
        AccountingFormat.Money(statement.MatchedTotal, statement.Currency),
        lines.Count(x => x.MatchedDocumentId is null || !x.Reconciled),
        AccountingFormat.Money(statement.Difference, statement.Currency),
        statement.ClosedAt,
        statement.Version,
        lines.Select(line => new BankStatementLineView(
            line.Id,
            line.ValueDate,
            line.Direction,
            AccountingFormat.Money(line.Amount, statement.Currency),
            line.Reference,
            line.MatchedDocumentId is not null && line.Reconciled ? "matched" : "unmatched",
            line.MatchedDocumentType,
            line.MatchedDocumentId)).ToList());
}
