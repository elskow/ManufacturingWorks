namespace ManufacturingWorks.Contracts.Platform;

public sealed record ImportRow(int RowNumber, IReadOnlyDictionary<string, string> Values)
{
    public string? Value(string column) =>
        Values.TryGetValue(column, out var value) ? value : null;
}

public sealed record ImportIssue(int RowNumber, string Field, string Code, string Message);

public sealed record ImportContext(
    Guid TenantId,
    Guid ActorUserId,
    string CorrelationId,
    Guid? LegalEntityId = null,
    Guid? JobId = null);

public sealed record ImportKindView(
    string Kind,
    string Title,
    string Permission,
    IReadOnlyList<string> Columns,
    IReadOnlyList<string> RequiredColumns);

public sealed record ImportPreviewResponse(
    Guid JobId,
    string Kind,
    string Status,
    int RowCount,
    int ValidRowCount,
    int ErrorRowCount,
    IReadOnlyList<ImportIssue> Issues);

public sealed record ImportCommitResponse(
    Guid JobId,
    string Kind,
    string Status,
    int RowCount,
    int ImportedCount,
    IReadOnlyList<ImportIssue> Issues,
    DateTimeOffset? CommittedAt);

public sealed record ImportJobResponse(
    Guid Id,
    string Kind,
    string Status,
    string FileName,
    Guid? LegalEntityId,
    int RowCount,
    int ValidRowCount,
    int ErrorRowCount,
    int ImportedCount,
    IReadOnlyList<ImportIssue> Issues,
    Guid CreatedByUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CommittedAt);

public interface IBulkImportHandler
{
    string Kind { get; }

    string Title { get; }

    string Permission { get; }

    IReadOnlyList<string> Columns { get; }

    IReadOnlyList<string> RequiredColumns { get; }

    Task<IReadOnlyList<ImportIssue>> ValidateAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken);

    Task<int> ImportAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken);
}
