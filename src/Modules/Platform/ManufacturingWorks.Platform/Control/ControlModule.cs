using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Integrations;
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

        group.MapPost("/authorization/check", AuthorizationCheckEndpoint.Handle);
        group.MapGet("/audit-records", AuditRecordQueryEndpoint.Handle);
        group.MapGet("/audit-records/export", AuditExportEndpoint.Handle);
        group.MapGet("/document-series", DocumentSeriesListEndpoint.Handle);
        group.MapPost("/document-series", DocumentSeriesCreateEndpoint.Handle);
        group.MapPatch("/document-series/{documentSeriesId:guid}", DocumentSeriesPatchEndpoint.Handle);
        group.MapGet("/approval-configurations", ApprovalConfigurationEndpoints.List);
        group.MapPost("/approval-configurations", ApprovalConfigurationEndpoints.Create);
        group.MapGet("/approval-bands", ApprovalConfigurationEndpoints.ListBands);
        group.MapPost("/approval-bands", ApprovalConfigurationEndpoints.CreateBand);
        group.MapPost("/attachments", AttachmentEndpoints.Upload);
        group.MapGet("/attachments", AttachmentEndpoints.ListByEntity);
        group.MapGet("/attachments/{attachmentId:guid}", AttachmentEndpoints.Get);
        group.MapGet("/attachments/{attachmentId:guid}/content", AttachmentEndpoints.Content);
        group.MapGet("/tenant-settings", TenantSettingsEndpoints.Get);
        group.MapPatch("/tenant-settings", TenantSettingsEndpoints.Patch);
        group.MapGet("/webhooks", WebhookSubscriptionEndpoints.List);
        group.MapGet("/webhooks/events", WebhookSubscriptionEndpoints.Events);
        group.MapPost("/webhooks", WebhookSubscriptionEndpoints.Create);
        group.MapPatch("/webhooks/{webhookId:guid}", WebhookSubscriptionEndpoints.Patch);
        group.MapPost("/webhooks/{webhookId:guid}/rotate-secret", WebhookSubscriptionEndpoints.RotateSecret);
        group.MapPost("/webhooks/{webhookId:guid}/test", WebhookSubscriptionEndpoints.Test);
        group.MapGet("/webhooks/{webhookId:guid}/deliveries", WebhookDeliveryEndpoints.List);
        group.MapPost("/webhook-deliveries/{deliveryId:guid}/retry", WebhookDeliveryEndpoints.Retry);

        return app;
    }
}
