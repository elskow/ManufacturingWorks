using System.Globalization;
using System.Text.Json.Serialization;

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
    System.Text.Json.JsonElement? Rows,
    System.Text.Json.JsonElement? Lines,
    System.Text.Json.JsonElement? TotalsByStatus = null,
    System.Text.Json.JsonElement? TotalValue = null,
    System.Text.Json.JsonElement? Buckets = null,
    System.Text.Json.JsonElement? Reconciliation = null,
    System.Text.Json.JsonElement? Sections = null,
    System.Text.Json.JsonElement? TotalDebit = null,
    System.Text.Json.JsonElement? TotalCredit = null,
    System.Text.Json.JsonElement? NetAmount = null,
    System.Text.Json.JsonElement? Total = null,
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

