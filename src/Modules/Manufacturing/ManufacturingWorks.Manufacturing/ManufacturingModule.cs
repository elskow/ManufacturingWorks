using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Manufacturing;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

public static class ManufacturingModule
{
    public static IServiceCollection AddManufacturingModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Manufacturing")
            ?? configuration.GetConnectionString("Platform");

        services.AddDbContextPool<ManufacturingDbContext>(options => options.UseNpgsql(connectionString), poolSize: 64);
        services.AddOutboxFeed<ManufacturingDbContext, OutboxMessage>("Manufacturing");
        services.AddHttpContextAccessor();
        services.Configure<MrpScheduleOptions>(configuration.GetSection("Mrp"));

        if (configuration.GetSection("Mrp").Get<MrpScheduleOptions>()?.Enabled == true)
        {
            services.AddHostedService<ScheduledMrpService>();
        }
        services.AddScoped<IReserveDemandSource, ProductionReserveDemandSource>();
        services.AddScoped<IWipControlFactsReader, WipControlFactsReader>();
        services.AddScoped<IOpenScopeTransactionReader, ManufacturingScopeTransactionReader>();

        return services;
    }

    public static IEndpointRouteBuilder MapManufacturingModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/production-definitions", ProductionDefinitionsEndpoints.List);
        group.MapPost("/production-definitions", ProductionDefinitionsEndpoints.Create);
        group.MapGet("/production-definitions/{productionDefinitionId:guid}", ProductionDefinitionsEndpoints.Get);
        group.MapPost(
            "/production-definitions/{productionDefinitionId:guid}/revisions",
            ProductionDefinitionsEndpoints.CreateRevision);
        group.MapPut(
            "/production-definitions/{productionDefinitionId:guid}/revisions/{revisionId:guid}",
            ProductionDefinitionsEndpoints.UpdateRevision);
        group.MapPost(
            "/production-definitions/{productionDefinitionId:guid}/activate-revision",
            ProductionDefinitionsEndpoints.ActivateRevision);

        group.MapGet("/work-centers", WorkCentersEndpoints.List);
        group.MapPost("/work-centers", WorkCentersEndpoints.Create);
        group.MapGet("/work-centers/{workCenterId:guid}", WorkCentersEndpoints.Get);
        group.MapPost("/work-centers/{workCenterId:guid}/rates", WorkCentersEndpoints.AddRate);
        group.MapPut("/work-centers/{workCenterId:guid}/calendar", WorkCenterCalendarEndpoints.Put);
        group.MapGet("/work-centers/{workCenterId:guid}/calendar", WorkCenterCalendarEndpoints.Get);
        group.MapGet("/capacity", WorkCenterCalendarEndpoints.Capacity);

        group.MapGet("/production-orders", ProductionOrdersEndpoints.List);
        group.MapPost("/production-orders", ProductionOrdersEndpoints.Create);
        group.MapGet("/production-orders/{productionOrderId:guid}", ProductionOrdersEndpoints.Get);
        group.MapPost("/production-orders/{productionOrderId:guid}/plan", ProductionOrderLifecycle.Plan);
        group.MapPost("/production-orders/{productionOrderId:guid}/release", ProductionOrderLifecycle.Release);
        group.MapPost("/production-orders/{productionOrderId:guid}/material-issue", ProductionReportsEndpoints.IssueMaterial);
        group.MapPost("/production-orders/{productionOrderId:guid}/report", ProductionReportsEndpoints.Report);
        group.MapPost("/production-orders/{productionOrderId:guid}/complete", ProductionOrderLifecycle.Complete);
        group.MapPost("/production-orders/{productionOrderId:guid}/close", ProductionOrderLifecycle.Close);
        group.MapPost("/production-orders/{productionOrderId:guid}/hold", ProductionOrderLifecycle.Hold);
        group.MapPost("/production-orders/{productionOrderId:guid}/resume", ProductionOrderLifecycle.Resume);
        group.MapPost("/production-orders/{productionOrderId:guid}/cancel", ProductionOrderLifecycle.Cancel);
        group.MapPost("/production-orders/{productionOrderId:guid}/rework", ProductionOrderLifecycle.Rework);


        group.MapGet("/material-plans", MaterialPlanningEndpoints.List);
        group.MapPost("/material-plans", MaterialPlanningEndpoints.Create);
        group.MapGet("/material-plans/{materialPlanId:guid}", MaterialPlanningEndpoints.Get);
        group.MapPost(
            "/material-plans/{materialPlanId:guid}/purchase-suggestions",
            MaterialPlanningEndpoints.RetryPurchaseSuggestions);
        group.MapPost(
            "/material-plans/{materialPlanId:guid}/planned-orders/{plannedOrderId:guid}/confirm",
            PlannedOrdersEndpoints.Confirm);
        group.MapPost(
            "/material-plans/{materialPlanId:guid}/planned-orders/{plannedOrderId:guid}/ignore",
            PlannedOrdersEndpoints.Ignore);

        return app;
    }
}
