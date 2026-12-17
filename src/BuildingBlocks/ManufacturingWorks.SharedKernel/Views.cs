namespace ManufacturingWorks.SharedKernel;

public sealed record PageMetaView(string? NextCursor, bool HasMore);

public sealed record PageView<T>(IReadOnlyList<T> Items, PageMetaView Page);

public sealed record QuantityView(string Value, string Uom);

public sealed record QuantityPayload(string? Value, string? Uom);

public sealed record MoneyView(string Amount, string Currency);

public sealed record MoneyPayload(string? Amount, string? Currency);

public sealed record DocumentRefView(
    string Module,
    string DocumentType,
    Guid DocumentId,
    string? DocumentNumber,
    int? Version);
