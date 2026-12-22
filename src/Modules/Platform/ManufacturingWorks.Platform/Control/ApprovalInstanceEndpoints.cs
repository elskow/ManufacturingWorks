using System.Globalization;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace ManufacturingWorks.Platform.Control;

public sealed record ApprovalInstanceDecisionRequest(string? Reason);

public sealed record ApprovalInstancePageResponse(
    IReadOnlyList<ApprovalInstanceSnapshot> Items,
    PageMetaView Page);

public static class ApprovalInstanceEndpoints
{
    public static async Task<IResult> List(
        IApprovalWorkflow approvalWorkflow,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var limit = httpContext.Request.Limit();
        var query = httpContext.Request.Query;
        var status = NullIfWhiteSpace(query["status"].ToString());
        var documentType = NullIfWhiteSpace(query["documentType"].ToString());
        var legalEntityId = OptionalGuid(query["legalEntityId"].ToString(), "legalEntityId");
        var documentId = OptionalGuid(query["documentId"].ToString(), "documentId");
        var cursor = DecodeCursor(query["cursor"].ToString());
        var page = await approvalWorkflow.List(
            new ApprovalInstanceFilter(
                status,
                documentType,
                legalEntityId,
                documentId,
                cursor?.CreatedAt,
                cursor?.Id,
                limit),
            cancellationToken);
        var nextCursor = page.HasMore && page.Items.Count > 0
            ? EncodeCursor(page.Items[^1].CreatedAt, page.Items[^1].InstanceId)
            : null;

        return Results.Ok(new ApprovalInstancePageResponse(
            page.Items,
            new PageMetaView(nextCursor, page.HasMore)));
    }

    public static async Task<IResult> Get(
        Guid instanceId,
        IApprovalWorkflow approvalWorkflow,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var instance = await approvalWorkflow.GetVisible(instanceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No approval instance matches the identifier.");
        httpContext.SetVersionHeader(instance.Version);
        return Results.Ok(instance);
    }

    public static async Task<IResult> Approve(
        Guid instanceId,
        ApprovalInstanceDecisionRequest? body,
        IApprovalWorkflow approvalWorkflow,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var current = await approvalWorkflow.GetVisible(instanceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No approval instance matches the identifier.");
        var version = httpContext.Request.RequireVersion(current.Version);
        var updated = await approvalWorkflow.Approve(instanceId, body?.Reason, cancellationToken, version);
        httpContext.SetVersionHeader(updated.Version);
        return Results.Ok(updated);
    }

    public static async Task<IResult> Reject(
        Guid instanceId,
        ApprovalInstanceDecisionRequest? body,
        IApprovalWorkflow approvalWorkflow,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var current = await approvalWorkflow.GetVisible(instanceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No approval instance matches the identifier.");
        var version = httpContext.Request.RequireVersion(current.Version);
        var updated = await approvalWorkflow.Reject(instanceId, body?.Reason ?? "", cancellationToken, version);
        httpContext.SetVersionHeader(updated.Version);
        return Results.Ok(updated);
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Guid? OptionalGuid(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (Guid.TryParse(raw, out var value))
        {
            return value;
        }

        throw new Rejection(
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
            $"{field} must be a UUID.",
            new Dictionary<string, string> { [field] = "A UUID." });
    }

    private static string EncodeCursor(DateTimeOffset createdAt, Guid id)
    {
        var payload = FormattableString.Invariant($"{createdAt.UtcTicks}:{id:N}");
        return WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(payload));
    }

    private static (DateTimeOffset CreatedAt, Guid Id)? DecodeCursor(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            var payload = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(raw));
            var parts = payload.Split(':');

            if (parts.Length == 2
                && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                && Guid.TryParseExact(parts[1], "N", out var id))
            {
                return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
            }
        }
        catch (Exception exception) when (exception is FormatException or ArgumentOutOfRangeException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CURSOR_INVALID, "The cursor is not valid for this collection.");
        }

        throw new Rejection(RejectionCodes.PLATFORM_CURSOR_INVALID, "The cursor is not valid for this collection.");
    }
}
