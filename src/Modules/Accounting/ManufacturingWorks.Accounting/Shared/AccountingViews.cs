namespace ManufacturingWorks.Accounting;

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

internal sealed record JournalEntryView(
    Guid Id,
    Guid LegalEntityId,
    Guid FiscalPeriodId,
    string PeriodMonth,
    string DocumentNumber,
    string Status,
    string EventType,
    int? PostingRuleVersion,
    Guid? SourceDeliveryId,
    Guid? MatchReferenceId,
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
    string TransactionCurrency,
    decimal ExchangeRate,
    string CreatedBy,
    string? PostedBy,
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
    int Version,
    string DebitAccountCode,
    string CreditAccountCode,
    string? ControlAccountCode,
    DateTimeOffset EffectiveFrom);

internal sealed record PostingEventView(
    string EventType,
    string Module,
    string Label,
    string Description,
    string ExampleDocument);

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

internal sealed record PostingRuleHistoryVersionView(
    Guid Id,
    Guid PostingRuleId,
    int Version,
    Guid LegalEntityId,
    string SourceEventType,
    string DebitAccountCode,
    string CreditAccountCode,
    string? ControlAccountCode,
    bool Active,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset? SupersededAt);

internal sealed record CloseCheckItemView(
    string Key,
    string Label,
    string Owner,
    string Status,
    bool Blocking,
    int BlockerCount,
    string Detail);

internal sealed record ControlReconciliationRowView(
    string ControlKind,
    string? ControlAccountCode,
    Guid? PartnerId,
    MoneyView ControlBalance,
    MoneyView SubledgerBalance,
    MoneyView Difference,
    string Status,
    string? Code,
    MoneyView? OpenReceiptValue = null,
    MoneyView? InvoiceClearing = null);

internal sealed record CloseChecklistView(
    Guid FiscalPeriodId,
    Guid LegalEntityId,
    string PeriodMonth,
    string Status,
    string Currency,
    DateOnly AsOfDate,
    bool CanClose,
    int Version,
    IReadOnlyList<CloseCheckItemView> Checks,
    IReadOnlyList<ControlReconciliationRowView> Reconciliations);

internal sealed record FixedAssetView(
    Guid Id,
    string Code,
    string Name,
    string? Category,
    Guid LegalEntityId,
    DateOnly AcquisitionDate,
    DateOnly PlacedInServiceDate,
    MoneyView CostAmount,
    MoneyView SalvageAmount,
    int UsefulLifeMonths,
    Guid AssetAccountId,
    Guid AccumulatedDepreciationAccountId,
    Guid DepreciationExpenseAccountId,
    string? LocationNote,
    string Status,
    MoneyView AccumulatedDepreciation,
    MoneyView NetBookValue,
    DateOnly? LastDepreciatedThrough,
    DateOnly? DisposedAt,
    MoneyView? DisposalProceeds,
    int Version);

internal sealed record FixedAssetDepreciationLineView(
    Guid AssetId,
    string Code,
    MoneyView Charge,
    MoneyView AccumulatedAfter);

internal sealed record FixedAssetDepreciationRunView(
    Guid LegalEntityId,
    string AsOfDate,
    string BaseCurrency,
    Guid? JournalEntryId,
    string? JournalNumber,
    IReadOnlyList<FixedAssetDepreciationLineView> Lines);

internal sealed record ControlReconciliationView(
    Guid LegalEntityId,
    Guid FiscalPeriodId,
    string PeriodMonth,
    string Currency,
    DateOnly AsOfDate,
    string Status,
    IReadOnlyList<ControlReconciliationRowView> Rows);
