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
            "SupplierNotePosted",
            "SupplierPaymentPosted",
            "TaxReportGenerated",
        ]),
        new("Inventory",
        [
            "GoodsIssuePosted",
            "GoodsReceiptPosted",
            "InventoryValuationChanged",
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
            "TenantProvisioningRequested",
            "LegalEntityProvisioningRequested",
        ]),
        new("Procurement",
        [
            "GoodsReceiptRequested",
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

    public static bool IsKnownForModule(string module, string type) =>
        Modules.Any(entry => entry.Module == module && entry.Types.Contains(type, StringComparer.Ordinal));

    public static string[] ModulesOfType(string type) =>
        Modules.Where(entry => entry.Types.Contains(type, StringComparer.Ordinal))
            .Select(entry => entry.Module)
            .ToArray();

    public static string Qualify(string module, string type) => $"{module}:{type}";

    public static bool IsKnownQualified(string value)
    {
        var separator = value.IndexOf(':');

        return separator > 0
            && separator < value.Length - 1
            && IsKnownForModule(value[..separator], value[(separator + 1)..]);
    }

    public static bool Matches(IReadOnlyCollection<string> eventTypes, string module, string type) =>
        eventTypes.Contains(Wildcard, StringComparer.Ordinal)
        || eventTypes.Contains(Qualify(module, type), StringComparer.Ordinal)
        || (eventTypes.Contains(type, StringComparer.Ordinal)
            && ModulesOfType(type) is [var only] && only == module);
}
