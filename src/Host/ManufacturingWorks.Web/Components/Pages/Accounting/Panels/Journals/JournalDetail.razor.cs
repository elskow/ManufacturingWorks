using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.Journals;

public partial class JournalDetail
{
    [Parameter, EditorRequired] public JournalEntry Entry { get; set; } = null!;

    [Parameter] public IReadOnlyList<PostingEvent> Events { get; set; } = [];

    [Parameter] public IReadOnlyList<Account> Accounts { get; set; } = [];

    [Parameter] public bool Busy { get; set; }

    [Parameter] public bool HasPrevious { get; set; }

    [Parameter] public bool HasNext { get; set; }

    [Parameter] public string? Position { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback OnPrevious { get; set; }

    [Parameter] public EventCallback OnNext { get; set; }

    [Parameter] public EventCallback<JournalEntry> OnPost { get; set; }

    [Parameter] public EventCallback<JournalEntry> OnReverse { get; set; }

    private IReadOnlyList<string> JournalProgressSteps => [UiText.T("Draft"), UiText.T("Posted")];

    private bool _canJournalPost => Session.HasPermission("accounting.journal.post");

    private static int JournalProgressIndex(string status) =>
        status switch
        {
            "draft" => 0,
            "posted" => 1,
            _ => -1
        };

    private string AccountLabel(string code) =>
        Accounts.FirstOrDefault(account => string.Equals(account.Code, code, StringComparison.Ordinal)) is { } account
            ? $"{code} · {account.Name}"
            : code;

    private string EventLabel =>
        AccountingInputs.PostingEventLabel(
            Entry.EventType,
            Events.FirstOrDefault(entry => string.Equals(entry.EventType, Entry.EventType, StringComparison.Ordinal))?.Label);

    private string PostingRuleLabel =>
        Entry.EventType == "manual_journal"
            ? UiText.T("Manual journal")
            : Entry.PostingRuleVersion is { } version
                ? $"{EventLabel} · v{version}"
                : EventLabel;

    private string SourceLabel =>
        string.IsNullOrWhiteSpace(Entry.Source.DocumentNumber)
            ? Entry.Source.DocumentType == "manual_journal" && Entry.Source.Module == "Accounting"
                ? Entry.DocumentNumber
                : AccountingInputs.ShortId(Entry.Source.DocumentId)
            : Entry.Source.DocumentNumber;

    private string SourceExplanation =>
        Entry.Source.Module == "Accounting"
            ? UiText.T("The source document number is not available for this accounting record.")
            : UiText.T("The source document number is stored in {0}; this entry identifies it by ID.", AccountingInputs.ModuleLabel(Entry.Source.Module));

    private string? SourceHref
    {
        get
        {
            if (!string.Equals(Entry.Source.Module, "Accounting", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var entity = Entry.LegalEntityId;
            var id = Entry.Source.DocumentId;

            return Entry.Source.DocumentType switch
            {
                "customer_invoice" => $"/accounting/customer-invoices?entity={entity}&document={id}",
                "customer_credit_note" => $"/accounting/customer-credit-notes?entity={entity}&document={id}",
                "supplier_invoice" => $"/accounting/supplier-invoices?entity={entity}&document={id}",
                "supplier_credit_note" or "supplier_debit_note" or "supplier_note" => $"/accounting/supplier-notes?entity={entity}&document={id}",
                "supplier_payment" => $"/accounting/supplier-payments?entity={entity}&document={id}",
                "customer_receipt" => $"/accounting/customer-receipts?entity={entity}&document={id}",
                "journal_entry" => $"/accounting/journals?entity={entity}&journal={id}",
                _ => null,
            };
        }
    }
}
