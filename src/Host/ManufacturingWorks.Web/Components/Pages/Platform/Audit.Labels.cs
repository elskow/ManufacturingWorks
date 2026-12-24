using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class Audit
{
    private static readonly IReadOnlyDictionary<string, string> ActionVerbs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["accept"] = "Accepted",
        ["accepted"] = "Accepted",
        ["activate"] = "Activated",
        ["activated"] = "Activated",
        ["add"] = "Added",
        ["added"] = "Added",
        ["adjust"] = "Adjusted",
        ["adjusted"] = "Adjusted",
        ["allocate"] = "Allocated",
        ["allocated"] = "Allocated",
        ["amend"] = "Amended",
        ["amended"] = "Amended",
        ["apply"] = "Applied",
        ["applied"] = "Applied",
        ["approve"] = "Approved",
        ["approved"] = "Approved",
        ["assign"] = "Assigned",
        ["assigned"] = "Assigned",
        ["authorize"] = "Authorized",
        ["authorized"] = "Authorized",
        ["cancel"] = "Cancelled",
        ["cancelled"] = "Cancelled",
        ["canceled"] = "Cancelled",
        ["change"] = "Changed",
        ["changed"] = "Changed",
        ["clear"] = "Cleared",
        ["cleared"] = "Cleared",
        ["close"] = "Closed",
        ["closed"] = "Closed",
        ["complete"] = "Completed",
        ["completed"] = "Completed",
        ["confirm"] = "Confirmed",
        ["confirmed"] = "Confirmed",
        ["consume"] = "Consumed",
        ["consumed"] = "Consumed",
        ["count"] = "Counted",
        ["counted"] = "Counted",
        ["create"] = "Created",
        ["created"] = "Created",
        ["deactivate"] = "Deactivated",
        ["deactivated"] = "Deactivated",
        ["deliver"] = "Delivered",
        ["delivered"] = "Delivered",
        ["delete"] = "Deleted",
        ["deleted"] = "Deleted",
        ["dispatch"] = "Dispatched",
        ["dispatched"] = "Dispatched",
        ["export"] = "Exported",
        ["exported"] = "Exported",
        ["fail"] = "Failed",
        ["failed"] = "Failed",
        ["finish"] = "Finished",
        ["finished"] = "Finished",
        ["generate"] = "Generated",
        ["generated"] = "Generated",
        ["hold"] = "Held",
        ["held"] = "Held",
        ["import"] = "Imported",
        ["imported"] = "Imported",
        ["invite"] = "Invited",
        ["invited"] = "Invited",
        ["issue"] = "Issued",
        ["issued"] = "Issued",
        ["match"] = "Matched",
        ["matched"] = "Matched",
        ["open"] = "Opened",
        ["opened"] = "Opened",
        ["pass"] = "Passed",
        ["passed"] = "Passed",
        ["pay"] = "Paid",
        ["paid"] = "Paid",
        ["pending_approval"] = "Pending Approval",
        ["plan"] = "Planned",
        ["planned"] = "Planned",
        ["post"] = "Posted",
        ["posted"] = "Posted",
        ["provision"] = "Provisioned",
        ["provisioned"] = "Provisioned",
        ["reactivate"] = "Reactivated",
        ["reactivated"] = "Reactivated",
        ["receive"] = "Received",
        ["received"] = "Received",
        ["record"] = "Recorded",
        ["recorded"] = "Recorded",
        ["reject"] = "Rejected",
        ["rejected"] = "Rejected",
        ["release"] = "Released",
        ["released"] = "Released",
        ["reopen"] = "Reopened",
        ["reopened"] = "Reopened",
        ["report"] = "Reported",
        ["reported"] = "Reported",
        ["request"] = "Requested",
        ["requested"] = "Requested",
        ["reserve"] = "Reserved",
        ["reserved"] = "Reserved",
        ["return"] = "Returned",
        ["returned"] = "Returned",
        ["reverse"] = "Reversed",
        ["reversed"] = "Reversed",
        ["revoke"] = "Revoked",
        ["revoked"] = "Revoked",
        ["send"] = "Sent",
        ["sent"] = "Sent",
        ["start"] = "Started",
        ["started"] = "Started",
        ["submit"] = "Submitted",
        ["submitted"] = "Submitted",
        ["suspend"] = "Suspended",
        ["suspended"] = "Suspended",
        ["sync"] = "Synced",
        ["synced"] = "Synced",
        ["test"] = "Tested",
        ["tested"] = "Tested",
        ["transfer"] = "Transferred",
        ["transferred"] = "Transferred",
        ["update"] = "Updated",
        ["updated"] = "Updated",
        ["upsert"] = "Saved",
        ["upserted"] = "Saved",
        ["version"] = "Versioned",
        ["versioned"] = "Versioned",
        ["void"] = "Voided",
        ["voided"] = "Voided",
        ["waive"] = "Waived",
        ["waived"] = "Waived",
    };

    private static readonly HashSet<string> ModulePrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "accounting",
        "access",
        "control",
        "identity",
        "integrations",
        "inventory",
        "manufacturing",
        "masterdata",
        "platform",
        "procurement",
        "quality",
        "reporting",
        "sales",
        "webhooks",
    };

    private static readonly IReadOnlyDictionary<string, string> SubjectLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["approval"] = "Approval",
        ["bankstatement"] = "Bank statement",
        ["businesspartner"] = "Business partner",
        ["businesspartnercustomerprofile"] = "Customer profile",
        ["businesspartnersupplierprofile"] = "Supplier profile",
        ["businesspartnertaxregistration"] = "Tax registration",
        ["companysettings"] = "Company settings",
        ["customercreditnote"] = "Customer credit note",
        ["customerinvoice"] = "Customer invoice",
        ["customerprofile"] = "Customer profile",
        ["customerreceipt"] = "Customer receipt",
        ["disposition"] = "Disposition",
        ["inspection"] = "Inspection",
        ["invitation"] = "Invitation",
        ["item"] = "Item",
        ["itemcategory"] = "Item category",
        ["itemcompanysettings"] = "Item company settings",
        ["itemconversion"] = "Item conversion",
        ["journal"] = "Journal entry",
        ["material"] = "Material",
        ["membership"] = "Membership",
        ["paymentterms"] = "Payment terms",
        ["postingrule"] = "Posting rule",
        ["purchaserequisition"] = "Purchase requisition",
        ["purchasereturn"] = "Purchase return",
        ["quotation"] = "Quotation",
        ["rate"] = "Rate",
        ["result"] = "Result",
        ["revision"] = "Revision",
        ["rfq"] = "RFQ",
        ["roleassignment"] = "Role assignment",
        ["status"] = "Status",
        ["suppliercreditnote"] = "Supplier credit note",
        ["supplierdebitnote"] = "Supplier debit note",
        ["supplierinvoice"] = "Supplier invoice",
        ["supplierpayment"] = "Supplier payment",
        ["supplierprofile"] = "Supplier profile",
        ["taxcode"] = "Tax code",
        ["taxregistration"] = "Tax registration",
        ["uom"] = "Unit of measure",
    };

    private static readonly IReadOnlyDictionary<string, string> Acronyms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["api"] = "API",
        ["csv"] = "CSV",
        ["id"] = "ID",
        ["json"] = "JSON",
        ["npwp"] = "NPWP",
        ["po"] = "PO",
        ["rfq"] = "RFQ",
        ["sku"] = "SKU",
        ["so"] = "SO",
        ["uom"] = "UOM",
        ["url"] = "URL",
        ["utc"] = "UTC",
        ["vat"] = "VAT",
    };

    private static readonly IReadOnlyDictionary<string, string> EntityTypeLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Account"] = "Account",
        ["Attachment"] = "Attachment",
        ["BankStatement"] = "Bank statement",
        ["business_partner"] = "Business partner",
        ["CorrectiveAction"] = "Corrective action",
        ["CustomerCreditNote"] = "Customer credit note",
        ["CustomerInvoice"] = "Customer invoice",
        ["CustomerInvoiceRequest"] = "Customer invoice request",
        ["customer_profile"] = "Customer profile",
        ["CustomerReceipt"] = "Customer receipt",
        ["CycleCount"] = "Cycle count",
        ["DeliveryRequest"] = "Delivery request",
        ["Department"] = "Department",
        ["DocumentSeries"] = "Document series",
        ["document_series"] = "Document series",
        ["Facility"] = "Facility",
        ["FiscalPeriod"] = "Fiscal period",
        ["GoodsReceipt"] = "Goods receipt",
        ["Inspection"] = "Inspection",
        ["InspectionPlan"] = "Inspection plan",
        ["Invitation"] = "Invitation",
        ["item"] = "Item",
        ["item_category"] = "Item category",
        ["item_company_settings"] = "Item company settings",
        ["item_uom_conversion"] = "Item unit conversion",
        ["JournalEntry"] = "Journal entry",
        ["LegalEntity"] = "Legal entity",
        ["MaterialPlan"] = "Material plan",
        ["Membership"] = "Membership",
        ["Nonconformance"] = "Nonconformance",
        ["Organization"] = "Organization",
        ["partner_address"] = "Partner address",
        ["partner_contact"] = "Partner contact",
        ["payment_term"] = "Payment term",
        ["PostingRule"] = "Posting rule",
        ["ProductionDefinition"] = "Production definition",
        ["ProductionOrder"] = "Production order",
        ["PurchaseOrder"] = "Purchase order",
        ["PurchaseRequisition"] = "Purchase requisition",
        ["PurchaseReturn"] = "Purchase return",
        ["Quotation"] = "Quotation",
        ["Reservation"] = "Reservation",
        ["Rfq"] = "RFQ",
        ["SalesOrder"] = "Sales order",
        ["SalesReturn"] = "Sales return",
        ["StockAdjustment"] = "Stock adjustment",
        ["StockDisposition"] = "Stock disposition",
        ["StockPosting"] = "Stock posting",
        ["StockTransfer"] = "Stock transfer",
        ["StorageLocation"] = "Storage location",
        ["SupplierInvoice"] = "Supplier invoice",
        ["SupplierPayment"] = "Supplier payment",
        ["supplier_profile"] = "Supplier profile",
        ["TaxCode"] = "Tax code",
        ["tax_registration"] = "Tax registration",
        ["TaxReport"] = "Tax report",
        ["Tenant"] = "Tenant",
        ["uom"] = "Unit of measure",
        ["Warehouse"] = "Warehouse",
        ["WorkCenter"] = "Work center",
    };

    private static string FriendlyAction(string? raw)
    {
        var code = raw?.Trim() ?? "";

        if (code.Length == 0)
        {
            return "—";
        }

        if (ActionVerbs.TryGetValue(code, out var directLabel))
        {
            return UiText.T(directLabel);
        }

        if (code.Contains('.'))
        {
            return HumanizeDottedAction(code) ?? HumanizeIdentifier(code);
        }

        if (code.Contains('-'))
        {
            var parts = SplitCode(code, '-');

            if (parts.Count > 1 && ActionVerbs.TryGetValue(parts[^1], out var verbLabel))
            {
                var subject = HumanizeSubject(parts.Take(parts.Count - 1));
                var verb = UiText.T(verbLabel).ToLowerInvariant();
                return Capitalize($"{subject} {verb}");
            }

            return HumanizeIdentifier(code);
        }

        if (code.Contains('_'))
        {
            var parts = SplitCode(code, '_');

            if (parts.Count > 1 && ActionVerbs.TryGetValue(parts[^1], out var verbLabel))
            {
                var subject = HumanizeSubject(parts.Take(parts.Count - 1));
                var verb = UiText.T(verbLabel).ToLowerInvariant();
                return Capitalize($"{subject} {verb}");
            }

            return HumanizeIdentifier(code);
        }

        return HumanizeIdentifier(code);
    }

    private static string? HumanizeDottedAction(string code)
    {
        var segments = SplitCode(code, '.');

        if (segments.Count < 2)
        {
            return null;
        }

        var list = new List<string>(segments);

        if (list.Count > 1 && ModulePrefixes.Contains(list[0]))
        {
            list.RemoveAt(0);
        }

        if (list.Count == 0)
        {
            return null;
        }

        var last = list[^1];
        var subjectParts = list.Take(list.Count - 1).ToList();
        var verbParts = SplitCode(last, '-', '_');

        if (verbParts.Count == 0)
        {
            return null;
        }

        if (verbParts.Count > 1)
        {
            subjectParts.AddRange(verbParts.Take(verbParts.Count - 1));
        }

        if (!ActionVerbs.TryGetValue(verbParts[^1], out var verbLabel))
        {
            return null;
        }

        var verb = UiText.T(verbLabel);
        var subject = HumanizeSubject(subjectParts);
        return subject.Length == 0 ? verb : Capitalize($"{subject} {verb.ToLowerInvariant()}");
    }

    private static string HumanizeSubject(IEnumerable<string> parts)
    {
        var tokens = parts
            .SelectMany(part => SplitCode(part, '-', '_'))
            .ToList();

        if (tokens.Count == 0)
        {
            return "";
        }

        if (SubjectLabels.TryGetValue(string.Concat(tokens), out var label))
        {
            return UiText.T(label);
        }

        return string.Join(' ', tokens.Select(token => UiText.Resolve(token) ?? token.ToLowerInvariant()));
    }

    private static List<string> SplitCode(string value, params char[] separators) =>
        value.Split(separators, StringSplitOptions.RemoveEmptyEntries).ToList();

    private static string FriendlyEntityType(string? raw)
    {
        var code = raw?.Trim() ?? "";

        if (code.Length == 0)
        {
            return "—";
        }

        return EntityTypeLabels.TryGetValue(code, out var label) ? UiText.T(label) : HumanizeIdentifier(code);
    }

    private static string HumanizeField(string name) => HumanizeIdentifier(name);

    private static string HumanizeIdentifier(string code)
    {
        var words = SplitWords(code);

        if (words.Count == 0)
        {
            return "—";
        }

        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index];

            if (Acronyms.TryGetValue(word, out var acronym))
            {
                words[index] = acronym;
                continue;
            }

            var lower = word.ToLowerInvariant();
            words[index] = index == 0 ? Capitalize(lower) : lower;
        }

        return string.Join(' ', words);
    }

    private static List<string> SplitWords(string value)
    {
        var words = new List<string>();
        var current = new StringBuilder();

        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];

            if (character is '_' or '-' or '.' or ' ')
            {
                FlushWord(words, current);
                continue;
            }

            if (current.Length > 0 && char.IsUpper(character))
            {
                var previous = value[index - 1];

                if (char.IsLower(previous) || char.IsDigit(previous))
                {
                    FlushWord(words, current);
                }
            }

            current.Append(character);
        }

        FlushWord(words, current);
        return words;
    }

    private static void FlushWord(List<string> words, StringBuilder current)
    {
        if (current.Length == 0)
        {
            return;
        }

        words.Add(current.ToString());
        current.Clear();
    }

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
}
