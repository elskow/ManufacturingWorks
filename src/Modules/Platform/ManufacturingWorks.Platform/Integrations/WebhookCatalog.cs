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
            "PaymentInstructionCreated",
            "PaymentInstructionPaid",
            "PeriodClosed",
            "PeriodReopened",
            "SupplierInvoicePosted",
            "SupplierNotePosted",
            "SupplierPaymentPosted",
            "TaxInvoiceCancelled",
            "TaxInvoiceCoretaxSubmissionCompleted",
            "TaxInvoiceCoretaxSubmissionRequested",
            "TaxInvoiceIssued",
            "TaxReportGenerated"
        ]),
        new("Inventory",
        [
            "GoodsIssuePosted",
            "GoodsReceiptPosted",
            "InventoryValuationChanged",
            "ProductionIssuePosted",
            "ProductionOutputRecorded",
            "ProductionReturnReceived",
            "PurchaseReturnIssued",
            "ReservationConsumed",
            "ReservationCreated",
            "ReservationReleased",
            "SalesReturnReceived",
            "StockAdjusted",
            "StockStatusChanged",
            "StockTransferred"
        ]),
        new("Manufacturing",
        [
            "MaterialConsumed",
            "MaterialPlanCompleted",
            "MaterialReturned",
            "ProductionCostFactsReady",
            "ProductionDefinitionCreated",
            "ProductionDefinitionDeactivated",
            "ProductionDefinitionReactivated",
            "ProductionDefinitionUpdated",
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
            "ProductionOrderRescheduled",
            "ProductionOrderResumed",
            "ProductionOutputRecorded",
            "ProductionReportRecorded",
            "ProductionReportReversed",
            "PurchaseRequisitionSuggested",
            "ScrapRecorded",
            "WorkCenterCalendarUpdated",
            "WorkCenterCreated",
            "WorkCenterDeactivated",
            "WorkCenterDeleted",
            "WorkCenterRateCreated",
            "WorkCenterRateRemoved",
            "WorkCenterRateUpdated",
            "WorkCenterReactivated",
            "WorkCenterUpdated"
        ]),
        new("MasterData",
        [
            "BusinessPartnerUpdated",
            "ItemCreated",
            "ItemDeactivated",
            "ItemUpdated",
            "PaymentTermsChanged",
            "UomConversionChanged"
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
            "ApprovalBandChanged",
            "TenantSettingsChanged",
            "TenantProvisioningRequested",
            "LegalEntityProvisioningRequested"
        ]),
        new("Procurement",
        [
            "GoodsReceiptRequested",
            "PurchaseOrderAmended",
            "PurchaseOrderCancelled",
            "PurchaseOrderClosed",
            "PurchaseOrderIssued",
            "PurchaseRequisitionApproved",
            "PurchaseReturnPosted"
        ]),
        new("Quality",
        [
            "CalibrationRecorded",
            "CertificateOfAnalysisIssued",
            "CorrectiveActionClosed",
            "CorrectiveActionOpened",
            "CorrectiveActionUpdated",
            "DispositionDecided",
            "EquipmentStatusChanged",
            "InspectionCompleted",
            "InspectionOpened",
            "InspectionPlanCreated",
            "InspectionPlanDeactivated",
            "InspectionPlanRevisionCreated",
            "InspectionPlanRevisionUpdated",
            "InspectionReleased",
            "InspectionReleaseReversed",
            "InspectionResultAmended",
            "InspectionResultRecorded",
            "NonconformanceCorrected",
            "NonconformanceRecorded",
            "NonconformanceVoided"
        ]),
        new("Sales",
        [
            "CustomerInvoiceRequested",
            "DeliveryCancelled",
            "DeliveryConfirmed",
            "DeliveryRequested",
            "PackRecorded",
            "PickCompleted",
            "PickTaskCreated",
            "ProofOfDeliveryRecorded",
            "QuotationAccepted",
            "QuotationCreated",
            "QuotationIssued",
            "QuotationRejected",
            "QuotationRevisionCreated",
            "SalesOrderAmended",
            "SalesOrderCancelled",
            "SalesOrderConfirmed",
            "SalesOrderCreated",
            "SalesOrderLineCancelled",
            "SalesOrderRejected",
            "SalesOrderReserved",
            "SalesReturnAuthorized",
            "SalesReturnCancelled",
            "SalesReturnCreated",
            "ShipmentCreated",
            "ShipmentDelivered",
            "ShipmentDispatched",
            "ShipmentStatusChanged"
        ])
    ];

    private static readonly HashSet<string> Types = Modules
        .SelectMany(module => module.Types)
        .ToHashSet(StringComparer.Ordinal);

    public static bool IsKnown(string type)
    {
        return Types.Contains(type);
    }

    public static bool IsKnownForModule(string module, string type)
    {
        return Modules.Any(entry => entry.Module == module && entry.Types.Contains(type, StringComparer.Ordinal));
    }

    public static string[] ModulesOfType(string type)
    {
        return Modules.Where(entry => entry.Types.Contains(type, StringComparer.Ordinal))
            .Select(entry => entry.Module)
            .ToArray();
    }

    public static string Qualify(string module, string type)
    {
        return $"{module}:{type}";
    }

    public static bool IsKnownQualified(string value)
    {
        var separator = value.IndexOf(':');

        return separator > 0
               && separator < value.Length - 1
               && IsKnownForModule(value[..separator], value[(separator + 1)..]);
    }

    public static bool Matches(IReadOnlyCollection<string> eventTypes, string module, string type)
    {
        return eventTypes.Contains(Wildcard, StringComparer.Ordinal)
               || eventTypes.Contains(Qualify(module, type), StringComparer.Ordinal)
               || (eventTypes.Contains(type, StringComparer.Ordinal)
                   && ModulesOfType(type) is [var only] && only == module);
    }
}