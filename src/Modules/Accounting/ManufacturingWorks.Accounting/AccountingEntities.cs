namespace ManufacturingWorks.Accounting;

public sealed record Account
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string AccountType { get; init; } = "";
    public string NormalBalance { get; init; } = "";
    public bool IsControl { get; init; }
    public string? ControlKind { get; init; }
    public bool IsActive { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record FiscalPeriod
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public int Year { get; init; }
    public int Month { get; init; }
    public string Status { get; init; } = "";
    public DateTimeOffset? ClosedAt { get; init; }
    public Guid? ClosedByUserId { get; init; }
    public int Version { get; init; }
}

public sealed record JournalEntry
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid FiscalPeriodId { get; init; }
    public string Number { get; init; } = "";
    public DateOnly EntryDate { get; init; }
    public string SourceModule { get; init; } = "";
    public string SourceType { get; init; } = "";
    public Guid SourceId { get; init; }
    public string EventType { get; init; } = "";
    public string Description { get; init; } = "";
    public string? Reason { get; init; }
    public string Status { get; init; } = "";
    public Guid? ReversalOfEntryId { get; init; }
    public int? PostingRuleVersion { get; init; }
    public string Currency { get; init; } = "";
    public string CorrelationId { get; init; } = "";
    public string? IdempotencyKey { get; init; }
    public DateTimeOffset? PostedAt { get; init; }
    public Guid? PostedByUserId { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record JournalLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid JournalEntryId { get; init; }
    public int LineNo { get; init; }
    public Guid AccountId { get; init; }
    public decimal Debit { get; init; }
    public decimal Credit { get; init; }
    public string Currency { get; init; } = "";
    public string? Description { get; init; }
    public string? Dimensions { get; init; }
}

public sealed record PostingRule
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid RuleId { get; init; }
    public int Version { get; init; }
    public Guid LegalEntityId { get; init; }
    public string EventType { get; init; } = "";
    public Guid? DebitAccountId { get; init; }
    public Guid? CreditAccountId { get; init; }
    public Guid? ControlAccountId { get; init; }
    public DateTimeOffset EffectiveFrom { get; init; }
    public DateTimeOffset? SupersededAt { get; init; }
    public bool IsActive { get; init; }
}

public sealed record OutboxMessage
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Type { get; init; } = "";
    public string Payload { get; init; } = "";
    public DateTimeOffset OccurredAt { get; init; }
    public DateTimeOffset? DispatchedAt { get; init; }
    public string CorrelationId { get; init; } = "";
}
