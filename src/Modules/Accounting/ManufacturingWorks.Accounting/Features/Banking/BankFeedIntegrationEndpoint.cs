using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Accounting;

internal sealed record InboundBankStatementRequest(
    string? ExternalSystem,
    string? ExternalId,
    Guid LegalEntityId,
    string? BankAccountCode,
    string? Currency,
    MoneyPayload? OpeningBalance,
    MoneyPayload? ClosingBalance,
    List<BankStatementLineRequest>? Lines);

internal static partial class BankStatementsEndpoints
{
    private static readonly JsonSerializerOptions IntegrationJson = new(JsonSerializerDefaults.Web);

    internal static async Task<IResult> Intake(
        InboundBankStatementRequest body,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        IInboundIntegrationInbox inbox,
        IExternalReferenceRegistry references,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = httpContext.Request.IdempotencyKey();

        if (string.IsNullOrWhiteSpace(body.ExternalSystem) || string.IsNullOrWhiteSpace(body.ExternalId))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_INTEGRATION_INBOX_INVALID,
                "An inbound bank statement requires externalSystem and externalId.",
                new Dictionary<string, string>
                {
                    ["externalSystem"] = "Required.",
                    ["externalId"] = "Required.",
                });
        }

        var payload = JsonSerializer.Serialize(body, IntegrationJson);
        var receipt = await inbox.ReceiveAsync(
            new InboundIntegrationRequest(
                tenantId,
                body.ExternalSystem,
                body.ExternalId,
                idempotencyKey,
                payload),
            cancellationToken);

        if (receipt.Duplicate)
        {
            if (receipt.Status == "processed" && receipt.ResponseJson is not null)
            {
                httpContext.Response.Headers["X-Integration-Replay"] = "true";
                return Results.Content(receipt.ResponseJson, "application/json");
            }

            throw new Rejection(
                RejectionCodes.PLATFORM_INTEGRATION_INBOX_CONFLICT,
                receipt.Status == "failed"
                    ? "The prior delivery failed; correct the payload and submit with a new external identifier and idempotency key."
                    : "The prior delivery is still processing.");
        }

        try
        {
            var (statement, lines) = await CreateCoreAsync(
                database,
                scopeAuthorizer,
                legalEntities,
                auditTrail,
                principal,
                httpContext,
                new BankStatementCreateRequest(
                    body.LegalEntityId,
                    body.BankAccountCode,
                    body.Currency,
                    body.OpeningBalance,
                    body.ClosingBalance,
                    body.Lines),
                cancellationToken);
            var view = StatementView(statement, lines);

            await references.UpsertAsync(
                tenantId,
                "accounting",
                nameof(BankStatement),
                statement.Id,
                body.ExternalSystem,
                body.ExternalId,
                cancellationToken);

            await inbox.MarkProcessedAsync(
                tenantId,
                receipt.Id,
                JsonSerializer.Serialize(view, IntegrationJson),
                cancellationToken);

            httpContext.SetVersionHeader(statement.Version);

            return Results.Created(
                $"/api/v1/bank-statements/{statement.Id}",
                view);
        }
        catch (Rejection rejection)
        {
            await inbox.MarkFailedAsync(
                tenantId,
                receipt.Id,
                $"{rejection.Code}: {rejection.Message}",
                cancellationToken);
            throw;
        }
    }
}
