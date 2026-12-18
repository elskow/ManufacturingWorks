namespace ManufacturingWorks.Platform.Integrations;

public sealed record WebhookEventModule(string Module, string[] Types);

public static class WebhookCatalog
{
    public const string Wildcard = "*";

    public static IReadOnlyList<WebhookEventModule> Modules { get; } =
    [
        new("Accounting",
        [
            "BankStatementClosed",
            "BankStatementMatched",
            "CustomerCreditNotePosted",
            "CustomerInvoicePosted",
            "ControlMismatchDetected",
            "CustomerReceiptPosted",
            "JournalEntryPosted",
            "JournalEntryReversed",
            "PeriodClosed",
            "PeriodReopened",
            "SupplierInvoicePosted",
            "SupplierPaymentPosted",
            "TaxReportGenerated",
        ]),
        new("Inventory",
        [
            "GoodsIssuePosted",
            "GoodsReceiptPosted",
            "ProductionIssuePosted",
            "ProductionOutputRecorded",
            "ReservationConsumed",
            "ReservationCreated",
            "ReservationReleased",
            "SalesReturnReceived",
            "StockAdjusted",
            "StockStatusChanged",
            "StockTransferred",
        ]),
        new("Manufacturing",
        [
            "MaterialConsumed",
            "MaterialPlanCompleted",
            "ProductionCostFactsReady",
            "ProductionDefinitionCreated",
            "ProductionDefinitionRevisionActivated",
            "ProductionDefinitionRevisionCreated",
            "ProductionDefinitionRevisionUpdated",
            "ProductionOrderCancelled",
            "ProductionOrderClosed",
            "ProductionOrderCompleted",
            "ProductionOrderCreated",
            "ProductionOrderHeld",
            "ProductionOrderPlanned",
            "ProductionOrderReleased",
            "ProductionOrderResumed",
            "ProductionOutputRecorded",
            "ProductionReportRecorded",
            "PurchaseRequisitionSuggested",
            "ScrapRecorded",
        ]),
        new("MasterData",
        [
            "BusinessPartnerUpdated",
            "ItemCreated",
            "ItemDeactivated",
            "ItemUpdated",
            "PaymentTermsChanged",
            "UomConversionChanged",
        ]),
        new("Platform",
        [
            "TenantProvisioned",
            "OrganizationStructureChanged",
            "UserDeactivated",
            "MembershipSuspended",
            "RoleAssignmentChanged",
            "DocumentSeriesConfigured",
            "ApprovalConfigurationChanged",
            "TenantSettingsChanged",
        ]),
        new("Procurement",
        [
            "GoodsReceiptPosted",
            "PurchaseOrderAmended",
            "PurchaseOrderClosed",
            "PurchaseOrderIssued",
            "PurchaseRequisitionApproved",
            "PurchaseReturnPosted",
        ]),
        new("Quality",
        [
            "CorrectiveActionClosed",
            "CorrectiveActionOpened",
            "DispositionDecided",
            "InspectionCompleted",
            "InspectionOpened",
            "InspectionPlanCreated",
            "InspectionPlanDeactivated",
            "InspectionPlanRevisionCreated",
            "InspectionPlanRevisionUpdated",
            "InspectionReleased",
            "InspectionReleaseReversed",
            "InspectionResultRecorded",
            "NonconformanceCorrected",
            "NonconformanceRecorded",
        ]),
        new("Sales",
        [
            "CustomerInvoiceRequested",
            "DeliveryConfirmed",
            "DeliveryRequested",
            "QuotationAccepted",
            "QuotationCreated",
            "SalesOrderCancelled",
            "SalesOrderConfirmed",
            "SalesOrderCreated",
            "SalesOrderReserved",
            "SalesReturnAuthorized",
            "SalesReturnCreated",
        ]),
    ];

    private static readonly HashSet<string> Types = Modules
        .SelectMany(module => module.Types)
        .ToHashSet(StringComparer.Ordinal);

    public static bool IsKnown(string type) => Types.Contains(type);
}
