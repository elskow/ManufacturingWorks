using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

public static class QualityModule
{
    public static IServiceCollection AddQualityModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Quality")
            ?? configuration.GetConnectionString("Platform");

        services.AddDbContextPool<QualityDbContext>(options => options.UseNpgsql(connectionString), poolSize: 64);
        services.AddHttpContextAccessor();
        services.AddScoped<InspectionGate>();
        services.AddScoped<IInspectionGate>(provider => provider.GetRequiredService<InspectionGate>());
        services.AddScoped<QualityReferenceReader>();
        services.AddScoped<IQualityReferenceReader>(provider => provider.GetRequiredService<QualityReferenceReader>());
        services.AddScoped<IManufacturingQualityGate, ManufacturingQualityGate>();
        services.AddScoped<IOpenScopeTransactionReader, QualityScopeTransactionReader>();
        services.AddScoped<IAttachmentEntityValidator, QualityAttachmentEntityValidator>();
        services.AddOutboxFeed<QualityDbContext, OutboxMessage>("Quality");
        services.AddScoped<ITenantExportContributor, QualityTenantExportContributor>();

        return services;
    }

    public static IEndpointRouteBuilder MapQualityModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/inspection-plans", InspectionPlanEndpoints.List)
            .Produces<PageView<InspectionPlanView>>()
            .WithPaging();
        group.MapPost("/inspection-plans", InspectionPlanEndpoints.Create)
            .Produces<InspectionPlanView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/inspection-plans/{inspectionPlanId:guid}", InspectionPlanEndpoints.Get)
            .Produces<InspectionPlanView>()
            .WithETag();
        group.MapPost(
            "/inspection-plans/{inspectionPlanId:guid}/revisions",
            InspectionPlanEndpoints.CreateRevision)
            .Produces<InspectionPlanRevisionView>(StatusCodes.Status201Created)
            .WithIfMatch()
            .WithETag();
        group.MapPut(
            "/inspection-plans/{inspectionPlanId:guid}/revisions/{revisionId:guid}",
            InspectionPlanEndpoints.UpdateRevision)
            .Produces<InspectionPlanRevisionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost(
            "/inspection-plans/{inspectionPlanId:guid}/deactivate",
            InspectionPlanEndpoints.Deactivate)
            .Produces<InspectionPlanView>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/inspections", InspectionEndpoints.List)
            .Produces<PageView<InspectionView>>()
            .WithPaging();
        group.MapGet("/inspections/history", InspectionEndpoints.HistoryList)
            .Produces<PageView<InspectionHistoryView>>()
            .WithPaging();
        group.MapGet("/inspections/history/export", InspectionEndpoints.HistoryExport)
            .Produces<string>(StatusCodes.Status200OK, "text/csv");
        group.MapGet("/inspections/source-events", InspectionEndpoints.ListSourceEvents)
            .Produces<PageView<InspectionSourceEventView>>();
        group.MapPost("/inspections", InspectionEndpoints.Create)
            .Produces<InspectionView>()
            .Produces<InspectionView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/inspections/{inspectionId:guid}", InspectionEndpoints.Get)
            .Produces<InspectionView>()
            .WithETag();
        group.MapPost("/inspections/{inspectionId:guid}/results", InspectionEndpoints.RecordResult)
            .Produces<InspectionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost(
            "/inspections/{inspectionId:guid}/results/{resultId:guid}/amend",
            InspectionEndpoints.AmendResult)
            .Produces<InspectionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/inspections/{inspectionId:guid}/reinspect", InspectionEndpoints.Reinspect)
            .Produces<InspectionView>(StatusCodes.Status201Created)
            .WithETag(StatusCodes.Status201Created);
        group.MapPost("/inspections/{inspectionId:guid}/release", DispositionEndpoints.Release)
            .Produces<DispositionView>()
            .WithIdempotencyKey()
            .WithETag();
        group.MapPost("/inspections/{inspectionId:guid}/release/reverse", DispositionEndpoints.ReverseRelease)
            .Produces<DispositionView>()
            .WithIdempotencyKey()
            .WithETag();
        group.MapPost("/inspections/{inspectionId:guid}/certificates", CertificateEndpoints.Create)
            .Produces<CertificateOfAnalysisView>(StatusCodes.Status201Created)
            .WithETag(StatusCodes.Status201Created);
        group.MapGet("/quality/certificates", CertificateEndpoints.List)
            .Produces<PageView<CertificateOfAnalysisView>>()
            .WithPaging();
        group.MapGet("/quality/certificates/{certificateId:guid}", CertificateEndpoints.Get)
            .Produces<CertificateOfAnalysisView>()
            .WithETag();
        group.MapPost("/quality/certificates/{certificateId:guid}/issue", CertificateEndpoints.Issue)
            .Produces<CertificateOfAnalysisView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/quality/certificates/{certificateId:guid}/void", CertificateEndpoints.Void)
            .Produces<CertificateOfAnalysisView>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/quality/certificates/{certificateId:guid}/document", CertificateEndpoints.Document)
            .Produces<string>(StatusCodes.Status200OK, "text/html");

        group.MapGet("/quality/equipment", EquipmentEndpoints.List)
            .Produces<PageView<MeasurementEquipmentView>>()
            .WithPaging();
        group.MapPost("/quality/equipment", EquipmentEndpoints.Create)
            .Produces<MeasurementEquipmentView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/quality/equipment/{equipmentId:guid}", EquipmentEndpoints.Get)
            .Produces<MeasurementEquipmentView>()
            .WithETag();
        group.MapPut("/quality/equipment/{equipmentId:guid}", EquipmentEndpoints.Update)
            .Produces<MeasurementEquipmentView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost(
            "/quality/equipment/{equipmentId:guid}/calibrations",
            EquipmentEndpoints.RecordCalibration)
            .Produces<CalibrationRecordView>(StatusCodes.Status201Created)
            .WithIfMatch()
            .WithETag();
        group.MapGet(
            "/quality/equipment/{equipmentId:guid}/calibrations",
            EquipmentEndpoints.ListCalibrations)
            .Produces<PageView<CalibrationRecordView>>()
            .WithPaging();

        group.MapGet("/quality-reason-codes", QualityReasonCodeEndpoints.List)
            .Produces<PageView<QualityReasonCodeView>>()
            .WithPaging();
        group.MapPost("/quality-reason-codes", QualityReasonCodeEndpoints.Create)
            .Produces<QualityReasonCodeView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/quality-reason-codes/{reasonCodeId:guid}", QualityReasonCodeEndpoints.Get)
            .Produces<QualityReasonCodeView>()
            .WithETag();
        group.MapPut("/quality-reason-codes/{reasonCodeId:guid}", QualityReasonCodeEndpoints.Update)
            .Produces<QualityReasonCodeView>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/nonconformances", NonconformanceEndpoints.List)
            .Produces<PageView<NonconformanceView>>()
            .WithPaging();
        group.MapPost("/nonconformances", NonconformanceEndpoints.Create)
            .Produces<NonconformanceView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/nonconformances/{nonconformanceId:guid}", NonconformanceEndpoints.Get)
            .Produces<NonconformanceView>()
            .WithETag();
        group.MapPut("/nonconformances/{nonconformanceId:guid}", NonconformanceEndpoints.Update)
            .Produces<NonconformanceView>()
            .WithIfMatch()
            .WithETag();
        group.MapPatch("/nonconformances/{nonconformanceId:guid}", NonconformanceEndpoints.Update)
            .Produces<NonconformanceView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost(
            "/nonconformances/{nonconformanceId:guid}/correct",
            NonconformanceEndpoints.Correct)
            .Produces<NonconformanceView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost(
            "/nonconformances/{nonconformanceId:guid}/void",
            NonconformanceEndpoints.Void)
            .Produces<NonconformanceView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost(
            "/nonconformances/{nonconformanceId:guid}/dispositions",
            DispositionEndpoints.Create)
            .Produces<DispositionView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();

        group.MapGet("/corrective-actions", CorrectiveActionEndpoints.List)
            .Produces<PageView<CorrectiveActionView>>()
            .WithPaging();
        group.MapPost("/corrective-actions", CorrectiveActionEndpoints.Create)
            .Produces<CorrectiveActionView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/corrective-actions/{correctiveActionId:guid}", CorrectiveActionEndpoints.Get)
            .Produces<CorrectiveActionView>()
            .WithETag();
        group.MapPut("/corrective-actions/{correctiveActionId:guid}", CorrectiveActionEndpoints.Update)
            .Produces<CorrectiveActionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost(
            "/corrective-actions/{correctiveActionId:guid}/close",
            CorrectiveActionEndpoints.Close)
            .Produces<CorrectiveActionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost(
            "/corrective-actions/{correctiveActionId:guid}/nonconformances",
            CorrectiveActionEndpoints.LinkNonconformance)
            .Produces<CorrectiveActionView>()
            .WithIfMatch()
            .WithETag();
        group.MapDelete(
            "/corrective-actions/{correctiveActionId:guid}/nonconformances",
            CorrectiveActionEndpoints.UnlinkNonconformance)
            .Produces<CorrectiveActionView>()
            .WithIfMatch()
            .WithETag();

        return app;
    }
}
