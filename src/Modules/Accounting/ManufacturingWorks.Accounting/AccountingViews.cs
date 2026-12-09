namespace ManufacturingWorks.Accounting;

internal sealed record MoneyPayload(string? Amount, string? Currency);

internal sealed record MoneyView(string Amount, string Currency);

internal sealed record PageMetaView(string? NextCursor, bool HasMore);

internal sealed record PageView<T>(IReadOnlyList<T> Items, PageMetaView Page);

internal sealed record AccountView(
    Guid Id,
    string Code,
    string Name,
    Guid LegalEntityId,
    string Type,
    string NormalBalance,
    string? ControlRole,
    bool Active,
    int Version);

internal sealed record JournalLineView(
    string AccountCode,
    MoneyView Debit,
    MoneyView Credit,
    IReadOnlyDictionary<string, string> Dimensions,
    string? Description);

internal sealed record DocumentRefView(
    string Module,
    string DocumentType,
    Guid DocumentId,
    string? DocumentNumber,
    int? Version);

internal sealed record JournalEntryView(
    Guid Id,
    Guid LegalEntityId,
    Guid FiscalPeriodId,
    string DocumentNumber,
    string Status,
    int? PostingRuleVersion,
    DocumentRefView Source,
    DateOnly EntryDate,
    string Currency,
    string? Reason,
    IReadOnlyList<JournalLineView> Lines,
    MoneyView TotalDebit,
    MoneyView TotalCredit,
    Guid? ReversesEntryId,
    string? CorrelationId,
    DateTimeOffset? PostedAt,
    int Version);

internal sealed record FiscalPeriodView(
    Guid Id,
    Guid LegalEntityId,
    string PeriodMonth,
    string Status,
    Guid? ClosedBy,
    DateTimeOffset? ClosedAt,
    int Version);

internal sealed record PostingRuleView(
    Guid Id,
    Guid LegalEntityId,
    string SourceEventType,
    int ActiveVersion,
    Guid ActiveVersionId,
    int Version);

internal sealed record PostingRuleVersionView(
    Guid Id,
    Guid PostingRuleId,
    int Version,
    Guid LegalEntityId,
    string SourceEventType,
    string DebitAccountCode,
    string CreditAccountCode,
    string? ControlAccountCode,
    bool Active,
    DateTimeOffset CreatedAt);
