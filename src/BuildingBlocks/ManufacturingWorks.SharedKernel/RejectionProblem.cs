using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.SharedKernel;

public static class RejectionProblem
{
    public static IResult Create(HttpContext context, Rejection rejection)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = rejection.Code };

        if (rejection.Fields is { Count: > 0 })
        {
            extensions["fields"] = rejection.Fields;
        }

        return Results.Problem(
            title: rejection.Code,
            detail: rejection.Message,
            statusCode: StatusFor(rejection.Code),
            instance: context.Request.Path,
            extensions: extensions);
    }

    public static int StatusFor(string code) => code switch
    {
        "PLATFORM_RESOURCE_NOT_FOUND" or "PLATFORM_USER_NOT_FOUND" or "MASTERDATA_CONVERSION_NOT_FOUND" => StatusCodes.Status404NotFound,
        "PLATFORM_SESSION_EXPIRED" or "PLATFORM_SESSION_REVOKED" or "PLATFORM_CREDENTIALS_INVALID"
            or "PLATFORM_MFA_REQUIRED" or "PLATFORM_ACCOUNT_LOCKED" or "PLATFORM_AUTHENTICATION_LOCKED" => StatusCodes.Status401Unauthorized,
        "PLATFORM_PERMISSION_DENIED" or "PLATFORM_SCOPE_FORBIDDEN" or "PLATFORM_ACCESS_DENIED" => StatusCodes.Status403Forbidden,
        "PLATFORM_CONCURRENCY_CONFLICT" or "PLATFORM_MEMBERSHIP_SELECTION_REQUIRED"
            or "PLATFORM_CODE_CONFLICT" or "PLATFORM_SCOPE_IN_USE" or "PLATFORM_DOCUMENT_SERIES_IN_USE"
            or "PLATFORM_DOCUMENT_SERIES_DUPLICATE" or "PLATFORM_PROVISIONING_KEY_REUSED"
            or "PLATFORM_INVITATION_PENDING" or "PLATFORM_INVITATION_CONSUMED" or "PLATFORM_USER_EXISTS"
            or "PLATFORM_MEMBERSHIP_EXISTS" or "PLATFORM_MEMBERSHIP_PROTECTED"
            or "PLATFORM_ROLE_ASSIGNMENT_EXISTS" or "PLATFORM_LAST_ADMINISTRATOR"
            or "MASTERDATA_CODE_DUPLICATE" or "MASTERDATA_CONVERSION_DUPLICATE"
            or "MASTERDATA_TAX_REGISTRATION_DUPLICATE"
            or "INVENTORY_CONCURRENCY_CONFLICT" or "INVENTORY_TRANSFER_ALREADY_RECEIVED"
            or "INVENTORY_LEDGER_PROJECTION_MISMATCH"
            or "PROCUREMENT_PO_TRANSITION_INVALID" or "PROCUREMENT_OVER_RECEIPT"
            or "PROCUREMENT_PO_REAPPROVAL_REQUIRED"
            or "MANUFACTURING_REVISION_CONFLICT" or "MANUFACTURING_PLANNING_RUN_CONFLICT"
            or "MANUFACTURING_RATE_PERIOD_CONFLICT" or "MANUFACTURING_DEFINITION_DUPLICATE"
            or "MANUFACTURING_DEFINITION_CODE_DUPLICATE" or "MANUFACTURING_WORK_CENTER_CODE_DUPLICATE" => StatusCodes.Status409Conflict,
        "PLATFORM_INVITATION_EXPIRED" => StatusCodes.Status410Gone,
        "PLATFORM_PRECONDITION_REQUIRED" => StatusCodes.Status428PreconditionRequired,
        "PLATFORM_TENANT_CONTEXT_MISSING" or "PLATFORM_CODE_INVALID" or "PLATFORM_HIERARCHY_INVALID"
            or "PLATFORM_SETTING_VALUE_INVALID" or "PLATFORM_AUDIT_RANGE_INVALID" or "PLATFORM_CURSOR_INVALID"
            or "PLATFORM_PAGE_SIZE_EXCEEDED" or "PLATFORM_DEFAULT_LOCATION_REQUIRED"
            or "MASTERDATA_CODE_INVALID" or "MASTERDATA_TAX_NUMBER_INVALID" or "INVENTORY_STOCK_KEY_INCOMPLETE" => StatusCodes.Status400BadRequest,
        _ => StatusCodes.Status422UnprocessableEntity,
    };
}
