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
        "PLATFORM_RESOURCE_NOT_FOUND" => StatusCodes.Status404NotFound,
        "PLATFORM_SESSION_EXPIRED" or "PLATFORM_SESSION_REVOKED" or "PLATFORM_CREDENTIALS_INVALID"
            or "PLATFORM_MFA_REQUIRED" or "PLATFORM_ACCOUNT_LOCKED" or "PLATFORM_AUTHENTICATION_LOCKED" => StatusCodes.Status401Unauthorized,
        "PLATFORM_PERMISSION_DENIED" or "PLATFORM_SCOPE_FORBIDDEN" or "PLATFORM_ACCESS_DENIED" => StatusCodes.Status403Forbidden,
        "PLATFORM_CONCURRENCY_CONFLICT" or "PLATFORM_MEMBERSHIP_SELECTION_REQUIRED" => StatusCodes.Status409Conflict,
        "PLATFORM_TENANT_CONTEXT_MISSING" => StatusCodes.Status400BadRequest,
        _ => StatusCodes.Status422UnprocessableEntity,
    };
}
