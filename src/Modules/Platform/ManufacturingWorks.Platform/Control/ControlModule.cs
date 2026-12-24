using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Importing;
using ManufacturingWorks.Platform.Integrations;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Platform.Control;

public static class ControlModule
{
    public static IServiceCollection AddControlModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<IDocumentNumbering, DocumentNumbering>();
        services.AddScoped<IAuditTrail, AuditTrail>();
        services.AddScoped<PermissionEvaluator>();
        services.AddScoped<IPermissionEvaluator>(provider => provider.GetRequiredService<PermissionEvaluator>());
        services.AddScoped<IScopeAuthorizer>(provider => provider.GetRequiredService<PermissionEvaluator>());
        services.AddScoped<IApprovalWorkflow, ApprovalWorkflow>();

        return services;
    }

    public static IEndpointRouteBuilder MapControlModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapPost("/authorization/check", AuthorizationCheckEndpoint.Handle)
            .Produces<AuthorizationDecisionResponse>();
        group.MapGet("/audit-records", AuditRecordQueryEndpoint.Handle)
            .Produces<AuditRecordPage>()
            .WithPaging();
        group.MapGet("/audit-records/export", AuditExportEndpoint.Handle)
            .Produces<string>(StatusCodes.Status200OK, "text/csv");
        group.MapGet("/document-series", DocumentSeriesListEndpoint.Handle)
            .Produces<DocumentSeriesPage>()
            .WithPaging();
        group.MapPost("/document-series", DocumentSeriesCreateEndpoint.Handle)
            .Produces<DocumentSeriesResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPatch("/document-series/{documentSeriesId:guid}", DocumentSeriesPatchEndpoint.Handle)
            .Produces<DocumentSeriesResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/approval-configurations", ApprovalConfigurationEndpoints.List)
            .Produces<ApprovalConfigurationPage>()
            .WithPaging();
        group.MapPost("/approval-configurations", ApprovalConfigurationEndpoints.Create)
            .Produces<ApprovalConfigurationResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/approval-bands", ApprovalConfigurationEndpoints.ListBands)
            .Produces<ApprovalConfigurationEndpoints.ApprovalBandPage>()
            .WithPaging();
        group.MapPost("/approval-bands", ApprovalConfigurationEndpoints.CreateBand)
            .Produces<ApprovalConfigurationEndpoints.ApprovalBandResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/approval-instances", ApprovalInstanceEndpoints.List)
            .Produces<ApprovalInstancePageResponse>()
            .WithPaging()
            .WithQueryParameter("status")
            .WithQueryParameter("documentType")
            .WithQueryParameter("legalEntityId", format: "uuid")
            .WithQueryParameter("documentId", format: "uuid");
        group.MapGet("/approval-instances/{instanceId:guid}", ApprovalInstanceEndpoints.Get)
            .Produces<ApprovalInstanceSnapshot>()
            .WithETag();
        group.MapPost("/approval-instances/{instanceId:guid}/approve", ApprovalInstanceEndpoints.Approve)
            .Produces<ApprovalInstanceSnapshot>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/approval-instances/{instanceId:guid}/reject", ApprovalInstanceEndpoints.Reject)
            .Produces<ApprovalInstanceSnapshot>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/attachments", AttachmentEndpoints.Upload)
            .Produces<AttachmentEndpoints.AttachmentView>(StatusCodes.Status201Created);
        group.MapGet("/attachments", AttachmentEndpoints.ListByEntity)
            .Produces<PageView<AttachmentEndpoints.AttachmentView>>()
            .WithPaging()
            .WithQueryParameter("entityType", required: true)
            .WithQueryParameter("entityId", required: true, format: "uuid")
            .WithQueryParameter("tenantId", format: "uuid");
        group.MapGet("/attachments/{attachmentId:guid}", AttachmentEndpoints.Get)
            .Produces<AttachmentEndpoints.AttachmentView>();
        group.MapGet("/attachments/{attachmentId:guid}/content", AttachmentEndpoints.Content)
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream");
        group.MapDelete("/attachments/{attachmentId:guid}", AttachmentEndpoints.Delete)
            .Produces(StatusCodes.Status204NoContent);
        group.MapGet("/imports/kinds", ImportEndpoints.Kinds)
            .Produces<IReadOnlyList<ImportKindView>>();
        group.MapPost("/imports/{kind}/preview", ImportEndpoints.Preview)
            .Produces<ImportPreviewResponse>(StatusCodes.Status201Created)
            .WithQueryParameter("legalEntityId", format: "uuid");
        group.MapGet("/imports/{jobId:guid}", ImportEndpoints.Get)
            .Produces<ImportJobResponse>();
        group.MapPost("/imports/{jobId:guid}/commit", ImportEndpoints.Commit)
            .Produces<ImportCommitResponse>()
            .WithIdempotencyKey();
        group.MapGet("/tenant-exports/archive", TenantExportEndpoint.Export)
            .Produces<byte[]>(StatusCodes.Status200OK, "application/zip")
            .WithQueryParameter("tenantId", format: "uuid");
        group.MapGet("/tenant-settings", TenantSettingsEndpoints.Get)
            .Produces<TenantSettingsEndpoints.SettingsView>()
            .WithETag();
        group.MapPatch("/tenant-settings", TenantSettingsEndpoints.Patch)
            .Produces<TenantSettingsEndpoints.SettingsView>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/webhooks", WebhookSubscriptionEndpoints.List)
            .Produces<WebhookSubscriptionView[]>();
        group.MapGet("/webhooks/events", WebhookSubscriptionEndpoints.Events)
            .Produces<IReadOnlyList<WebhookEventModule>>();
        group.MapPost("/webhooks", WebhookSubscriptionEndpoints.Create)
            .Produces<WebhookCreatedView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPatch("/webhooks/{webhookId:guid}", WebhookSubscriptionEndpoints.Patch)
            .Produces<WebhookSubscriptionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/webhooks/{webhookId:guid}/rotate-secret", WebhookSubscriptionEndpoints.RotateSecret)
            .Produces<WebhookSecretView>()
            .WithETag();
        group.MapPost("/webhooks/{webhookId:guid}/test", WebhookSubscriptionEndpoints.Test)
            .Produces<WebhookTestView>();
        group.MapPost("/webhooks/{webhookId:guid}/sandbox", WebhookSubscriptionEndpoints.Sandbox)
            .Produces<WebhookTestView>();
        group.MapGet("/webhooks/{webhookId:guid}/deliveries", WebhookDeliveryEndpoints.List)
            .Produces<WebhookDeliveryView[]>()
            .WithLimit()
            .WithQueryParameter("status");
        group.MapPost("/webhook-deliveries/{deliveryId:guid}/retry", WebhookDeliveryEndpoints.Retry)
            .Produces<WebhookDeliveryView>();
        group.MapPost("/webhook-deliveries/{deliveryId:guid}/replay", WebhookDeliveryEndpoints.Replay)
            .Produces<WebhookDeliveryView>(StatusCodes.Status201Created);

        group.MapGet("/integration/external-references", IntegrationExternalReferenceEndpoints.List)
            .Produces<PageView<IntegrationExternalReferenceView>>()
            .WithPaging()
            .WithQueryParameter("module")
            .WithQueryParameter("entityType")
            .WithQueryParameter("entityId", format: "uuid")
            .WithQueryParameter("externalSystem")
            .WithQueryParameter("externalId");
        group.MapGet("/integration/external-references/resolve", IntegrationExternalReferenceEndpoints.Resolve)
            .Produces<IntegrationExternalReferenceView>()
            .WithETag()
            .WithQueryParameter("externalSystem", required: true)
            .WithQueryParameter("entityType", required: true)
            .WithQueryParameter("externalId", required: true)
            .WithQueryParameter("module");
        group.MapGet("/integration/external-references/{referenceId:guid}", IntegrationExternalReferenceEndpoints.Get)
            .Produces<IntegrationExternalReferenceView>()
            .WithETag();
        group.MapPost("/integration/external-references", IntegrationExternalReferenceEndpoints.Upsert)
            .Produces<IntegrationExternalReferenceView>()
            .WithETag();

        group.MapPost("/integration/inbox", IntegrationInboxEndpoints.Receive)
            .Produces<IntegrationInboxReceiptView>(StatusCodes.Status201Created)
            .Produces<IntegrationInboxReceiptView>()
            .WithETag();
        group.MapGet("/integration/inbox", IntegrationInboxEndpoints.List)
            .Produces<PageView<IntegrationInboxMessageView>>()
            .WithPaging()
            .WithQueryParameter("source")
            .WithQueryParameter("status")
            .WithQueryParameter("externalId")
            .WithQueryParameter("idempotencyKey")
            .WithQueryParameter("from")
            .WithQueryParameter("to");
        group.MapGet("/integration/inbox/{messageId:guid}", IntegrationInboxEndpoints.Get)
            .Produces<IntegrationInboxMessageView>()
            .WithETag();
        group.MapGet("/integration/logs", IntegrationLogsEndpoint.List)
            .Produces<PageView<IntegrationLogEntry>>()
            .WithPaging()
            .WithQueryParameter("source")
            .WithQueryParameter("status")
            .WithQueryParameter("from")
            .WithQueryParameter("to");

        group.MapGet("/service-accounts", ServiceAccountEndpoints.List)
            .Produces<PageView<ServiceAccountView>>()
            .WithPaging();
        group.MapPost("/service-accounts", ServiceAccountEndpoints.Create)
            .Produces<ServiceAccountView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/service-accounts/{serviceAccountId:guid}", ServiceAccountEndpoints.Get)
            .Produces<ServiceAccountView>()
            .WithETag();
        group.MapPatch("/service-accounts/{serviceAccountId:guid}", ServiceAccountEndpoints.Patch)
            .Produces<ServiceAccountView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/service-accounts/{serviceAccountId:guid}/revoke", ServiceAccountEndpoints.Revoke)
            .Produces<ServiceAccountView>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/service-accounts/{serviceAccountId:guid}/api-keys", ServiceAccountEndpoints.ListKeys)
            .Produces<PageView<ApiKeyView>>()
            .WithPaging();
        group.MapPost("/service-accounts/{serviceAccountId:guid}/api-keys", ServiceAccountEndpoints.CreateKey)
            .Produces<ApiKeyCreatedView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPost("/service-accounts/{serviceAccountId:guid}/api-keys/{apiKeyId:guid}/revoke", ServiceAccountEndpoints.RevokeKey)
            .Produces<ApiKeyView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/service-accounts/{serviceAccountId:guid}/api-keys/{apiKeyId:guid}/rotate", ServiceAccountEndpoints.RotateKey)
            .Produces<ApiKeyRotatedView>()
            .WithIfMatch()
            .WithETag();

        return app;
    }
}
