using System.Text.Json;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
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
        services.AddScoped<IBusinessPartnerUsageReader, AccountingBusinessPartnerUsageReader>();
        services.AddScoped<IAccountingReporting, AccountingReporting>();
        services.AddScoped<PeriodCloseService>();
        services.AddScoped<IOpenScopeTransactionReader, AccountingScopeTransactionReader>();
        services.AddScoped<IAttachmentEntityValidator, AccountingAttachmentEntityValidator>();
        services.AddScoped<IBulkImportHandler, ChartOfAccountsImportHandler>();
        services.AddScoped<IBulkImportHandler, OpeningBalancesImportHandler>();
        services.AddScoped<ITenantExportContributor, AccountingTenantExportContributor>();
        services.AddScoped<PaymentSecretProtector>();
        services.AddSingleton<BcaSnapTokenService>();
        services.AddScoped(provider => new PaymentProviderRegistry(provider.GetServices<IPaymentProviderAdapter>()));
        services.AddTransient<IPaymentProviderAdapter>(provider => new MidtransPaymentAdapter(provider.GetRequiredService<MidtransSnapClient>()));
        services.AddTransient<IPaymentProviderAdapter>(provider => new XenditPaymentAdapter(provider.GetRequiredService<XenditSessionClient>()));
        services.AddTransient<IPaymentProviderAdapter>(provider => new DokuPaymentAdapter(provider.GetRequiredService<DokuCheckoutClient>()));
        services.AddTransient<IPaymentProviderAdapter>(_ => new BcaPaymentAdapter());
        services.AddHttpClient<MidtransSnapClient>(client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddHttpClient<XenditSessionClient>(client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddHttpClient<DokuCheckoutClient>(client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddHostedService<ControlReconciliationWorker>();

        return services;
    }

    public static IEndpointRouteBuilder MapAccountingModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/accounts", AccountsEndpoints.List)
            .Produces<PageView<AccountView>>()
            .WithPaging();
        group.MapPost("/accounts", AccountsEndpoints.Create)
            .Produces<AccountView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/accounts/{accountId:guid}", AccountsEndpoints.Get)
            .Produces<AccountView>()
            .WithETag();
        group.MapPatch("/accounts/{accountId:guid}", AccountsEndpoints.Update)
            .Produces<AccountView>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/posting-rules", PostingRulesEndpoints.List)
            .Produces<PageView<PostingRuleView>>()
            .WithPaging();
        group.MapGet("/posting-rules/events", PostingRulesEndpoints.Events)
            .Produces<List<PostingEventView>>();
        group.MapPost("/posting-rules", PostingRulesEndpoints.Create)
            .Produces<PostingRuleView>(StatusCodes.Status201Created)
            .WithETag(StatusCodes.Status201Created);
        group.MapGet("/posting-rules/{postingRuleId:guid}/versions", PostingRulesEndpoints.Versions)
            .Produces<List<PostingRuleHistoryVersionView>>();
        group.MapPost("/posting-rules/{postingRuleId:guid}/versions", PostingRulesEndpoints.CreateVersion)
            .Produces<PostingRuleVersionView>(StatusCodes.Status201Created)
            .WithIfMatch()
            .WithETag(StatusCodes.Status201Created);

        group.MapGet("/journal-entries", JournalEntriesEndpoints.List)
            .Produces<PageView<JournalEntryView>>()
            .WithPaging();
        group.MapGet("/journal-entries/export", JournalEntriesEndpoints.Export)
            .Produces<List<JournalEntryView>>()
            .Produces<string>(StatusCodes.Status200OK, "text/csv")
            .WithQueryParameter("legalEntityId", true, "uuid", "Legal entity identifier.")
            .WithQueryParameter("fiscalPeriodId", false, "uuid", "Fiscal period identifier.")
            .WithQueryParameter("status", false, null, "draft or posted.")
            .WithQueryParameter("sourceDocumentId", false, "uuid", "Source document identifier.")
            .WithQueryParameter("sourceDeliveryId", false, "uuid", "Source delivery identifier.")
            .WithQueryParameter("format", false, null, "json or csv; defaults to json.");
        group.MapPost("/journal-entries", JournalEntriesEndpoints.Create)
            .Produces<JournalEntryView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/journal-entries/{journalEntryId:guid}", JournalEntriesEndpoints.Get)
            .Produces<JournalEntryView>()
            .WithETag();
        group.MapPut("/journal-entries/{journalEntryId:guid}", JournalEntriesEndpoints.Update)
            .Produces<JournalEntryView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/journal-entries/{journalEntryId:guid}/post", JournalEntriesEndpoints.Post)
            .Produces<JournalEntryView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        group.MapPost("/journal-entries/{journalEntryId:guid}/reverse", JournalEntriesEndpoints.Reverse)
            .Produces<JournalEntryView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        group.MapPost("/fx-revaluations/run", FxRevaluationsEndpoints.Run)
            .Produces<FxRevaluationRunView>();
        group.MapPost("/fixed-assets", FixedAssetsEndpoints.Create)
            .Produces<FixedAssetView>(StatusCodes.Status201Created)
            .WithETag(StatusCodes.Status201Created);
        group.MapGet("/fixed-assets", FixedAssetsEndpoints.List)
            .Produces<PageView<FixedAssetView>>()
            .WithPaging();
        group.MapGet("/fixed-assets/{fixedAssetId:guid}", FixedAssetsEndpoints.Get)
            .Produces<FixedAssetView>()
            .WithETag();
        group.MapPost("/fixed-assets/depreciation/run", FixedAssetsEndpoints.RunDepreciation)
            .Produces<FixedAssetDepreciationRunView>();
        group.MapPost("/fixed-assets/{fixedAssetId:guid}/retire", FixedAssetsEndpoints.Retire)
            .Produces<FixedAssetView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/fixed-assets/{fixedAssetId:guid}/dispose", FixedAssetsEndpoints.Dispose)
            .Produces<FixedAssetView>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/fiscal-periods", FiscalPeriodsEndpoints.List)
            .Produces<PageView<FiscalPeriodView>>()
            .WithPaging();
        group.MapPost("/fiscal-periods", FiscalPeriodsEndpoints.Create)
            .Produces<FiscalPeriodView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/fiscal-periods/{fiscalPeriodId:guid}/close-checklist", FiscalPeriodsEndpoints.CloseChecklist)
            .Produces<CloseChecklistView>()
            .WithETag();
        group.MapPost("/fiscal-periods/{fiscalPeriodId:guid}/close", FiscalPeriodsEndpoints.Close)
            .Produces<FiscalPeriodView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/fiscal-periods/{fiscalPeriodId:guid}/reopen", FiscalPeriodsEndpoints.Reopen)
            .Produces<FiscalPeriodView>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/reconciliations/control-balances", ReconciliationEndpoints.Get)
            .Produces<ControlReconciliationView>();

        group.MapGet("/tax-codes", TaxCodesEndpoints.List)
            .Produces<PageView<TaxCodeView>>()
            .WithPaging()
            .WithQueryParameter("legalEntityId", true, "uuid", "Legal entity identifier.")
            .WithQueryParameter("kind", false, null, "input, output, or withholding.");
        group.MapPost("/tax-codes", TaxCodesEndpoints.Create)
            .Produces<TaxCodeView>(StatusCodes.Status201Created)
            .WithETag(StatusCodes.Status201Created);
        group.MapPut("/tax-codes/{taxCodeId:guid}", TaxCodesEndpoints.Update)
            .Produces<TaxCodeView>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/supplier-invoices", SupplierInvoicesEndpoints.List)
            .Produces<PageView<SupplierInvoiceView>>()
            .WithPaging();
        group.MapPost("/supplier-invoices", SupplierInvoicesEndpoints.Create)
            .Produces<SupplierInvoiceView>()
            .Produces<SupplierInvoiceView>(StatusCodes.Status201Created)
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapPost("/supplier-invoices/{supplierInvoiceId:guid}/post", SupplierInvoicesEndpoints.Post)
            .Produces<SupplierInvoiceView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        group.MapGet("/supplier-invoices/{supplierInvoiceId:guid}/document", AccountingDocumentEndpoints.SupplierInvoiceDocument)
            .Produces<string>(StatusCodes.Status200OK, "text/html")
            .WithETag();

        group.MapGet("/supplier-notes", SupplierNotesEndpoints.List)
            .Produces<PageView<SupplierNoteView>>()
            .WithPaging();
        group.MapPost("/supplier-notes", SupplierNotesEndpoints.Create)
            .Produces<SupplierNoteView>()
            .Produces<SupplierNoteView>(StatusCodes.Status201Created)
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapGet("/supplier-notes/{supplierNoteId:guid}", SupplierNotesEndpoints.Get)
            .Produces<SupplierNoteView>();
        group.MapPost("/supplier-notes/{supplierNoteId:guid}/post", SupplierNotesEndpoints.Post)
            .Produces<SupplierNoteView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();

        group.MapGet("/supplier-payments", SupplierPaymentsEndpoints.List)
            .Produces<PageView<SupplierPaymentView>>()
            .WithPaging();
        group.MapPost("/supplier-payments", SupplierPaymentsEndpoints.Create)
            .Produces<SupplierPaymentView>()
            .Produces<SupplierPaymentView>(StatusCodes.Status201Created)
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapPost("/supplier-payments/{supplierPaymentId:guid}/post", SupplierPaymentsEndpoints.Post)
            .Produces<SupplierPaymentView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();

        group.MapGet("/customer-invoices", CustomerInvoicesEndpoints.List)
            .Produces<PageView<CustomerInvoiceView>>()
            .WithPaging();
        group.MapPost("/customer-invoices", CustomerInvoicesEndpoints.Create)
            .Produces<CustomerInvoiceView>()
            .Produces<CustomerInvoiceView>(StatusCodes.Status201Created)
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapPost("/customer-invoices/{customerInvoiceId:guid}/post", CustomerInvoicesEndpoints.Post)
            .Produces<CustomerInvoiceView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();
        group.MapGet("/customer-invoices/{customerInvoiceId:guid}/paynow", SingaporePaymentAdapters.PayNow)
            .Produces<PayNowInstructionView>();
        group.MapPost("/customer-invoices/{customerInvoiceId:guid}/payment-instructions", PaymentInstructionEndpoints.Create)
            .Produces<PaymentInstructionView>(StatusCodes.Status201Created)
            .Produces<PaymentInstructionView>()
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapGet("/payment-instructions", PaymentInstructionEndpoints.List)
            .Produces<PageView<PaymentInstructionView>>()
            .WithPaging()
            .WithQueryParameter("legalEntityId", true, "uuid", "Legal entity identifier.")
            .WithQueryParameter("customerInvoiceId", false, "uuid", "Customer invoice identifier.");
        group.MapGet("/payment-instructions/{paymentInstructionId:guid}", PaymentInstructionEndpoints.Get)
            .Produces<PaymentInstructionView>()
            .WithETag();
        group.MapGet("/payment-providers", PaymentProviderSettingsEndpoints.Catalog)
            .Produces<PaymentProviderCatalogView>();
        group.MapGet("/payment-provider-settings", PaymentProviderSettingsEndpoints.List)
            .Produces<List<PaymentProviderSettingView>>()
            .WithQueryParameter("legalEntityId", true, "uuid", "Legal entity identifier.");
        group.MapPut("/payment-provider-settings", PaymentProviderSettingsEndpoints.Update)
            .Produces<PaymentProviderSettingView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/integration/payments/{provider}/notification", PaymentCallbackEndpoint.Notification)
            .Accepts<JsonElement>("application/json")
            .AllowAnonymous()
            .Produces<PaymentCallbackAckView>();
        group.MapPost("/integration/payments/midtrans/notification", PaymentCallbackEndpoint.Notification)
            .Accepts<JsonElement>("application/json")
            .AllowAnonymous()
            .Produces<PaymentCallbackAckView>();
        group.MapPost("/integration/payments/bca/v1.0/access-token/b2b", BcaSnapEndpoints.AccessToken)
            .Accepts<JsonElement>("application/json")
            .AllowAnonymous()
            .Produces<BcaTokenResponseView>();
        group.MapPost("/integration/payments/bca/v1.0/transfer-va/inquiry", BcaSnapEndpoints.Inquiry)
            .Accepts<JsonElement>("application/json")
            .AllowAnonymous()
            .Produces<BcaInquiryResponseView>();
        group.MapPost("/integration/payments/bca/v1.0/transfer-va/payment", BcaSnapEndpoints.Payment)
            .Accepts<JsonElement>("application/json")
            .AllowAnonymous()
            .Produces<BcaPaymentResponseView>();
        group.MapGet("/customer-invoices/{customerInvoiceId:guid}/document", AccountingDocumentEndpoints.CustomerInvoiceDocument)
            .Produces<string>(StatusCodes.Status200OK, "text/html")
            .WithETag();

        group.MapGet("/customer-credit-notes", CustomerCreditNotesEndpoints.List)
            .Produces<PageView<CustomerCreditNoteView>>()
            .WithPaging();
        group.MapPost("/customer-credit-notes", CustomerCreditNotesEndpoints.Create)
            .Produces<CustomerCreditNoteView>()
            .Produces<CustomerCreditNoteView>(StatusCodes.Status201Created)
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapGet("/customer-credit-notes/{customerCreditNoteId:guid}", CustomerCreditNotesEndpoints.Get)
            .Produces<CustomerCreditNoteView>();
        group.MapGet("/customer-credit-notes/{customerCreditNoteId:guid}/document", AccountingDocumentEndpoints.CustomerCreditNoteDocument)
            .Produces<string>(StatusCodes.Status200OK, "text/html")
            .WithETag();

        group.MapGet("/customer-receipts", CustomerReceiptsEndpoints.List)
            .Produces<PageView<CustomerReceiptView>>()
            .WithPaging();
        group.MapPost("/customer-receipts", CustomerReceiptsEndpoints.Create)
            .Produces<CustomerReceiptView>()
            .Produces<CustomerReceiptView>(StatusCodes.Status201Created)
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapPost("/customer-receipts/{customerReceiptId:guid}/post", CustomerReceiptsEndpoints.Post)
            .Produces<CustomerReceiptView>()
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag();

        group.MapGet("/bank-statements", BankStatementsEndpoints.List)
            .Produces<PageView<BankStatementView>>()
            .WithPaging();
        group.MapPost("/bank-statements", BankStatementsEndpoints.Create)
            .Produces<BankStatementView>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPost("/integration/bank-statements", BankStatementsEndpoints.Intake)
            .Produces<BankStatementView>(StatusCodes.Status201Created)
            .Produces<BankStatementView>()
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapPost("/bank-statements/{bankStatementId:guid}/match", BankStatementsEndpoints.Match)
            .Produces<BankStatementView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/bank-statements/{bankStatementId:guid}/close", BankStatementsEndpoints.Close)
            .Produces<BankStatementView>()
            .WithIfMatch()
            .WithETag();

        group.MapPost("/customer-invoices/{customerInvoiceId:guid}/tax-invoice", TaxInvoicesEndpoints.Issue)
            .Produces<TaxInvoiceView>()
            .Produces<TaxInvoiceView>(StatusCodes.Status201Created)
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapPost("/tax-invoices/{taxInvoiceId:guid}/cancel", TaxInvoicesEndpoints.Cancel)
            .Produces<TaxInvoiceView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/tax-invoices/{taxInvoiceId:guid}/replace", TaxInvoicesEndpoints.Replace)
            .Produces<TaxInvoiceView>()
            .Produces<TaxInvoiceView>(StatusCodes.Status201Created)
            .WithIfMatch()
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapGet("/tax-invoices", TaxInvoicesEndpoints.List)
            .Produces<PageView<TaxInvoiceView>>()
            .WithPaging();
        group.MapGet("/tax-invoices/{taxInvoiceId:guid}", TaxInvoicesEndpoints.Get)
            .Produces<TaxInvoiceView>();
        group.MapGet("/tax-invoices/{taxInvoiceId:guid}/export", TaxInvoicesEndpoints.Export)
            .Produces<TaxInvoiceView>()
            .Produces<string>(StatusCodes.Status200OK, "text/csv")
            .WithQueryParameter("format", false, null, "json or csv; defaults to json.");
        group.MapGet("/tax-invoices/{taxInvoiceId:guid}/document", AccountingDocumentEndpoints.TaxInvoiceDocument)
            .Produces<string>(StatusCodes.Status200OK, "text/html")
            .WithETag();
        group.MapGet("/tax-invoices/{taxInvoiceId:guid}/efaktur", TaxInvoicesEndpoints.Efaktur)
            .Produces<EfakturExportView>()
            .Produces<string>(StatusCodes.Status200OK, "text/csv")
            .WithQueryParameter("format", false, null, "json or csv; defaults to json.");
        group.MapPost("/tax-invoices/{taxInvoiceId:guid}/coretax-submissions", TaxInvoicesEndpoints.RequestCoretaxSubmission)
            .Produces<CoretaxSubmissionView>(StatusCodes.Status201Created)
            .Produces<CoretaxSubmissionView>()
            .WithIdempotencyKey()
            .WithETag(StatusCodes.Status201Created);
        group.MapGet("/tax-invoices/{taxInvoiceId:guid}/coretax-submissions", TaxInvoicesEndpoints.ListCoretaxSubmissions)
            .Produces<PageView<CoretaxSubmissionView>>()
            .WithPaging();
        group.MapGet("/tax-invoices/{taxInvoiceId:guid}/coretax-submissions/{submissionId:guid}", TaxInvoicesEndpoints.GetCoretaxSubmission)
            .Produces<CoretaxSubmissionView>()
            .WithETag();
        group.MapPost("/tax-invoices/{taxInvoiceId:guid}/coretax-submissions/{submissionId:guid}/cancel", TaxInvoicesEndpoints.CancelCoretaxSubmission)
            .Produces<CoretaxSubmissionView>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/integration/coretax/submissions", TaxInvoicesEndpoints.ListIntegrationCoretaxSubmissions)
            .Produces<PageView<CoretaxSubmissionView>>()
            .WithPaging();
        group.MapGet("/integration/coretax/submissions/{submissionId:guid}", TaxInvoicesEndpoints.GetIntegrationCoretaxSubmission)
            .Produces<CoretaxSubmissionDetailView>()
            .WithETag();
        group.MapPost("/integration/coretax/submissions/{submissionId:guid}/claim", TaxInvoicesEndpoints.ClaimCoretaxSubmission)
            .Produces<CoretaxSubmissionDetailView>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/integration/coretax/submissions/{submissionId:guid}/result", TaxInvoicesEndpoints.CompleteCoretaxSubmission)
            .Produces<CoretaxSubmissionView>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/tax-invoices/{taxInvoiceId:guid}/invoice-now", TaxInvoicesEndpoints.InvoiceNow)
            .Produces<InvoiceNowExportView>()
            .Produces<string>(StatusCodes.Status200OK, "application/xml")
            .WithQueryParameter("format", false, null, "json or xml; defaults to json.");

        group.MapGet("/tax-reports", TaxReportsEndpoints.Get)
            .Produces<TaxReportView>();
        group.MapGet("/tax-reports/export", TaxReportsEndpoints.Export)
            .Produces<TaxReportView>()
            .Produces<string>(StatusCodes.Status200OK, "text/csv")
            .WithQueryParameter("legalEntityId", true, "uuid", "Legal entity identifier.")
            .WithQueryParameter("periodFrom", true, "date", "First day of the reporting period.")
            .WithQueryParameter("periodTo", true, "date", "Last day of the reporting period.")
            .WithQueryParameter("format", false, null, "json or csv; defaults to json.");
        group.MapGet("/tax-reports/sg-gst", SingaporeGstReportEndpoint.Get)
            .Produces<SingaporeGstReportView>()
            .Produces<string>(StatusCodes.Status200OK, "text/csv")
            .WithQueryParameter("legalEntityId", true, "uuid", "Singapore legal entity identifier.")
            .WithQueryParameter("periodFrom", true, "date", "First day of the GST reporting period.")
            .WithQueryParameter("periodTo", true, "date", "Last day of the GST reporting period.")
            .WithQueryParameter("format", false, null, "json or csv; defaults to json.");

        return app;
    }
}
