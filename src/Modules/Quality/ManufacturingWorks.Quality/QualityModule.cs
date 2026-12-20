using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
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
        services.AddScoped<IOpenScopeTransactionReader, QualityScopeTransactionReader>();
        services.AddOutboxFeed<QualityDbContext, OutboxMessage>("Quality");

        return services;
    }

    public static IEndpointRouteBuilder MapQualityModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/inspection-plans", InspectionPlanEndpoints.List);
        group.MapPost("/inspection-plans", InspectionPlanEndpoints.Create);
        group.MapGet("/inspection-plans/{inspectionPlanId:guid}", InspectionPlanEndpoints.Get);
        group.MapPost(
            "/inspection-plans/{inspectionPlanId:guid}/revisions",
            InspectionPlanEndpoints.CreateRevision);
        group.MapPut(
            "/inspection-plans/{inspectionPlanId:guid}/revisions/{revisionId:guid}",
            InspectionPlanEndpoints.UpdateRevision);
        group.MapPost(
            "/inspection-plans/{inspectionPlanId:guid}/deactivate",
            InspectionPlanEndpoints.Deactivate);

        group.MapGet("/inspections", InspectionEndpoints.List);
        group.MapGet("/inspections/history", InspectionEndpoints.HistoryList);
        group.MapGet("/inspections/history/export", InspectionEndpoints.HistoryExport);
        group.MapGet("/inspections/source-events", InspectionEndpoints.ListSourceEvents);
        group.MapPost("/inspections", InspectionEndpoints.Create);
        group.MapGet("/inspections/{inspectionId:guid}", InspectionEndpoints.Get);
        group.MapPost("/inspections/{inspectionId:guid}/results", InspectionEndpoints.RecordResult);
        group.MapPost("/inspections/{inspectionId:guid}/release", DispositionEndpoints.Release);
        group.MapPost("/inspections/{inspectionId:guid}/release/reverse", DispositionEndpoints.ReverseRelease);

        group.MapGet("/quality-reason-codes", QualityReasonCodeEndpoints.List);
        group.MapPost("/quality-reason-codes", QualityReasonCodeEndpoints.Create);
        group.MapGet("/quality-reason-codes/{reasonCodeId:guid}", QualityReasonCodeEndpoints.Get);
        group.MapPut("/quality-reason-codes/{reasonCodeId:guid}", QualityReasonCodeEndpoints.Update);
        group.MapGet("/nonconformances", NonconformanceEndpoints.List);
        group.MapPost("/nonconformances", NonconformanceEndpoints.Create);
        group.MapPost(
            "/nonconformances/{nonconformanceId:guid}/correct",
            NonconformanceEndpoints.Correct);
        group.MapPost(
            "/nonconformances/{nonconformanceId:guid}/dispositions",
            DispositionEndpoints.Create);

        group.MapGet("/corrective-actions", CorrectiveActionEndpoints.List);
        group.MapPost("/corrective-actions", CorrectiveActionEndpoints.Create);
        group.MapGet("/corrective-actions/{correctiveActionId:guid}", CorrectiveActionEndpoints.Get);
        group.MapPut("/corrective-actions/{correctiveActionId:guid}", CorrectiveActionEndpoints.Update);
        group.MapPost(
            "/corrective-actions/{correctiveActionId:guid}/close",
            CorrectiveActionEndpoints.Close);

        return app;
    }
}
