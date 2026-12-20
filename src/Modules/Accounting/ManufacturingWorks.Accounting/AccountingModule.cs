using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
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

        services.AddDbContextPool<AccountingDbContext>(options => options.UseNpgsql(connectionString), poolSize: 64);
        services.AddOutboxFeed<AccountingDbContext, OutboxMessage>("Accounting");
        services.AddHttpContextAccessor();
        services.AddScoped<AccountingPosting>();
        services.AddScoped<IAccountingPosting>(provider => provider.GetRequiredService<AccountingPosting>());
        services.AddScoped<ICustomerInvoicing, CustomerInvoicing>();
        services.AddScoped<ICreditExposureReader, CreditExposureReader>();
        services.AddScoped<ISupplierInvoiceReader, SupplierInvoiceReader>();
        services.AddScoped<IPurchaseReturnCrediting, PurchaseReturnCrediting>();
        services.AddScoped<ICustomerReturnCrediting, CustomerReturnCrediting>();
        services.AddScoped<ITenantAccountingProvisioning, TenantAccountingProvisioning>();
        services.AddScoped<IPostedJournalReader, PostedJournalReader>();
        services.AddScoped<ITaxCodeDirectory, TaxCodeDirectory>();
        services.AddScoped<IAccountingReporting, AccountingReporting>();
        services.AddScoped<PeriodCloseService>();
        services.AddScoped<IOpenScopeTransactionReader, AccountingScopeTransactionReader>();
        services.AddHostedService<ControlReconciliationWorker>();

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
        group.MapGet("/posting-rules/events", PostingRulesEndpoints.Events);
        group.MapPost("/posting-rules", PostingRulesEndpoints.Create);
        group.MapGet("/posting-rules/{postingRuleId:guid}/versions", PostingRulesEndpoints.Versions);
        group.MapPost("/posting-rules/{postingRuleId:guid}/versions", PostingRulesEndpoints.CreateVersion);

        group.MapGet("/journal-entries", JournalEntriesEndpoints.List);
        group.MapPost("/journal-entries", JournalEntriesEndpoints.Create);
        group.MapGet("/journal-entries/{journalEntryId:guid}", JournalEntriesEndpoints.Get);
        group.MapPut("/journal-entries/{journalEntryId:guid}", JournalEntriesEndpoints.Update);
        group.MapPost("/journal-entries/{journalEntryId:guid}/post", JournalEntriesEndpoints.Post);
        group.MapPost("/journal-entries/{journalEntryId:guid}/reverse", JournalEntriesEndpoints.Reverse);
        group.MapPost("/fx-revaluations/run", FxRevaluationsEndpoints.Run);
        group.MapPost("/fixed-assets", FixedAssetsEndpoints.Create);
        group.MapGet("/fixed-assets", FixedAssetsEndpoints.List);
        group.MapGet("/fixed-assets/{fixedAssetId:guid}", FixedAssetsEndpoints.Get);
        group.MapPost("/fixed-assets/depreciation/run", FixedAssetsEndpoints.RunDepreciation);
        group.MapPost("/fixed-assets/{fixedAssetId:guid}/retire", FixedAssetsEndpoints.Retire);
        group.MapPost("/fixed-assets/{fixedAssetId:guid}/dispose", FixedAssetsEndpoints.Dispose);

        group.MapGet("/fiscal-periods", FiscalPeriodsEndpoints.List);
        group.MapPost("/fiscal-periods", FiscalPeriodsEndpoints.Create);
        group.MapGet("/fiscal-periods/{fiscalPeriodId:guid}/close-checklist", FiscalPeriodsEndpoints.CloseChecklist);
        group.MapPost("/fiscal-periods/{fiscalPeriodId:guid}/close", FiscalPeriodsEndpoints.Close);
        group.MapPost("/fiscal-periods/{fiscalPeriodId:guid}/reopen", FiscalPeriodsEndpoints.Reopen);
        group.MapGet("/reconciliations/control-balances", ReconciliationEndpoints.Get);

        group.MapGet("/tax-codes", TaxCodesEndpoints.List);
        group.MapPost("/tax-codes", TaxCodesEndpoints.Create);
        group.MapPut("/tax-codes/{taxCodeId:guid}", TaxCodesEndpoints.Update);

        group.MapGet("/supplier-invoices", SupplierInvoicesEndpoints.List);
        group.MapPost("/supplier-invoices", SupplierInvoicesEndpoints.Create);
        group.MapPost("/supplier-invoices/{supplierInvoiceId:guid}/post", SupplierInvoicesEndpoints.Post);

        group.MapGet("/supplier-notes", SupplierNotesEndpoints.List);
        group.MapPost("/supplier-notes", SupplierNotesEndpoints.Create);
        group.MapGet("/supplier-notes/{supplierNoteId:guid}", SupplierNotesEndpoints.Get);
        group.MapPost("/supplier-notes/{supplierNoteId:guid}/post", SupplierNotesEndpoints.Post);

        group.MapGet("/supplier-payments", SupplierPaymentsEndpoints.List);
        group.MapPost("/supplier-payments", SupplierPaymentsEndpoints.Create);
        group.MapPost("/supplier-payments/{supplierPaymentId:guid}/post", SupplierPaymentsEndpoints.Post);

        group.MapGet("/customer-invoices", CustomerInvoicesEndpoints.List);
        group.MapPost("/customer-invoices", CustomerInvoicesEndpoints.Create);
        group.MapPost("/customer-invoices/{customerInvoiceId:guid}/post", CustomerInvoicesEndpoints.Post);

        group.MapGet("/customer-credit-notes", CustomerCreditNotesEndpoints.List);
        group.MapPost("/customer-credit-notes", CustomerCreditNotesEndpoints.Create);
        group.MapGet("/customer-credit-notes/{customerCreditNoteId:guid}", CustomerCreditNotesEndpoints.Get);

        group.MapGet("/customer-receipts", CustomerReceiptsEndpoints.List);
        group.MapPost("/customer-receipts", CustomerReceiptsEndpoints.Create);
        group.MapPost("/customer-receipts/{customerReceiptId:guid}/post", CustomerReceiptsEndpoints.Post);

        group.MapGet("/bank-statements", BankStatementsEndpoints.List);
        group.MapPost("/bank-statements", BankStatementsEndpoints.Create);
        group.MapPost("/bank-statements/{bankStatementId:guid}/match", BankStatementsEndpoints.Match);
        group.MapPost("/bank-statements/{bankStatementId:guid}/close", BankStatementsEndpoints.Close);

        group.MapGet("/tax-reports", TaxReportsEndpoints.Get);

        return app;
    }
}
