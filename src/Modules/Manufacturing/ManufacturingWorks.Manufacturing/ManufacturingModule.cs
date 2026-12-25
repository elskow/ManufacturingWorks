using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Manufacturing;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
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
        services.AddScoped<IReworkProductionOrderCreator, ReworkProductionOrderCreator>();
        services.AddScoped<IWipControlFactsReader, WipControlFactsReader>();
        services.AddScoped<IOpenScopeTransactionReader, ManufacturingScopeTransactionReader>();
        services.AddScoped<IAttachmentEntityValidator, ManufacturingAttachmentEntityValidator>();
        services.AddScoped<IBulkImportHandler, BomImportHandler>();
        services.AddScoped<ITenantExportContributor, ManufacturingTenantExportContributor>();

        return services;
    }

    public static IEndpointRouteBuilder MapManufacturingModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/production-definitions", ProductionDefinitionsEndpoints.List)
            .Produces<PageView<ProductionDefinitionView>>()
            .WithPaging();
        group.MapPost("/production-definitions", ProductionDefinitionsEndpoints.Create)
            .Produces<ProductionDefinitionView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/production-definitions/{productionDefinitionId:guid}", ProductionDefinitionsEndpoints.Get)
            .Produces<ProductionDefinitionView>()
            .WithETag();
        group.MapPut("/production-definitions/{productionDefinitionId:guid}", ProductionDefinitionsEndpoints.UpdateMetadata)
            .Produces<ProductionDefinitionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPatch("/production-definitions/{productionDefinitionId:guid}", ProductionDefinitionsEndpoints.UpdateMetadata)
            .Produces<ProductionDefinitionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/production-definitions/{productionDefinitionId:guid}/deactivate", ProductionDefinitionsEndpoints.Deactivate)
            .Produces<ProductionDefinitionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/production-definitions/{productionDefinitionId:guid}/reactivate", ProductionDefinitionsEndpoints.Reactivate)
            .Produces<ProductionDefinitionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost(
            "/production-definitions/{productionDefinitionId:guid}/revisions",
            ProductionDefinitionsEndpoints.CreateRevision)
            .Produces<ProductionDefinitionRevisionView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPut(
            "/production-definitions/{productionDefinitionId:guid}/revisions/{revisionId:guid}",
            ProductionDefinitionsEndpoints.UpdateRevision)
            .Produces<ProductionDefinitionRevisionView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost(
            "/production-definitions/{productionDefinitionId:guid}/activate-revision",
            ProductionDefinitionsEndpoints.ActivateRevision)
            .Produces<ProductionDefinitionView>()
            .WithETag();
        group.MapGet(
            "/production-definitions/{productionDefinitionId:guid}/revisions/{revisionId:guid}/cost-rollup",
            ProductionDefinitionsEndpoints.CostRollup)
            .Produces<ProductionCostRollupView>(StatusCodes.Status200OK)
            .WithQueryParameter("quantity", type: "number")
            .WithQueryParameter("legalEntityId", format: "uuid")
            .WithQueryParameter("asOf", format: "date");

        group.MapGet("/work-centers", WorkCentersEndpoints.List)
            .Produces<PageView<WorkCenterView>>()
            .WithPaging();
        group.MapPost("/work-centers", WorkCentersEndpoints.Create)
            .Produces<WorkCenterView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/work-centers/{workCenterId:guid}", WorkCentersEndpoints.Get)
            .Produces<WorkCenterView>()
            .WithETag();
        group.MapPut("/work-centers/{workCenterId:guid}", WorkCentersEndpoints.Update)
            .Produces<WorkCenterView>()
            .WithIfMatch()
            .WithETag();
        group.MapDelete("/work-centers/{workCenterId:guid}", WorkCentersEndpoints.Delete)
            .Produces(StatusCodes.Status204NoContent)
            .WithIfMatch()
            .WithETag();
        group.MapPost("/work-centers/{workCenterId:guid}/deactivate", WorkCentersEndpoints.Deactivate)
            .Produces<WorkCenterView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/work-centers/{workCenterId:guid}/reactivate", WorkCentersEndpoints.Reactivate)
            .Produces<WorkCenterView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/work-centers/{workCenterId:guid}/rates", WorkCentersEndpoints.AddRate)
            .Produces<WorkCenterView>()
            .WithIfMatch()
            .WithETag();
        group.MapPut("/work-centers/{workCenterId:guid}/rates/{rateId:guid}", WorkCentersEndpoints.UpdateRate)
            .Produces<WorkCenterView>()
            .WithIfMatch()
            .WithETag();
        group.MapDelete("/work-centers/{workCenterId:guid}/rates/{rateId:guid}", WorkCentersEndpoints.DeleteRate)
            .Produces(StatusCodes.Status204NoContent)
            .WithIfMatch()
            .WithETag();
        group.MapPut("/work-centers/{workCenterId:guid}/calendar", WorkCenterCalendarEndpoints.Put)
            .Produces<WorkCenterCalendarView>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/work-centers/{workCenterId:guid}/calendar", WorkCenterCalendarEndpoints.Get)
            .Produces<WorkCenterCalendarRangeView>();
        group.MapPut("/work-centers/{workCenterId:guid}/calendar/days/{dayOfWeek:int}", WorkCenterCalendarEndpoints.SetDay)
            .Produces<WorkCenterCalendarView>()
            .WithIfMatch()
            .WithETag();
        group.MapDelete("/work-centers/{workCenterId:guid}/calendar/days/{dayOfWeek:int}", WorkCenterCalendarEndpoints.DeleteDay)
            .Produces<WorkCenterCalendarView>()
            .WithIfMatch()
            .WithETag();
        group.MapPut("/work-centers/{workCenterId:guid}/calendar/exceptions/{date}", WorkCenterCalendarEndpoints.SetException)
            .Produces<WorkCenterCalendarView>()
            .WithIfMatch()
            .WithETag();
        group.MapDelete("/work-centers/{workCenterId:guid}/calendar/exceptions/{date}", WorkCenterCalendarEndpoints.DeleteException)
            .Produces<WorkCenterCalendarView>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/work-centers/{workCenterId:guid}/capacity", WorkCenterCapacityEndpoints.Get)
            .Produces<WorkCenterCapacityView>();
        group.MapGet("/manufacturing/work-centers/{workCenterId:guid}/capacity", WorkCenterCapacityEndpoints.Get)
            .Produces<WorkCenterCapacityView>();
        group.MapGet("/capacity", WorkCenterCalendarEndpoints.Capacity)
            .Produces<CapacityReportView>();

        group.MapGet("/production-orders", ProductionOrdersEndpoints.List)
            .Produces<PageView<ProductionOrderView>>()
            .WithPaging();
        group.MapPost("/production-orders", ProductionOrdersEndpoints.Create)
            .Produces<ProductionOrderView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/production-orders/{productionOrderId:guid}", ProductionOrdersEndpoints.Get)
            .Produces<ProductionOrderView>()
            .WithETag();
        group.MapPost("/production-orders/{productionOrderId:guid}/reschedule", ProductionOrderLifecycle.Reschedule)
            .Produces<ProductionOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/production-orders/{productionOrderId:guid}/plan", ProductionOrderLifecycle.Plan)
            .Produces<ProductionOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/production-orders/{productionOrderId:guid}/release", ProductionOrderLifecycle.Release)
            .Produces<ProductionOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/production-orders/{productionOrderId:guid}/material-issue", ProductionReportsEndpoints.IssueMaterial)
            .Produces<ProductionReportView>()
            .Produces<ProductionReportView>(StatusCodes.Status201Created)
            .WithIdempotencyKey()
            .WithIfMatch()
            .WithETag(StatusCodes.Status201Created);
        group.MapPost("/production-orders/{productionOrderId:guid}/report", ProductionReportsEndpoints.Report)
            .Produces<ProductionReportView>()
            .Produces<ProductionReportView>(StatusCodes.Status201Created)
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapGet("/production-orders/{productionOrderId:guid}/reports", ProductionReportsEndpoints.ListReports)
            .Produces<PageView<ProductionReportView>>()
            .WithPaging();
        group.MapPost(
            "/production-orders/{productionOrderId:guid}/reports/{reportId:guid}/reverse",
            ProductionReportReversalEndpoints.Reverse)
            .Produces<ProductionReportReversalView>()
            .WithIdempotencyKey()
            .WithIfMatch()
            .WithETag();
        group.MapGet(
            "/production-orders/{productionOrderId:guid}/reports/reversals",
            ProductionReportReversalEndpoints.List)
            .Produces<PageView<ProductionReportReversalView>>()
            .WithPaging();
        group.MapPost(
            "/production-orders/{productionOrderId:guid}/material-returns",
            MaterialReturnsEndpoints.Create)
            .Produces<MaterialReturnView>()
            .Produces<MaterialReturnView>(StatusCodes.Status201Created)
            .WithIdempotencyKey()
            .WithIfMatch()
            .WithETag(StatusCodes.Status201Created);
        group.MapGet(
            "/production-orders/{productionOrderId:guid}/material-returns",
            MaterialReturnsEndpoints.List)
            .Produces<PageView<MaterialReturnView>>()
            .WithPaging();
        group.MapGet("/production-orders/{productionOrderId:guid}/scrap", ProductionReportsEndpoints.ListScrap)
            .Produces<PageView<ScrapHistoryView>>()
            .WithPaging();
        group.MapPost("/production-orders/{productionOrderId:guid}/complete", ProductionOrderLifecycle.Complete)
            .Produces<ProductionOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/production-orders/{productionOrderId:guid}/close", ProductionOrderLifecycle.Close)
            .Produces<ProductionOrderView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        group.MapPost("/production-orders/{productionOrderId:guid}/short-close", ProductionOrderLifecycle.ShortClose)
            .Produces<ProductionOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/production-orders/{productionOrderId:guid}/hold", ProductionOrderLifecycle.Hold)
            .Produces<ProductionOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/production-orders/{productionOrderId:guid}/resume", ProductionOrderLifecycle.Resume)
            .Produces<ProductionOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/production-orders/{productionOrderId:guid}/cancel", ProductionOrderLifecycle.Cancel)
            .Produces<ProductionOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/production-orders/{productionOrderId:guid}/rework", ProductionOrderLifecycle.Rework)
            .Produces<ProductionOrderView>(StatusCodes.Status201Created)
            .WithETag();

        group.MapGet("/material-plans", MaterialPlanningEndpoints.List)
            .Produces<PageView<MaterialPlanView>>()
            .WithPaging();
        group.MapPost("/material-plans", MaterialPlanningEndpoints.Create)
            .Produces<MaterialPlanView>()
            .Produces<MaterialPlanView>(StatusCodes.Status201Created)
            .WithETag(StatusCodes.Status201Created);
        group.MapGet("/material-plans/{materialPlanId:guid}", MaterialPlanningEndpoints.Get)
            .Produces<MaterialPlanView>();
        group.MapPost(
            "/material-plans/{materialPlanId:guid}/purchase-suggestions",
            MaterialPlanningEndpoints.RetryPurchaseSuggestions)
            .Produces<MaterialPlanView>();
        group.MapPost(
            "/material-plans/{materialPlanId:guid}/planned-orders/{plannedOrderId:guid}/confirm",
            PlannedOrdersEndpoints.Confirm)
            .Produces<PlannedOrderView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost(
            "/material-plans/{materialPlanId:guid}/planned-orders/{plannedOrderId:guid}/ignore",
            PlannedOrdersEndpoints.Ignore)
            .Produces<PlannedOrderView>()
            .WithIfMatch()
            .WithETag();

        return app;
    }
}
