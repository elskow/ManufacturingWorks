using System.Text.Json;

namespace ManufacturingWorks.Web.Services;

public sealed record ReportEnvelope(
    Guid TenantId,
    IReadOnlyList<Guid> LegalEntityIds,
    string? Currency,
    DateOnly AsOf,
    string Source,
    int RowCount,
    string Freshness);

public sealed record KpiDefinition(
    string Code,
    string Formula,
    string SourceModule,
    string Grain,
    int RefreshIntervalSeconds,
    int Version,
    DateTimeOffset UpdatedAt);

public sealed record ReportResult(
    ReportEnvelope Envelope,
    JsonElement? Rows,
    JsonElement? Lines,
    JsonElement? TotalsByStatus = null,
    JsonElement? TotalValue = null,
    JsonElement? Buckets = null,
    JsonElement? Reconciliation = null,
    JsonElement? Sections = null,
    JsonElement? TotalDebit = null,
    JsonElement? TotalCredit = null,
    JsonElement? NetAmount = null,
    JsonElement? Total = null,
    bool? Consolidation = null,
    string? Eliminations = null,
    DateOnly? From = null,
    DateOnly? To = null,
    DateOnly? AsOf = null,
    KpiDefinition? Kpi = null,
    KpiDefinition? ScrapKpi = null,
    int? OpenOrders = null,
    decimal? YieldPercent = null,
    string? ResidualWipTreatment = null,
    string? Statement = null,
    string? Basis = null);

public sealed record GroupSummaryRow(
    Guid LegalEntityId,
    string LegalEntityCode,
    string LegalEntityName,
    string Currency,
    int ActiveItemCount,
    int OpenPurchaseOrderCount,
    int OpenSalesOrderCount,
    int ProductionOrdersInProgress,
    MoneyValue InventoryValue);

public sealed record GroupSummaryReport(
    ReportEnvelope Envelope,
    IReadOnlyList<GroupSummaryRow> Rows);

public sealed record WorkspaceEntitySummaryRow(
    Guid LegalEntityId,
    string LegalEntityCode,
    int StockBalanceCount,
    int PendingInspectionsCount,
    IReadOnlyDictionary<string, int> SalesOrdersByStatus,
    IReadOnlyDictionary<string, int> PurchaseOrdersByStatus,
    IReadOnlyDictionary<string, int> ProductionOrdersByStatus);

public sealed record WorkspaceSummaryReport(
    ReportEnvelope Envelope,
    IReadOnlyList<WorkspaceEntitySummaryRow> Rows);

public sealed record OutstandingInvoiceRow(
    Guid LegalEntityId,
    Guid CustomerInvoiceId,
    Guid CustomerId,
    string CustomerCode,
    string CustomerName,
    string DocumentNumber,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string Currency,
    string Status,
    int DaysOverdue,
    MoneyValue GrossAmount,
    MoneyValue OpenAmount);

public sealed record OutstandingInvoiceReport(
    ReportEnvelope Envelope,
    DateOnly AsOf,
    IReadOnlyList<OutstandingInvoiceRow> Rows);

public sealed record LotGenealogyLot(
    Guid LotId,
    string Code,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt);

public sealed record LotGenealogyLink(
    string Direction,
    int Depth,
    Guid LotId,
    string LotCode,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    QuantityValue Quantity,
    string SourceModule,
    string SourceType,
    Guid SourceId,
    Guid? ProductionOrderId,
    DateTimeOffset CreatedAt);

public sealed record LotGenealogyResult(
    ReportEnvelope Envelope,
    LotGenealogyLot Lot,
    IReadOnlyList<LotGenealogyLink> Parents,
    IReadOnlyList<LotGenealogyLink> Children,
    bool Truncated,
    int MaxDepthReached,
    bool CycleDetected,
    int MaxDepthLimit);