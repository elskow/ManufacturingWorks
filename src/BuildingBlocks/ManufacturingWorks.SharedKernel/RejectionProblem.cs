using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.SharedKernel;

public static class RejectionProblem
{
    public static IResult Create(HttpContext context, Rejection rejection) =>
        Create(context, rejection, StatusFor(rejection.Code));

    public static IResult Create(HttpContext context, Rejection rejection, int statusCode)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = rejection.Code };

        if (rejection.Fields is { Count: > 0 })
        {
            extensions["fields"] = rejection.Fields;
        }

        return Results.Problem(
            title: rejection.Code,
            detail: rejection.Message,
            statusCode: statusCode,
            instance: context.Request.Path,
            extensions: extensions);
    }

    public static Rejection? FromRequest(Exception exception) => exception switch
    {
        Rejection rejection => rejection,
        BadHttpRequestException { StatusCode: StatusCodes.Status400BadRequest } =>
            new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "The request body is not valid JSON."),
        BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } =>
            new Rejection(RejectionCodes.PLATFORM_ATTACHMENT_TOO_LARGE, "The request body exceeds the allowed size."),
        BadHttpRequestException { StatusCode: StatusCodes.Status415UnsupportedMediaType } =>
            new Rejection(RejectionCodes.PLATFORM_ATTACHMENT_TYPE_NOT_ALLOWED, "The request content type is not accepted."),
        _ => null,
    };

    public static int StatusFor(string code) => code switch
    {
        RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND or RejectionCodes.PLATFORM_USER_NOT_FOUND or RejectionCodes.MASTERDATA_CONVERSION_NOT_FOUND
            or RejectionCodes.PLATFORM_SERVICE_ACCOUNT_NOT_FOUND or RejectionCodes.PLATFORM_API_KEY_NOT_FOUND
            or RejectionCodes.PLATFORM_IMPORT_KIND_UNKNOWN
            or RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_NOT_FOUND or RejectionCodes.PLATFORM_INTEGRATION_INBOX_NOT_FOUND
            or RejectionCodes.PLATFORM_WEBHOOK_NOT_FOUND or RejectionCodes.PLATFORM_WEBHOOK_DELIVERY_NOT_FOUND
            or RejectionCodes.PLATFORM_ENDPOINT_NOT_FOUND or RejectionCodes.ACCOUNTING_PAYMENT_INSTRUCTION_NOT_FOUND
            or RejectionCodes.ACCOUNTING_CORETAX_SUBMISSION_NOT_FOUND or RejectionCodes.SALES_MARKETPLACE_CONNECTOR_NOT_FOUND
            or RejectionCodes.INVENTORY_WAREHOUSE_ENTITY_MISMATCH
            or RejectionCodes.SALES_WAREHOUSE_ENTITY_MISMATCH or RejectionCodes.QUALITY_SAMPLE_NOT_FOUND => StatusCodes.Status404NotFound,
        RejectionCodes.PLATFORM_SESSION_EXPIRED or RejectionCodes.PLATFORM_SESSION_REVOKED or RejectionCodes.PLATFORM_CREDENTIALS_INVALID
            or RejectionCodes.PLATFORM_API_KEY_INVALID or RejectionCodes.PLATFORM_API_KEY_REVOKED or RejectionCodes.PLATFORM_API_KEY_EXPIRED
            or RejectionCodes.PLATFORM_ACCOUNT_LOCKED or RejectionCodes.PLATFORM_AUTHENTICATION_LOCKED
            or RejectionCodes.PLATFORM_MFA_REQUIRED or RejectionCodes.PLATFORM_MFA_INVALID => StatusCodes.Status401Unauthorized,
        RejectionCodes.PLATFORM_PERMISSION_DENIED or RejectionCodes.PLATFORM_SCOPE_FORBIDDEN or RejectionCodes.PLATFORM_ACCESS_DENIED
            or RejectionCodes.PLATFORM_API_KEY_IP_FORBIDDEN
            or RejectionCodes.WORKFLOW_SELF_APPROVAL_FORBIDDEN or RejectionCodes.MANUFACTURING_OVERRIDE_FORBIDDEN
            or RejectionCodes.PROCUREMENT_MATCH_OVERRIDE_FORBIDDEN or RejectionCodes.REPORTING_SCOPE_FORBIDDEN
            or RejectionCodes.SALES_CREDIT_OVERRIDE_FORBIDDEN => StatusCodes.Status403Forbidden,
        RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT or RejectionCodes.PLATFORM_MEMBERSHIP_SELECTION_REQUIRED
            or RejectionCodes.PLATFORM_SERVICE_ACCOUNT_LIMIT_REACHED or RejectionCodes.PLATFORM_API_KEY_LIMIT_REACHED
            or RejectionCodes.PLATFORM_SERVICE_ACCOUNT_REVOKED or RejectionCodes.PLATFORM_API_KEY_INACTIVE
            or RejectionCodes.PLATFORM_CODE_CONFLICT or RejectionCodes.PLATFORM_SCOPE_IN_USE or RejectionCodes.PLATFORM_DOCUMENT_SERIES_IN_USE
            or RejectionCodes.PLATFORM_PROVISIONING_KEY_REUSED
            or RejectionCodes.PLATFORM_INVITATION_PENDING or RejectionCodes.PLATFORM_INVITATION_CONSUMED or RejectionCodes.PLATFORM_USER_EXISTS
            or RejectionCodes.PLATFORM_MFA_ALREADY_ENROLLED or RejectionCodes.PLATFORM_MFA_NOT_ENROLLED
            or RejectionCodes.PLATFORM_MEMBERSHIP_EXISTS or RejectionCodes.PLATFORM_MEMBERSHIP_PROTECTED
            or RejectionCodes.PLATFORM_ROLE_ASSIGNMENT_EXISTS or RejectionCodes.PLATFORM_LAST_ADMINISTRATOR
            or RejectionCodes.PLATFORM_LAST_ADMIN or RejectionCodes.PLATFORM_STRUCTURE_IN_USE
            or RejectionCodes.PLATFORM_INVITATION_REVOKED or RejectionCodes.PLATFORM_INVITATION_EXPIRED
            or RejectionCodes.MASTERDATA_BANK_ACCOUNT_DUPLICATE
            or RejectionCodes.MASTERDATA_CODE_DUPLICATE or RejectionCodes.MASTERDATA_CONVERSION_DUPLICATE
            or RejectionCodes.MASTERDATA_TAX_REGISTRATION_DUPLICATE
            or RejectionCodes.MASTERDATA_ITEM_IN_USE or RejectionCodes.MASTERDATA_PARTNER_IN_USE
            or RejectionCodes.MASTERDATA_PAYMENT_TERM_IN_USE or RejectionCodes.MASTERDATA_TAX_CODE_IN_USE
            or RejectionCodes.MASTERDATA_UOM_IN_USE
            or RejectionCodes.INVENTORY_CONCURRENCY_CONFLICT or RejectionCodes.INVENTORY_TRANSFER_ALREADY_RECEIVED
            or RejectionCodes.INVENTORY_LEDGER_PROJECTION_MISMATCH or RejectionCodes.INVENTORY_SERIAL_DUPLICATE
            or RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID or RejectionCodes.PROCUREMENT_OVER_RECEIPT
            or RejectionCodes.PROCUREMENT_MATCH_EXCEPTION_OPEN or RejectionCodes.PROCUREMENT_RECEIPTS_EXIST
            or RejectionCodes.PROCUREMENT_REQUISITION_ALREADY_CONVERTED or RejectionCodes.PROCUREMENT_IDEMPOTENCY_KEY_REUSED
            or RejectionCodes.PROCUREMENT_RETURN_TRANSITION_INVALID
            or RejectionCodes.MANUFACTURING_REVISION_CONFLICT or RejectionCodes.MANUFACTURING_PLANNING_RUN_CONFLICT
            or RejectionCodes.MANUFACTURING_RATE_PERIOD_CONFLICT or RejectionCodes.MANUFACTURING_DEFINITION_DUPLICATE
            or RejectionCodes.MANUFACTURING_DEFINITION_CODE_DUPLICATE or RejectionCodes.MANUFACTURING_WORK_CENTER_CODE_DUPLICATE
            or RejectionCodes.MANUFACTURING_DEFINITION_IN_USE or RejectionCodes.MANUFACTURING_WORK_CENTER_IN_USE
            or RejectionCodes.MANUFACTURING_RESCHEDULE_NOT_ALLOWED
            or RejectionCodes.MANUFACTURING_OPEN_NONCONFORMANCE
            or RejectionCodes.MANUFACTURING_CANCELLATION_NOT_PERMITTED
            or RejectionCodes.MANUFACTURING_QUALITY_HOLD_OPEN
            or RejectionCodes.MANUFACTURING_COMPLETION_INCOMPLETE
            or RejectionCodes.ACCOUNTING_ACCOUNT_CODE_DUPLICATE or RejectionCodes.ACCOUNTING_ACCOUNT_IN_USE
            or RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_IN_USE or RejectionCodes.ACCOUNTING_PERIOD_EXISTS
            or RejectionCodes.ACCOUNTING_PERIOD_OPEN_EXISTS
            or RejectionCodes.ACCOUNTING_PERIOD_NOT_CLOSABLE or RejectionCodes.ACCOUNTING_ENTRY_IMMUTABLE
            or RejectionCodes.ACCOUNTING_POSTED_IMMUTABLE or RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED
            or RejectionCodes.ACCOUNTING_POSTING_RULE_VERSION_CONFLICT or RejectionCodes.ACCOUNTING_POSTING_RULE_SUPERSEDED
            or RejectionCodes.ACCOUNTING_JOURNAL_NUMBER_CONFLICT or RejectionCodes.ACCOUNTING_POSTING_CONFLICT
            or RejectionCodes.QUALITY_PLAN_CONFLICT or RejectionCodes.QUALITY_DUPLICATE_INSPECTION
            or RejectionCodes.QUALITY_DISPOSITION_TRANSITION_INVALID or RejectionCodes.QUALITY_PLAN_REVISION_LOCKED
            or RejectionCodes.QUALITY_PLAN_IN_USE or RejectionCodes.QUALITY_NONCONFORMANCE_CLOSED
            or RejectionCodes.QUALITY_RESULT_ALREADY_RECORDED or RejectionCodes.QUALITY_INSPECTION_CLOSED
            or RejectionCodes.QUALITY_AMENDMENT_NOT_ALLOWED or RejectionCodes.QUALITY_REINSPECTION_NOT_ALLOWED
            or RejectionCodes.QUALITY_INSPECTION_ALREADY_RELEASED or RejectionCodes.QUALITY_INSPECTION_NOT_RELEASED
            or RejectionCodes.QUALITY_CAPA_ALREADY_CLOSED
            or RejectionCodes.QUALITY_CERTIFICATE_ACTIVE_EXISTS
            or RejectionCodes.QUALITY_CERTIFICATE_ALREADY_VOIDED
            or RejectionCodes.QUALITY_CERTIFICATE_NOT_DRAFT
            or RejectionCodes.QUALITY_EQUIPMENT_RETIRED
            or RejectionCodes.INVENTORY_ACCOUNTING_PENDING
            or RejectionCodes.SALES_ORDER_TRANSITION_INVALID or RejectionCodes.SALES_ORDER_HAS_DELIVERIES or RejectionCodes.SALES_QUOTATION_TRANSITION_INVALID
            or RejectionCodes.SALES_ORDER_NOT_CANCELLABLE or RejectionCodes.SALES_DELIVERY_POSTED or RejectionCodes.SALES_RETURN_POSTED
            or RejectionCodes.SALES_DELIVERY_TRANSITION_INVALID or RejectionCodes.SALES_RETURN_TRANSITION_INVALID
            or RejectionCodes.SALES_PICK_TASK_TRANSITION_INVALID or RejectionCodes.SALES_PICK_TASK_DUPLICATE
            or RejectionCodes.SALES_PICK_TASK_NOT_COMPLETE or RejectionCodes.SALES_PACKING_INCOMPLETE
            or RejectionCodes.SALES_IDEMPOTENCY_KEY_REUSED
            or RejectionCodes.SALES_DELIVERY_NOT_CONFIRMED or RejectionCodes.SALES_QUOTATION_NOT_ACCEPTED
            or RejectionCodes.SALES_QUOTATION_REVISION_SUPERSEDED or RejectionCodes.SALES_ORDER_AMENDMENT_BLOCKED
            or RejectionCodes.SALES_CREDIT_BLOCKED
            or RejectionCodes.SALES_PROOF_OF_DELIVERY_EXISTS or RejectionCodes.SALES_SHIPMENT_DUPLICATE
            or RejectionCodes.SALES_SHIPMENT_TERMINAL or RejectionCodes.SALES_SHIPMENT_TRACKING_DUPLICATE
            or RejectionCodes.SALES_SHIPMENT_TRANSITION_INVALID
            or RejectionCodes.INVENTORY_RESERVATION_NOT_OPEN or RejectionCodes.INVENTORY_RESERVATION_EXCEEDS_OPEN
            or RejectionCodes.INVENTORY_IDEMPOTENCY_KEY_REUSED or RejectionCodes.SALES_RESERVATION_MISSING
            or RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_MISSING
            or RejectionCodes.ACCOUNTING_CREDIT_NOTE_INVOICE_INVALID
            or RejectionCodes.ACCOUNTING_CREDIT_NOTE_EXCEEDS_INVOICE
            or RejectionCodes.ACCOUNTING_MATCH_REFERENCE_REQUIRED or RejectionCodes.PLATFORM_WEBHOOK_LIMIT_REACHED
            or RejectionCodes.ACCOUNTING_PERIOD_CLOSED or RejectionCodes.ACCOUNTING_DUPLICATE_INVOICE
            or RejectionCodes.ACCOUNTING_BANK_ALREADY_MATCHED or RejectionCodes.ACCOUNTING_BANK_STATEMENT_CLOSED
            or RejectionCodes.ACCOUNTING_TAX_CODE_DUPLICATE
            or RejectionCodes.ACCOUNTING_PAYMENT_INVOICE_NOT_PAYABLE
            or RejectionCodes.ACCOUNTING_PAYMENT_STATE_INVALID
            or RejectionCodes.ACCOUNTING_CORETAX_SUBMISSION_ACTIVE or RejectionCodes.ACCOUNTING_CORETAX_SUBMISSION_STATUS_INVALID
            or RejectionCodes.SALES_MARKETPLACE_CONNECTOR_EXISTS or RejectionCodes.SALES_MARKETPLACE_CONNECTOR_INACTIVE
            or RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE or RejectionCodes.INVENTORY_LEGAL_ENTITY_INACTIVE
            or RejectionCodes.MANUFACTURING_LEGAL_ENTITY_INACTIVE or RejectionCodes.PROCUREMENT_LEGAL_ENTITY_INACTIVE
            or RejectionCodes.QUALITY_LEGAL_ENTITY_INACTIVE or RejectionCodes.SALES_LEGAL_ENTITY_INACTIVE
            or RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID or RejectionCodes.MANUFACTURING_REVISION_ALREADY_ACTIVE
            or RejectionCodes.MANUFACTURING_DEFINITION_IMMUTABLE or RejectionCodes.MANUFACTURING_CANCEL_TOO_LATE
            or RejectionCodes.MANUFACTURING_IDEMPOTENCY_KEY_REUSED
            or RejectionCodes.MANUFACTURING_REPORT_ALREADY_REVERSED
            or RejectionCodes.MANUFACTURING_REPORT_REVERSAL_NOT_ALLOWED
            or RejectionCodes.MANUFACTURING_PLANNED_ORDER_ACTION_INVALID
            or RejectionCodes.MANUFACTURING_PLANNED_ORDER_STATE_INVALID
            or RejectionCodes.PROCUREMENT_REQUISITION_TRANSITION_INVALID or RejectionCodes.PROCUREMENT_RFQ_CLOSED
            or RejectionCodes.PROCUREMENT_PO_NOT_CLOSABLE
            or RejectionCodes.INVENTORY_STATUS_TRANSITION_INVALID or RejectionCodes.INVENTORY_RESERVATION_EXPIRED
            or RejectionCodes.INVENTORY_TRANSFER_INVALID or RejectionCodes.QUALITY_DISPOSITION_REJECTED
            or RejectionCodes.PLATFORM_DOCUMENT_SERIES_EXHAUSTED or RejectionCodes.PLATFORM_DOCUMENT_SERIES_DUPLICATE
            or RejectionCodes.PLATFORM_BASE_CURRENCY_LOCKED
            or RejectionCodes.PLATFORM_HIERARCHY_DEPTH_INVALID
            or RejectionCodes.PLATFORM_WEBHOOK_DELIVERY_NOT_RETRYABLE
            or RejectionCodes.PLATFORM_WEBHOOK_DELIVERY_NOT_REPLAYABLE
            or RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_AMBIGUOUS
            or RejectionCodes.PLATFORM_INTEGRATION_INBOX_CONFLICT
            or RejectionCodes.PLATFORM_WEBHOOK_SUBSCRIPTION_INACTIVE
            or RejectionCodes.PLATFORM_ATTACHMENT_NOT_DRAFT
            or RejectionCodes.PLATFORM_IMPORT_ALREADY_COMMITTED
            or RejectionCodes.PLATFORM_IMPORT_IN_PROGRESS
            or RejectionCodes.PLATFORM_IMPORT_IDEMPOTENCY_KEY_REUSED
            or RejectionCodes.DOCUMENT_NOT_POSTED
            or RejectionCodes.PLATFORM_PERMISSION_CATALOG_READ_ONLY
            or RejectionCodes.WORKFLOW_APPROVAL_INSTANCE_NOT_PENDING => StatusCodes.Status409Conflict,
        RejectionCodes.PLATFORM_PRECONDITION_REQUIRED => StatusCodes.Status428PreconditionRequired,
        RejectionCodes.PLATFORM_API_KEY_RATE_LIMITED => StatusCodes.Status429TooManyRequests,
        RejectionCodes.PLATFORM_ATTACHMENT_TOO_LARGE
            or RejectionCodes.PLATFORM_IMPORT_TOO_LARGE => StatusCodes.Status413PayloadTooLarge,
        RejectionCodes.PLATFORM_ATTACHMENT_TYPE_NOT_ALLOWED => StatusCodes.Status415UnsupportedMediaType,
        RejectionCodes.PLATFORM_METHOD_NOT_ALLOWED => StatusCodes.Status405MethodNotAllowed,
        RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING or RejectionCodes.PLATFORM_CODE_INVALID or RejectionCodes.PLATFORM_HIERARCHY_INVALID
            or RejectionCodes.PLATFORM_SERVICE_ACCOUNT_NAME_INVALID or RejectionCodes.PLATFORM_API_KEY_NAME_INVALID
            or RejectionCodes.PLATFORM_SETTING_VALUE_INVALID or RejectionCodes.PLATFORM_AUDIT_RANGE_INVALID or RejectionCodes.PLATFORM_CURSOR_INVALID
            or RejectionCodes.PLATFORM_PAGE_SIZE_EXCEEDED or RejectionCodes.PLATFORM_PASSWORD_RESET_INVALID
            or RejectionCodes.PLATFORM_AUDIT_EXPORT_LIMIT or RejectionCodes.PLATFORM_DEFAULT_LOCATION_REQUIRED
            or RejectionCodes.PLATFORM_WEBHOOK_NAME_INVALID or RejectionCodes.PLATFORM_WEBHOOK_URL_INVALID
            or RejectionCodes.PLATFORM_WEBHOOK_EVENT_INVALID
            or RejectionCodes.PLATFORM_WEBHOOK_STATUS_INVALID
            or RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID
            or RejectionCodes.PLATFORM_INTEGRATION_INBOX_INVALID
            or RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID
            or RejectionCodes.MASTERDATA_CODE_INVALID or RejectionCodes.MASTERDATA_TAX_NUMBER_INVALID or RejectionCodes.INVENTORY_STOCK_KEY_INCOMPLETE
            or RejectionCodes.QUALITY_HISTORY_RANGE_INVALID
            or RejectionCodes.ACCOUNTING_PAYMENT_CALLBACK_INVALID
            or RejectionCodes.PLATFORM_PERMISSION_UNKNOWN or RejectionCodes.PLATFORM_ROLE_UNKNOWN or RejectionCodes.PLATFORM_SETTING_UNKNOWN => StatusCodes.Status400BadRequest,
        RejectionCodes.REPORTING_KPI_UNDEFINED or RejectionCodes.PLATFORM_ATTACHMENT_INVALID
            or RejectionCodes.PLATFORM_SERVICE_ACCOUNT_PERMISSION_INVALID or RejectionCodes.PLATFORM_SERVICE_ACCOUNT_LEGAL_ENTITY_INVALID
            or RejectionCodes.PLATFORM_SERVICE_ACCOUNT_IP_RANGE_INVALID or RejectionCodes.PLATFORM_API_KEY_EXPIRES_AT_INVALID
            or RejectionCodes.PLATFORM_WEBHOOK_EVENT_UNKNOWN or RejectionCodes.PLATFORM_WEBHOOK_DELIVERY_INVALID
            or RejectionCodes.PLATFORM_PASSWORD_POLICY_INVALID
            or RejectionCodes.PROCUREMENT_DEPARTMENT_INVALID or RejectionCodes.MANUFACTURING_DEPARTMENT_INVALID
            or RejectionCodes.MANUFACTURING_RESCHEDULE_DATE_INVALID
            or RejectionCodes.MANUFACTURING_ALLOCATION_INVALID
            or RejectionCodes.MANUFACTURING_BOM_REQUIRED
            or RejectionCodes.QUALITY_AMENDMENT_REASON_REQUIRED
            or RejectionCodes.QUALITY_REINSPECTION_SCOPE_INVALID
            or RejectionCodes.QUALITY_REWORK_ORDER_MISMATCH
            or RejectionCodes.MANUFACTURING_RETURN_EXCEEDS_ISSUED
            or RejectionCodes.QUALITY_PLAN_SAMPLE_SIZE_INVALID
            or RejectionCodes.PLATFORM_IMPORT_FILE_INVALID
            or RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_UNSUPPORTED
            or RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED
            or RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID
            or RejectionCodes.ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED
            or RejectionCodes.ACCOUNTING_PAYMENT_CURRENCY_UNSUPPORTED
            or RejectionCodes.ACCOUNTING_PAYMENT_JURISDICTION_UNSUPPORTED
            or RejectionCodes.ACCOUNTING_PAYMENT_AMOUNT_UNSUPPORTED
            or RejectionCodes.ACCOUNTING_PAYMENT_AMOUNT_MISMATCH
            or RejectionCodes.PLATFORM_IMPORT_ROW_LIMIT
            or RejectionCodes.PLATFORM_IMPORT_VALIDATION_FAILED
            or RejectionCodes.PLATFORM_CURRENCY_INVALID or RejectionCodes.MASTERDATA_CURRENCY_INVALID => StatusCodes.Status422UnprocessableEntity,
        RejectionCodes.SALES_CREDIT_CHECK_UNAVAILABLE or RejectionCodes.SALES_INVOICE_UNAVAILABLE or RejectionCodes.REPORTING_DATA_UNAVAILABLE
            or RejectionCodes.REPORTING_SOURCE_UNAVAILABLE => StatusCodes.Status503ServiceUnavailable,
        RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_UNAVAILABLE => StatusCodes.Status502BadGateway,
        RejectionCodes.ACCOUNTING_PAYMENT_SIGNATURE_INVALID => StatusCodes.Status403Forbidden,
        RejectionCodes.INVENTORY_DEMAND_INVALID or RejectionCodes.INVENTORY_LOCATION_INVALID
            or RejectionCodes.INVENTORY_OWNERSHIP_INVALID or RejectionCodes.INVENTORY_RESERVATION_EXCEEDS
            or RejectionCodes.PROCUREMENT_RETURN_EXCEEDS
            or RejectionCodes.MASTERDATA_CATEGORY_CYCLE or RejectionCodes.MASTERDATA_CURRENCY_UNKNOWN
            or RejectionCodes.MASTERDATA_PRICE_BREAK_INVALID
            or RejectionCodes.MASTERDATA_PRICE_WINDOW_OVERLAP
            or RejectionCodes.MASTERDATA_CONVERSION_MISSING or RejectionCodes.MASTERDATA_TAX_REGISTRATION_MISMATCH
            or RejectionCodes.PROCUREMENT_ITEM_SETTINGS_MISSING
            or RejectionCodes.PROCUREMENT_MATCH_OVERRIDE_REASON_REQUIRED
            or RejectionCodes.SALES_ORDER_QUANTITY_BELOW_COMMITTED
            or RejectionCodes.SALES_PROOF_OF_DELIVERY_INVALID
            or RejectionCodes.SALES_SHIPMENT_EVENT_TIMESTAMP_INVALID => StatusCodes.Status422UnprocessableEntity,
        _ => StatusCodes.Status422UnprocessableEntity,
    };
}
