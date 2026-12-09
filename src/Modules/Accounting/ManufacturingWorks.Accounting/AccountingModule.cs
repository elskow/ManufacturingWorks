using ManufacturingWorks.Contracts.Accounting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Accounting;

public static class AccountingModule
{
    public static IServiceCollection AddAccountingModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Accounting")
            ?? configuration.GetConnectionString("Platform");

        services.AddDbContext<AccountingDbContext>(options => options.UseNpgsql(connectionString));
        services.AddHttpContextAccessor();
        services.AddScoped<AccountingPosting>();
        services.AddScoped<IAccountingPosting>(provider => provider.GetRequiredService<AccountingPosting>());

        return services;
    }

    public static IEndpointRouteBuilder MapAccountingModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/accounts", AccountsEndpoints.List);
        group.MapPost("/accounts", AccountsEndpoints.Create);
        group.MapGet("/accounts/{accountId:guid}", AccountsEndpoints.Get);
        group.MapPatch("/accounts/{accountId:guid}", AccountsEndpoints.Update);

        group.MapGet("/posting-rules", PostingRulesEndpoints.List);
        group.MapPost("/posting-rules", PostingRulesEndpoints.Create);
        group.MapPost("/posting-rules/{postingRuleId:guid}/versions", PostingRulesEndpoints.CreateVersion);

        group.MapGet("/journal-entries", JournalEntriesEndpoints.List);
        group.MapPost("/journal-entries", JournalEntriesEndpoints.Create);
        group.MapGet("/journal-entries/{journalEntryId:guid}", JournalEntriesEndpoints.Get);
        group.MapPost("/journal-entries/{journalEntryId:guid}/post", JournalEntriesEndpoints.Post);
        group.MapPost("/journal-entries/{journalEntryId:guid}/reverse", JournalEntriesEndpoints.Reverse);

        group.MapGet("/fiscal-periods", FiscalPeriodsEndpoints.List);
        group.MapPost("/fiscal-periods", FiscalPeriodsEndpoints.Create);
        group.MapPost("/fiscal-periods/{fiscalPeriodId:guid}/close", FiscalPeriodsEndpoints.Close);
        group.MapPost("/fiscal-periods/{fiscalPeriodId:guid}/reopen", FiscalPeriodsEndpoints.Reopen);

        return app;
    }
}
