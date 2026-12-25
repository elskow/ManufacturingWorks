# Accounting

## Scope

Accounting owns the chart of accounts, posting rules, journals, general ledger, supplier and customer subledgers, bank reconciliation, and tax postings. It also owns fiscal periods, control reconciliation, fixed assets, FX revaluation, and financial statements. Accounting is the only writer of financial records. Modules post through `IAccountingPosting`; Reporting reads through `IAccountingReporting`. Accounting does not own operational documents. OpenAPI tag: `Accounting`.

Accounting implements transaction-currency postings, FX settlement and revaluation, fixed assets, and tax jurisdiction mapping. It also owns online QRIS and virtual account collection instructions through per-entity Midtrans Snap, Xendit Payment Sessions, DOKU Checkout, and direct BCA Virtual Account for Biller adapters and the verified settlement callbacks that record customer receipts. Payroll, budgeting, and group consolidation stay outside.

## Domain model

### Aggregates

- `Account`: unique entity `code`, `name`, `accountType`, `normalBalance`, optional `controlKind`, `isActive`, `version`.
- `PostingRule`: entity, event type, `ruleId`, `version`, debit/credit accounts, optional control account, effective/superseded times, active flag.
- `FiscalPeriod`: entity, month, `status`, closer, `closedAt`, `version`.
- `JournalEntry`: source, event type, status, currencies, rate, references, rule version, reversal, reason, key; `JournalLine`: account, debit, credit, dimensions.
- `TaxCode`: code, rate, kind (`input`, `output`, or `withholding`), inclusive, recoverable, routing account, jurisdiction, report code; `TaxTransaction`: entry, code, rate, direction, amounts, account, snapshots, source.
- Subledgers: `SupplierInvoice`, `SupplierNote`, `SupplierPayment`, `CustomerInvoice`, `CustomerCreditNote`, `CustomerReceipt` hold partner, entity, totals, status, lines/allocations, journal. `SupplierPayment` also holds optional withholding tax code, base, amount, and routing account; net cash equals amount minus withholding tax.
- `TaxInvoice`, `TaxInvoiceLine`: tax invoice linked to a `CustomerInvoice`, customer, and legal entity; immutable issued content, number, issue date, transaction code, seller and buyer tax snapshots, totals, status, replacement and cancellation links and reasons, version.
- `TaxInvoiceCoretaxSubmission`: tax invoice, provider (`coretax`), status (`pending`, `submitted`, `accepted`, `rejected`, `failed`, or `cancelled`), `manufacturingworks.efaktur.v1` payload snapshot, optional external submission id and message, requester, requested/claimed/completed timestamps, claimant, attempt count, and version. One active or accepted submission exists per tax invoice and provider.
- `PaymentProviderSetting`: entity, provider, environment (`sandbox` or `production`), protected credentials, credential version, active flag, version.
- `PaymentInstruction`: entity, customer invoice, customer, number, provider reference, provider, environment, credential version, method (`qris` or `va`), optional bank code, bank account code, currency, amount, status, provider token, redirect URL, protected callback verification secret snapshot, optional provider transaction id, optional posted `CustomerReceipt` link, paid time, failure reason, version. For direct BCA virtual accounts, provider token stores the padded virtual account number and the view exposes its trimmed `virtualAccountNumber`.
- `BankStatement`: balances, status, lines with date, direction, amount, match, reconciled flag.
- `FixedAsset`, `FxRevaluationCarrying`, `ReconciliationDiscrepancy`, `IdempotencyKey`: fields from rules.

### States

- Journal: `draft` → `posted`; reversal creates a new `posted` entry.
- Subledgers: `draft` → `posted` → `partially_paid` → `paid`; customer credit notes start `posted`.
- Tax invoice: `issued` → `cancelled` or `issued` → `replaced`; a replacement is a new `issued` tax invoice linked to the replaced original.
- Payment instruction: `pending` → `paid`; `pending` → `expired`, `failed`, or `cancelled`. `paid` is terminal.
- Bank statement: `open` → `closed`.
- Fiscal period: `open` ↔ `closed`.
- Fixed asset: `active` → `retired` → `disposed`, or `active` → `disposed`.

### Invariants

- Posted entries balance in base currency, have ≥ 2 lines, and one direction per line.
- Posted entries are immutable; corrections use a reversal or new entry.
- Every entry references its source; manual journals store a reason.
- Posting dates fall in the entity's single open period.
- Source type/id and key are unique per tenant; replays return the original with no second entry or allocation.
- One customer invoice exists per delivery and posts no cost of goods sold.
- A customer invoice has at most one active (`issued`) tax invoice; issued tax-invoice content is immutable.
- Payment provider settings are unique per tenant, entity, provider, and environment; credentials and callback verification snapshots are encrypted at rest and never returned. BCA settings also store non-secret lookup values for the client ID and company code so inbound SNAP calls resolve the setting without scanning encrypted rows. A payment instruction reference is unique, and one paid instruction links to exactly one posted customer receipt.
- Each tax-bearing posted line writes one tax transaction per entry, tax code, and source line.
- Posted-line accounts must not deactivate; active-rule control accounts keep role and stay active.
- Period close needs no draft journals, no pending stock postings, configured controls, and differences ≤ 0.0100.
- AP/AR control balances equal subledger balances per partner within 0.0100.
- Money rounds to 4 decimals, quantity 6, rate 8, half away from zero.

## Workflows

### Provision an entity

1. Platform calls `ITenantAccountingProvisioning.Provision`; Accounting seeds accounts, rules, 12 periods, and the provision month.

### Configure accounts and rules

1. Accounting manager creates accounts and rules; Accounting validates and supersedes.

### Import accounts and opening balances

1. Accounting manager previews `accounting.chart_of_accounts` or `accounting.opening_balances` through the Platform bulk-import framework.
2. Chart handler validates active entity scope, account type and normal balance, control role, and file or tenant account-code uniqueness; commit inserts active accounts with `accounting.account.create` audits.
3. Opening-balances handler groups rows by legal entity and entry date, requires active non-control accounts, one direction per row, and balanced groups with at least two lines; commit posts one opening journal per balanced group with `accounting.journal.import` audits.

### Post an operational event

1. A source module calls `IAccountingPosting.Post` in its transaction; Accounting replays, validates, and posts.

### Manual journals

1. Financial accountant creates, posts, or reverses a journal; Accounting validates, posts, or mirrors it.

### Supplier invoice

1. Clerk creates and posts an invoice; Procurement matches; Accounting posts AP, expense or GR/IR, and tax.

### Supplier payment

1. Clerk creates and posts a payment; Accounting reduces invoices, debits AP for the gross amount, credits bank for net cash, and credits the withholding tax payable when a withholding tax code is selected.

### Supplier note

1. Clerk creates and posts a credit or debit note; Accounting updates the invoice.

### Customer invoice

1. Clerk creates a draft, or Sales calls `ICustomerInvoicing.RequestInvoice`; posting debits AR and credits revenue and tax.

### Customer receipt

1. Clerk creates and posts a receipt; Accounting reduces invoices and posts bank and AR.

### Customer credit note

1. Clerk creates a credit note; Accounting posts it against AR and updates the invoice.

### Online payment collection

1. Accounting manager selects a supported provider and environment for the legal entity, enters the provider credentials, and activates the setting; Accounting encrypts the credentials and audits the change.
2. Accounting clerk creates a QRIS or virtual account payment instruction for an open IDR customer invoice through an active provider setting for the deployment's instruction environment; Accounting calls the selected adapter and stores the provider reference, redirect URL, credential version, and callback verification snapshot. Direct BCA virtual account creation allocates the virtual account number locally without outbound HTTP.
3. The provider sends a verified settlement callback; Accounting validates the provider signature or token, instruction reference, amount, and currency, posts the linked customer receipt, allocates it to the invoice, and marks the instruction `paid`.

### Tax invoice

1. Accounting clerk issues a tax invoice for a posted customer invoice; Accounting snapshots seller, buyer, and lines, allocates a `tax_invoice` number, and writes `TaxInvoiceIssued`.
2. Accounting clerk cancels or replaces an issued tax invoice with a reason; replacement allocates a new number, links both records, and marks the original `replaced`.

### Bank reconciliation

1. Financial accountant imports, matches, and closes a statement; Accounting computes the difference and writes `BankStatementClosed`.

### Fiscal periods

1. Controller closes, opens, or reopens; Accounting runs checks and writes `PeriodClosed` or `PeriodReopened`.

### Fixed assets

1. Accounting manager registers an asset; financial accountant runs depreciation, retires, or disposes it.

### FX revaluation

1. Financial accountant runs revaluation; Accounting posts one journal and stores carrying rows.

## Rules

### Permissions

| Capability | Permission |
|---|---|
| Read accounting data and reports | `accounting.read` |
| Create/update accounts and posting rules | `accounting.account.manage` |
| Create/update draft manual journals | `accounting.journal.manage` |
| Post/reverse journals, run FX revaluation or depreciation, dispose assets | `accounting.journal.post` |
| Post subledger documents | `accounting.ledger.post` |
| Create subledger documents, tax codes, and bank statements; issue, cancel, or replace tax invoices; register or retire assets | `accounting.subledger.manage` |
| Open or close fiscal periods | `accounting.period.close` |
| Reopen a fiscal period | `accounting.period.reopen` |
| Read online payment instructions | `accounting.read` at the invoice entity |
| Queue, cancel, claim, or report Coretax submissions | `accounting.tax.submit` at the legal entity |
| Read the supported payment provider catalog | Any authenticated session |
| Update payment provider settings for an entity | `accounting.account.manage` at the entity |
| Create a payment instruction | `accounting.subledger.manage` at the invoice entity |

Permissions apply per entity. Scope failure returns `PLATFORM_SCOPE_FORBIDDEN`. Missing permission returns `PLATFORM_PERMISSION_DENIED`. Mutable resources need `If-Match`. Stale versions fail `PLATFORM_CONCURRENCY_CONFLICT` with `fields.version`. Aggregate-creating and version-reading endpoints emit `ETag`; status 201 responses also carry the initial version.

### Subledger conventions

- Create needs table permission, active entity, key 1–200, and a `draft` number unless noted.
- Same key and payload returns the original; another operation or changed payload fails `ACCOUNTING_IDEMPOTENCY_KEY_REUSED` (409). Legacy records with an empty fingerprint match any payload and are not backfilled.
- The idempotency record stores a 64-character request fingerprint: lowercase SHA-256 hex of a deterministic JSON projection of the full request, including path IDs and line lists, excluding `Idempotency-Key`. Shape validation runs before fingerprint comparison.
- Post needs `accounting.ledger.post`, `If-Match`, and key; same key and source returns original result; another source fails `ACCOUNTING_IDEMPOTENCY_KEY_REUSED`.
- Non-draft fails `ACCOUNTING_ENTRY_IMMUTABLE` unless replayed.
- Foreign currency needs a rate effective ≤ document date (`ACCOUNTING_CURRENCY_UNSUPPORTED`).
- Allocations use distinct invoices, positive parent-currency amounts, total ≤ parent amount (`ACCOUNTING_ALLOCATION_INVALID`).
- Allocated invoices match partner, entity, currency, are not `draft`, and have enough open amount (`PLATFORM_RESOURCE_NOT_FOUND`, `ACCOUNTING_ALLOCATION_INVALID`, `ACCOUNTING_ALLOCATION_EXCEEDS_OPEN`).

### Chart of accounts and control accounts

- `code` is uppercase 1–32, unique per entity (`ACCOUNTING_ACCOUNT_CODE_DUPLICATE`). `name` is 1–128.
- `type` is `asset`, `liability`, `equity`, `revenue`, or `expense` (`ACCOUNTING_ACCOUNT_TYPE_INVALID`).
- `normalBalance` is `debit` for asset/expense, `credit` for liability/equity/revenue (`ACCOUNTING_NORMAL_BALANCE_INVALID`).
- `controlRole` is `inventory`, `wip`, `production_variance`, `ap`, `ar`, `tax`, `tax_output`, `tax_input`, `revenue`, `expense`, `gr_ir`, `bank`, or `fx_gain_loss` (`ACCOUNTING_CONTROL_ROLE_INVALID`).
- Update changes `name`, `controlRole`, and `active`; needs `active` and `If-Match`; null keeps a field; empty `controlRole` clears it.
- Account reads, updates, and control-role in-use checks address one legal entity. Active posting rules and posted journal lines in another entity do not block a change in this entity.
- Active-rule control accounts keep role and stay active (`ACCOUNTING_CONTROL_ACCOUNT_IN_USE`); posted-line accounts stay active (`ACCOUNTING_ACCOUNT_IN_USE`).
- Provision seeds assets/liabilities: `1010` bank, `1100` cash, `1200` ar, `1210` gr_ir, `1300` inventory, `1310` wip, `2100` ap, `2200` tax_output, `2210` tax_input.
- Provision seeds revenue/expense: `4000` revenue, `4100` expense, `4101` expense control, `4900` fx_gain_loss, `5100` cost of goods sold, `5200` inventory adjustment, `5300` scrap expense, `5400` standard cost variance.
- Provision seeds rules: `inventory.goods_receipt`, `inventory.goods_receipt_reversal`, `inventory.goods_issue`, `inventory.production_output`, `inventory.production_issue`, `inventory.sales_return_receipt`, `inventory.adjustment_gain`, `inventory.adjustment_loss`, `inventory.scrap`, `inventory.purchase_price_variance_loss`, `inventory.purchase_price_variance_gain`, `inventory.standard_cost_revaluation_loss`, `inventory.standard_cost_revaluation_gain`, `manufacturing.wip_absorption`, `manufacturing.wip_variance_gain`, `manufacturing.wip_variance_loss`.
- Existing legal entities receive `5400` and the four standard-cost variance rules during migration when their chart has `1210` and `1300`.

### Bulk import chart and opening balances

- `accounting.chart_of_accounts` requires `accounting.account.manage`; columns `legalEntityId,code,name,type,normalBalance,controlRole`; required `legalEntityId,code,name,type,normalBalance`.
- Chart rows require an active legal entity in caller scope, uppercase code 1–32, name 1–128, a known account type, a known normal balance matching asset/expense debit or liability/equity/revenue credit, and an optional known control role; validation rejects `ACCOUNTING_ACCOUNT_TYPE_INVALID`, `ACCOUNTING_NORMAL_BALANCE_INVALID`, `ACCOUNTING_CONTROL_ROLE_INVALID`, or `ACCOUNTING_LEGAL_ENTITY_INACTIVE`.
- Chart import rejects a code repeated within the file or already present for the legal entity with `ACCOUNTING_ACCOUNT_CODE_DUPLICATE`; commit creates active accounts in one transaction and audits `accounting.account.create` per account.
- `accounting.opening_balances` requires `accounting.journal.post`; columns `legalEntityId,entryDate,accountCode,debit,credit,description`; required `legalEntityId,entryDate,accountCode,debit,credit`.
- Opening-balance rows require an active legal entity in caller scope, `yyyy-MM-dd` entry date, uppercase account code 1–32, non-negative debit and credit with exactly one positive direction, and optional description up to 256 characters; failures reject `ACCOUNTING_ENTRY_DIRECTION_INVALID`, `ACCOUNTING_AMOUNT_SIGN_INVALID`, or `PLATFORM_SETTING_VALUE_INVALID`.
- Each row's account must exist for the entity and be active, and must not be a manual-journal restricted control account (`ar`, `ap`, `inventory`, `wip`, `gr_ir`, `production_variance`); failures reject `ACCOUNTING_ACCOUNT_MISSING`, `ACCOUNTING_ACCOUNT_INACTIVE`, or `ACCOUNTING_MANUAL_JOURNAL_ACCOUNT_RESTRICTED`.
- Opening balances group by legal entity and entry date. A group with any invalid row marks every row invalid; an otherwise valid group needs at least two lines with equal rounded debit and credit totals and a non-zero total, else `ACCOUNTING_UNBALANCED`.
- Commit creates one posted `opening_balance` journal per balanced group in the entity currency with description `Opening balances`, source document type `opening_balance`, and deterministic idempotency keys derived from the import job, entity, and entry date; an open fiscal period is required (`ACCOUNTING_PERIOD_CLOSED`). Commit audits `accounting.journal.import` per journal and returns the number of imported lines.

### Posting rules and account determination

- Registered event types only (`PLATFORM_SETTING_VALUE_INVALID`), including the Inventory accounting events and the standard-cost purchase-price variance and revaluation events.
- Rule accounts are active in the entity chart (`ACCOUNTING_ACCOUNT_MISSING`, `ACCOUNTING_ACCOUNT_INACTIVE`). Control accounts are active and control-role (`ACCOUNTING_CONTROL_ACCOUNT_MISSING`).
- Create supersedes the active version; first version is 1. Concurrent activation fails `ACCOUNTING_POSTING_RULE_VERSION_CONFLICT`.
- New version needs `If-Match`. No active version fails `ACCOUNTING_POSTING_RULE_SUPERSEDED`; unknown rule fails `PLATFORM_RESOURCE_NOT_FOUND`.
- Create and new-version responses emit `ETag`; the new-version endpoint accepts `legalEntityId` and rejects another entity's rule with `PLATFORM_RESOURCE_NOT_FOUND`.
- Version query needs `accounting.read`; returns versions with account codes, times, active flag; optional `legalEntityId` narrows lookup and a mismatch fails `PLATFORM_RESOURCE_NOT_FOUND`. Account codes resolve only within the rule's legal entity.
- Posting resolves the active entity rule and stores `postingRuleVersion` (`ACCOUNTING_POSTING_RULE_MISSING` when absent). Other journals store 1.

### Operational posting contract

- Request: tenant, actor, entity, source module 1–48, source type 1–64, source id, event type 1–64, key 1–200.
- Missing fields fail `ACCOUNTING_POSTING_REQUEST_INVALID`; bad key fails `PLATFORM_SETTING_VALUE_INVALID`.
- Key replay must match source (`ACCOUNTING_IDEMPOTENCY_KEY_REUSED`); source replay returns original; neither creates a second entry.
- Active entity (`ACCOUNTING_LEGAL_ENTITY_INACTIVE`); 3-letter uppercase currency; foreign currency needs rate ≤ date (`ACCOUNTING_CURRENCY_UNSUPPORTED`).
- Date in open period (`ACCOUNTING_PERIOD_CLOSED`).
- ≥ 1 amount (`ACCOUNTING_POSTING_AMOUNT_MISSING`), each positive (`ACCOUNTING_AMOUNT_SIGN_INVALID`).
- Each amount writes base-currency debit and credit on rule accounts with dimensions.
- Entry balances (`ACCOUNTING_UNBALANCED`); rule accounts active (`ACCOUNTING_ACCOUNT_INACTIVE`).
- `LockPeriod` converts instant to entity local date, locks period, requires `open`, returns disposable lock; disposal rolls back.
- Callers post in transaction; rejection rolls back caller; goods receipt and supplier invoice lock period before order row.
- Inventory commits `accountingStatus = pending`, calls Accounting later; success sets `posted` with journal reference.
- Failure sets `failed`, stores code, returns `409 INVENTORY_ACCOUNTING_PENDING` with `accountingCode`.
- Retry reuses stored event type, source, amount, key; scrap uses `inventory.scrap` and `inventory:scrap:{dispositionId}`. Standard-cost receipts retry the primary posting and then the stored purchase-price variance posting with a derived deterministic variance key; standard-cost revaluation postings retry their revaluation event and owned delta.
- Inventory sweeper (`Inventory:AccountingRetryMinutes`, default 2) retries pending/failed postings in posting order; failures log for next sweep.
- Rejected postings persist with typed codes.

### Manual journals and reversals

- Create needs active entity, currency, reason 1–512 (`ACCOUNTING_REASON_REQUIRED`), ≥ 2 lines (`ACCOUNTING_UNBALANCED`); date in open period (`ACCOUNTING_PERIOD_CLOSED`).
- `GET /api/v1/journal-entries/export` requires `accounting.read` at `legalEntityId` and accepts `fiscalPeriodId`, `status` (`draft` or `posted`), `sourceDocumentId`, `sourceDeliveryId`, and `format` (`json` default or `csv`; other values fail `PLATFORM_SETTING_VALUE_INVALID` with `fields.format`). Filters and validation match `GET /journal-entries` without pagination, ordered by `createdAt` then id.
- JSON export returns the matching journal entry views as an array. CSV export returns UTF-8 with BOM, quoted cells, formula-injection protection, a `Field,Value` metadata block (report, tenant, legal entity, filters, journal count), a blank line, and headers `Number,Status,EventType,EntryDate,Currency,TransactionCurrency,ExchangeRate,AccountCode,LineDescription,Debit,Credit,Dimensions,SourceModule,SourceDocumentType,SourceDocumentId,SourceDocumentNumber,Reason,PostedAt,CorrelationId,ReversesEntryId`, one row per journal line (entries without lines emit one row with blank line columns). File name is `general-ledger-<yyyyMMdd-HHmmss>.csv`.
- Line account exists (`ACCOUNTING_ACCOUNT_MISSING`) and is active (`ACCOUNTING_ACCOUNT_INACTIVE`).
- Restricted controls `ar`, `ap`, `inventory`, `wip`, `gr_ir`, `production_variance` fail `ACCOUNTING_MANUAL_JOURNAL_ACCOUNT_RESTRICTED`.
- Amounts ≥ 0 (`ACCOUNTING_AMOUNT_SIGN_INVALID`); each line has one direction (`ACCOUNTING_ENTRY_DIRECTION_INVALID`), journal currency (`ACCOUNTING_CURRENCY_UNSUPPORTED`), equal debit/credit totals (`ACCOUNTING_UNBALANCED`).
- Line description ≤ 256; journal description/reason ≤ 512; number collision fails `ACCOUNTING_JOURNAL_NUMBER_CONFLICT`.
- Create stores `draft`, source `Accounting`/`manual_journal`, number, reason.
- Update changes `description`, `reason`, or `entryDate`; null keeps a value; empty description or missing reason fails.
- Posted update fails `ACCOUNTING_POSTED_IMMUTABLE`; date change needs open period (`ACCOUNTING_PERIOD_CLOSED`).
- Post needs key 1–200 and `If-Match`; same-key replay returns entry; another entry fails `ACCOUNTING_IDEMPOTENCY_KEY_REUSED`.
- Non-draft fails `ACCOUNTING_ENTRY_IMMUTABLE`; post revalidates reason, period, active accounts, restriction, balance.
- Separate poster needed when active `journal_entry` approval has `segregation_required = true` effective ≤ entry date; self-post fails `WORKFLOW_SELF_APPROVAL_FORBIDDEN`.
- Foreign currency converts lines at effective-date rate (`ACCOUNTING_CURRENCY_UNSUPPORTED`); post adjusts largest line for rounding.
- Post stores `posted`, `currency`, `transactionCurrency`, `exchangeRate`, poster, time; writes `JournalEntryPosted`.
- Reverse needs `If-Match`, key, date, reason 1–512.
- Only posted manual journals (`sourceModule = Accounting`, `sourceType = manual_journal`) reverse; draft fails `ACCOUNTING_ENTRY_NOT_POSTED`.
- System entries/existing reversals fail `ACCOUNTING_POSTED_IMMUTABLE` unless same key replays.
- Reversal date in open period (`ACCOUNTING_PERIOD_CLOSED`); original currency equals base (`ACCOUNTING_CURRENCY_UNSUPPORTED`).
- Reversal mirrors lines; stores `posted`, `reversalOfEntryId`, source `Accounting`/`journal_entry` with original id, event `journal_reversal`, plus rule, delivery, and match references.
- Reverse writes `JournalEntryReversed`; original unchanged.

### Supplier invoices and three-way match

- Create needs supplier (`PLATFORM_RESOURCE_NOT_FOUND`), number 1–64, due date ≥ invoice date.
- Identity: tenant, supplier, number. Same gross/currency returns original with `duplicate = true`; other gross/currency fails `ACCOUNTING_DUPLICATE_INVOICE`.
- Lines need item, positive quantity, uom 1–16, non-negative price, active `input` tax code, description ≤ 256, role `expense`/`gr_ir` (default `gr_ir` when the invoice references a purchase order or goods receipt, else `expense`; explicit roles are honored). Bad role: `PLATFORM_SETTING_VALUE_INVALID`.
- Post resolves an empty line role with the same default before selecting the debit account.
- Tax errors: missing `ACCOUNTING_TAX_CODE_MISSING`; unknown/inactive `ACCOUNTING_TAX_CODE_NOT_FOUND`; wrong kind `ACCOUNTING_TAX_CODE_INVALID`. Gross positive (`ACCOUNTING_AMOUNT_SIGN_INVALID`).
- Draft stores `openAmount = 0`, `supplier_invoice` number, `matchReferenceId` from request or receipt; `overrideReason` stored but ignored on post.
- Post calls `IProcurementMatching.Evaluate`; `exception` fails `PROCUREMENT_MATCH_EXCEPTION_OPEN` with no AP entry.
- Procurement clears exceptions only with `procurement.match.override` and a line reason.
- Post debits net to `expense`/`gr_ir`, tax to tax route, credits AP gross, stores match reference on journal.
- Post stores `posted`, `openAmount = gross`, journal reference, one `input` tax transaction per line.
- Post writes `SupplierInvoicePosted` (`outstandingAmount = gross`) and calls `IPurchaseOrderInvoicing.RecordSupplierInvoice` when order or receipt links.
- Concurrent duplicate fails `ACCOUNTING_POSTING_CONFLICT` or returns posted invoice.

### Supplier payments

- Create needs supplier, bank code 1–32, positive amount (`ACCOUNTING_AMOUNT_SIGN_INVALID`), and ≥ 1 allocation.
- Draft stores a `supplier_payment` number and allocations.
- Optional `withholdingTaxCode` selects an active `withholding` tax code for the tenant and legal entity; unknown, inactive, wrong-kind, or unrouteable withholding codes fail `ACCOUNTING_WITHHOLDING_INVALID` (422) with `fields.withholdingTaxCode`.
- Withholding base is the sum of allocated payment amounts in the payment currency; withholding tax is `round(base * rate)` at money precision using the stored fractional rate. Withholding must be greater than 0 and less than the payment amount; otherwise fail `ACCOUNTING_WITHHOLDING_INVALID` (422).
- The draft stores withholding tax code, base, amount, and active routing account; `netCashAmount = amount - withholdingTaxAmount`. Allocations and invoice reductions remain based on the payment amount; withholding does not reduce allocated invoice amounts.
- Omitting `withholdingTaxCode` preserves the existing payment behavior and leaves withholding fields empty.
- Post locks/revalidates invoices, reduces open amounts, sets `partially_paid` or `paid`.
- Post withholds: debits AP for the full payment amount, credits bank/cash for net cash, and credits the withholding tax payable account for the withholding amount. Foreign-currency payments convert the net bank and withholding credits at the settlement rate while retaining the existing AP carrying and FX gain/loss treatment.
- Withholding post writes one `TaxTransaction` row with direction `withholding`, tax code, rate, `taxableAmount = base`, `taxAmount = withholding`, account, jurisdiction/report-code snapshots, source document type `supplier_payment`, source document id `paymentId`, and source reference payment number; recoverable is `false` and no input tax is recorded.
- Post stores `posted` with journal reference and writes `SupplierPaymentPosted` with `paidAmount`, `netCashAmount`, optional withholding fields, and `allocationCount`.
- Supplier payment views and list include `withholdingTaxCode`, `withholdingTaxBase`, `withholdingTaxAmount`, `withholdingAccountId`, and `netCashAmount`.

### Supplier notes

- Kind `credit`/`debit` (`PLATFORM_SETTING_VALUE_INVALID`); create needs supplier and `correctsInvoiceId` (`ACCOUNTING_NOTE_SOURCE_REQUIRED`).
- Invoice matches supplier, entity, currency; status `posted`/`partially_paid`, or `paid` for debit; else `ACCOUNTING_NOTE_INVOICE_INVALID`.
- Credit gross ≤ open amount (`ACCOUNTING_CREDIT_NOTE_EXCEEDS_INVOICE`).
- Lines: positive quantity, unit price, net; active `input` tax code; description 1–256; role `expense`/`gr_ir`; reason 1–512; gross > 0.
- Draft stores `supplier_credit_note`/`supplier_debit_note` number; post revalidates invoice and credit limit under lock.
- Credit debits AP gross (partner dimension), credits role accounts net and tax route, reduces open amount.
- Debit debits role accounts and tax route, credits AP gross (partner dimension), increases open amount.
- Tax transactions use direction `input`, negative for credit, positive for debit.
- Post updates open amount/status, stores `posted`, writes `SupplierNotePosted` with `invoiceOpenAmount` and `invoiceStatus`.

### Customer invoices and receipts

- Create needs customer (`PLATFORM_RESOURCE_NOT_FOUND`) and lines: item, positive quantity, uom 1–16, non-negative price, active `output` tax code, description ≤ 256.
- Tax errors match supplier invoices; gross > 0.
- Term from request or customer credit profile; unknown/inactive term fails `MASTERDATA_PAYMENT_TERM_UNKNOWN`.
- Due date from invoice date and term, else invoice date; number uses `customer_invoice` type.
- Invoice stores delivery id and number; one invoice per tenant and delivery.
- Repeat after posting returns original; repeat with draft fails `ACCOUNTING_DUPLICATE_INVOICE`.
- Direct create stores `draft` with `openAmount = 0`; `ICustomerInvoicing.RequestInvoice` creates and posts in one transaction, returning id, number, net, tax, total, currency.
- Post debits AR gross, credits `revenue` net and tax routes per line.
- Post stores `posted`, `openAmount = gross`, journal reference, one `output` tax transaction per line.
- Post stores `sourceDeliveryId`, no cost of goods sold; foreign currency stores `transactionCurrency` and `exchangeRate`.
- Post writes `CustomerInvoicePosted` (`outstandingAmount = gross`, delivery, due date, terms, tax registration).
- Receipt create needs customer, bank code 1–32, value date, positive amount, optional allocations.
- Draft stores `customer_receipt` number, allocations, `unappliedAmount = amount - allocated`.
- Post locks/revalidates invoices, reduces open amounts, sets `partially_paid`/`paid`, leaves unapplied remainder.
- Post stores `posted`, journal reference; writes `CustomerReceiptPosted` with `receivedAmount`, `unappliedAmount`, `allocationCount`.

### Customer credit notes and return crediting

- Create needs customer and `correctsInvoiceId` (`ACCOUNTING_NOTE_SOURCE_REQUIRED`).
- Invoice matches customer, entity, currency; status `posted`/`partially_paid`/`paid`; else `ACCOUNTING_CREDIT_NOTE_INVOICE_INVALID`.
- Gross ≤ `grossAmount - creditedAmount` (`ACCOUNTING_CREDIT_NOTE_EXCEEDS_INVOICE` with `remainingCreditableAmount`).
- Reason 1–512; lines: positive quantity, unit price, net; active `output` tax code; description ≤ 256.
- Create posts immediately as `posted`: debit `revenue` net, debit tax route, credit AR gross; write one negative `output` tax transaction per line.
- Post increases `creditedAmount`, reduces `openAmount` to ≥ 0, sets status `paid`/`partially_paid`/`posted`, writes `CustomerCreditNotePosted` with amounts, currency, status.
- Replay matches the stored request fingerprint over customer, entity, invoice, date, currency, reason, and lines; changed payload fails `ACCOUNTING_IDEMPOTENCY_KEY_REUSED`.
- `ICustomerReturnCrediting.CreditReturn` finds the latest `posted`, `partially_paid`, or `paid` delivery invoice for the customer, entity, and delivery.
- Return lines with no matching invoice line, or with no remaining quantity for the item, are skipped; returns null only when no line maps.
- Computes remaining quantity per invoice line from invoice quantity less credited quantities on existing credit notes for that invoice; distributes prior credit quantities across same-item invoice lines in line order.
- Maps return lines by item in line order; allocates requested quantity across remaining same-item invoice lines deterministically by line number.
- Uses each invoice line unit price, tax code, and description; when the item has multiple invoice lines, the credit line description appends the selected invoice line number.
- Rejects a line whose quantity exceeds the remaining creditable quantity for the item with `ACCOUNTING_CREDIT_NOTE_EXCEEDS_INVOICE`; other errors propagate.
- A paid invoice is credited through the credit note writer and returns the new credit note id and number; replay returns the existing credit note.

### Purchase return crediting

- `IPurchaseReturnCrediting.CreditReturn` posts journal, tax reversal, invoice update atomically.
- Finds latest `posted`/`partially_paid` supplier invoice for supplier, entity, order, item; uses invoice price/tax code else fallback price/request tax code.
- Debits AP (partner dimension) when invoice exists, else `gr_ir`; credits `inventory` at the Inventory movement value supplied by Procurement, or net when absent.
- When Inventory movement value differs from the supplier credit net, posts the difference to `5400` standard cost variance: inventory value above supplier net debits the variance account as a purchase-price variance loss, and inventory value below supplier net credits it as a purchase-price variance gain; if `5400` is absent or inactive, falls back to the active expense control account.
- Tax: credits tax route, writes one `input` tax transaction with negative taxable/tax.
- Reduces invoice open amount by gross when invoice exists; idempotent by `purchase_return` source and key; replay returns original journal id/number.

### Tax and jurisdiction mapping

- Create needs active entity, code 1–32, rate 0–1, kind `input`/`output`/`withholding`; code uppercase, unique per tenant/code (`ACCOUNTING_TAX_CODE_DUPLICATE`). `recoverable` and `isInclusive` default false; account starts active.
- A `withholding` tax code requires rate greater than 0 and at most 1, `recoverable = false`, and `isInclusive = false`; violations fail `PLATFORM_SETTING_VALUE_INVALID` with fields. A withholding tax code requires an active same-entity `accountId` (`ACCOUNTING_ACCOUNT_MISSING`).
- `accountId` references active same-entity account (`ACCOUNTING_ACCOUNT_MISSING`); for `input`/`output` without it, use `tax_output`/`tax_input` (`ACCOUNTING_CONTROL_ACCOUNT_MISSING`).
- `jurisdiction`: two uppercase country letters, default entity country; `reportCode`: ≤ 32 of `A-Z`, `0-9`, `.`, `_`, `-`, default code; invalid values fail `PLATFORM_SETTING_VALUE_INVALID`.
- Update needs `If-Match`; changes rate, kind, routing, recoverable, inclusive, active flag, jurisdiction, report code; null keeps field. Empty `accountId` clears routing for `input`/`output`; a withholding tax code cannot clear its required account. Version increments; no-op unchanged. Deactivation is rejected while active item settings or customer profiles reference the code with `MASTERDATA_TAX_CODE_IN_USE` (409).
- Rates round to 8 decimal places; outside 0–1 fails `PLATFORM_SETTING_VALUE_INVALID`; a withholding rate must be greater than 0.
- `GET /api/v1/tax-codes` filters by `legalEntityId` and optional `kind` (`input`, `output`, or `withholding`); an unknown kind fails `PLATFORM_SETTING_VALUE_INVALID`.
- Exclusive: `net = round(quantity * price)`, `tax = round(net * rate)`, `gross = round(net + tax)`.
- Inclusive: `gross = round(quantity * price)`, `net = round(gross / (1 + rate))`, `tax = round(gross - net)`.
- Every posted tax-bearing line writes one tax transaction keyed by tenant, entry, tax code, source line.
- Stores direction, rate, recoverable, taxable, tax, account, jurisdiction/report-code snapshots, source document, source line.
- Sources: posted supplier invoices, customer invoices, customer credit notes, supplier notes, purchase returns; corrections affect later postings only. Supplier payment withholding rows use direction `withholding` and are not recoverable input tax.
- `GET /api/v1/tax-reports` needs `accounting.read`, `legalEntityId`, `periodFrom`, `periodTo` (`periodTo ≥ periodFrom`). `periodFrom` and `periodTo` are required together, and the range cannot exceed one fiscal year; invalid values fail `PLATFORM_SETTING_VALUE_INVALID` with `fields`.
- `GET /api/v1/tax-reports/export` requires the same entity, period, permission, and validation rules as `/tax-reports`, plus optional `format` (`json` default or `csv`; other values fail `PLATFORM_SETTING_VALUE_INVALID` with `fields.format`). JSON returns the same `TaxReportView`; CSV returns UTF-8 with BOM, quoted cells, formula-injection protection, a `Field,Value` metadata block (report, legal entity id, period, currency, jurisdiction, total net, total tax, total gross, withholding tax, net payable), a blank line, and table headers `TaxCode,Rate,Direction,Recoverable,Jurisdiction,ReportCode,NetAmount,TaxAmount,GrossAmount,LineCount`, one row per report line. File name is `tax-report-<yyyyMMdd-HHmmss>.csv`.
- Report reads tax transactions in the entity and range and resolves each linked journal in the tenant. A missing journal or one from another legal entity fails `PLATFORM_RESOURCE_NOT_FOUND` with `fields.journalEntryId`; non-posted journals are excluded.
- Each transaction's taxable and tax amounts convert to the entity base currency through the linked posted journal `exchangeRate` (`1` when transaction currency equals base) with money rounding before grouping. Groups by jurisdiction, report code, tax code, rate, direction, recoverable; returns net, tax, gross, count, totals, `withholdingTax`, jurisdiction, and `netPayable` in base currency. Lines include direction `withholding` for supplier payment withholding. Zero-amount groups remain when backed by posted transactions.
- `totalNet`, `totalTax`, and `totalGross` sum all report lines, including withholding; `withholdingTax` is the base-currency tax total of direction `withholding` lines and is exposed separately. `netPayable = output tax - recoverable input tax`; withholding is not netted against VAT payable. Report writes no data.

### Tax invoices

- Issue needs `accounting.subledger.manage`, an active legal entity with `isVatRegistered = true`, and a customer invoice in `posted`, `partially_paid`, or `paid`; otherwise fail `ACCOUNTING_TAX_INVOICE_SELLER_NOT_VAT_REGISTERED` or `ACCOUNTING_TAX_INVOICE_INVOICE_INVALID`.
- Issue needs `Idempotency-Key`; the same key, customer invoice, transaction code, and issue date returns the original tax invoice; changed payload or another customer invoice fails `ACCOUNTING_IDEMPOTENCY_KEY_REUSED`.
- Issue rejects when the customer invoice already has an `issued` tax invoice (`ACCOUNTING_TAX_INVOICE_ACTIVE_EXISTS`); cancelled and replaced tax invoices do not block a new issue.
- Issue allocates `Number` through `IDocumentNumbering` with module `Accounting` and document type `tax_invoice`.
- Issue date defaults to the customer invoice date; a zero date fails `PLATFORM_SETTING_VALUE_INVALID`. Transaction code is 1–16 trimmed characters and defaults to `01`.
- Seller snapshot stores legal entity name, tax registration number, tax registration type, VAT registration flag, tax office code, and registered address at issue time. For Indonesian legal entities with a seller registration number, the type is `NPWP`.
- Buyer snapshot stores partner name, buyer tax registration number, and tax registration type from the customer invoice `taxRegistration`, else the customer credit settings tax registration. The type is resolved from the matching active partner tax registration (`NPWP` or `NIK`; Indonesian `VAT`/`OTHER` registrations map to `NPWP`), else null; explicit `NPWP`/`NIK` wins and an Indonesian partner registration number defaults to `NPWP` when no explicit type exists.
- Lines copy customer invoice lines in line order: source line, item, description, quantity, UOM, unit price, net, tax code, rate, tax, and gross; totals copy invoice net, tax, and gross.
- Issued tax invoice and line content is immutable; status is `issued`, `cancelled`, or `replaced`.
- Cancel needs `If-Match`, a reason 1–512 (`ACCOUNTING_REASON_REQUIRED`), and status `issued`; else `ACCOUNTING_TAX_INVOICE_STATUS_INVALID`.
- Cancel sets `cancelled`, stores reason, time, actor, increments version, and writes `TaxInvoiceCancelled`.
- Replace needs `If-Match`, `Idempotency-Key`, a reason 1–512, and status `issued`; else `ACCOUNTING_TAX_INVOICE_STATUS_INVALID`.
- Replace requires an active VAT-registered seller and a source customer invoice in `posted`, `partially_paid`, or `paid`.
- Replace allocates a new `tax_invoice` number and creates a new `issued` tax invoice with fresh seller, buyer, and line snapshots; transaction code and issue date default to the original values.
- Replace marks the original `replaced`, stores `replacedByTaxInvoiceId`, reason, time, actor, increments version, and links the replacement through `replacesTaxInvoiceId`.
- Replace replay with the same key, tax invoice, reason, transaction code, and issue date returns the original replacement; changed payload or another original fails `ACCOUNTING_IDEMPOTENCY_KEY_REUSED`.
- Issue and replacement write `TaxInvoiceIssued`; cancellation writes `TaxInvoiceCancelled`.
- `GET /api/v1/tax-invoices` needs `accounting.read` and `legalEntityId`; filters `customerId`, `customerInvoiceId`, and `status`, and uses cursor pagination ordered by issue time and id.
- `GET /api/v1/tax-invoices/{taxInvoiceId}` needs `accounting.read`; absence in the tenant answers `PLATFORM_RESOURCE_NOT_FOUND`.
- `GET /api/v1/tax-invoices/{taxInvoiceId}/export` needs `accounting.read`; `format` is `json` (default) or `csv`, else `ACCOUNTING_TAX_INVOICE_EXPORT_FORMAT_INVALID`.
- JSON export returns the tax invoice view; CSV export returns UTF-8 with BOM, one row per line, and invoice columns repeated per line, including `SellerTaxRegistrationType` and `BuyerTaxRegistrationType`.
- `GET /api/v1/tax-invoices/{taxInvoiceId}/document` needs `accounting.read` at the invoice legal entity and returns self-contained printable HTML (`text/html; charset=utf-8`) with `ETag` from the tax invoice version. Missing, foreign-tenant, or out-of-scope records answer `PLATFORM_RESOURCE_NOT_FOUND`. All tax-invoice statuses print their immutable snapshot. Indonesian legal-entity invoices render Bahasa Indonesia labels (`Faktur Pajak`, `Penjual`, `Pembeli`, `NPWP/NIK`, `Status PKP`, `DPP`, `PPN`) and the seller/buyer tax identity types; non-Indonesian entities render English labels. The document states that it is a printable copy, not automatic e-Faktur/Coretax submission, escapes every value, uses inline CSS only, and writes no rows.
- `GET /api/v1/tax-invoices/{taxInvoiceId}/efaktur` needs `accounting.read` at the invoice legal entity and is an export-only e-Faktur/Coretax boundary, not an automatic submission. The seller legal entity must be Indonesian (`countryCode = ID`, else `ACCOUNTING_EFAKTUR_SELLER_NOT_INDONESIAN`), the snapshot must be VAT-registered/PKP (else `ACCOUNTING_TAX_INVOICE_SELLER_NOT_VAT_REGISTERED`), and status must be `issued` (else `ACCOUNTING_TAX_INVOICE_STATUS_INVALID`). `format` is `json` (default) or `csv`, else `ACCOUNTING_TAX_INVOICE_EXPORT_FORMAT_INVALID`.
- JSON e-Faktur export returns `schema = manufacturingworks.efaktur.v1`, a boundary note, document number, status, issue date, transaction code, currency, seller/buyer party objects with tax identity type and registration number, and lines with item code/id, description, packed quantity/UOM, unit price, tax code/rate, and net/tax/gross amounts. CSV returns UTF-8 with BOM and one row per line with the same fields flattened (`Schema,DocumentNumber,Status,IssueDate,TransactionCode,Currency,SellerName,SellerTaxIdentityType,SellerTaxRegistrationNumber,SellerTaxOfficeCode,SellerAddress,SellerIsVatRegistered,BuyerName,BuyerTaxIdentityType,BuyerTaxRegistrationNumber,LineNo,ItemCode,ItemId,Description,Quantity,Uom,UnitPrice,TaxCode,TaxRate,NetAmount,TaxAmount,GrossAmount`) as `efaktur-<number>.csv`. Neither response writes Accounting rows.
- `GET /api/v1/tax-invoices/{taxInvoiceId}/invoice-now` needs `accounting.read` at the invoice legal entity and is an export-only Singapore InvoiceNow boundary; the seller legal entity must have `countryCode = SG` (`ACCOUNTING_INVOICENOW_SELLER_NOT_SINGAPORE`), be GST-registered (`ACCOUNTING_INVOICENOW_SELLER_NOT_GST_REGISTERED`), and the snapshot must be `issued` (`ACCOUNTING_TAX_INVOICE_STATUS_INVALID`). `format` is `json` (default) or `xml`, else `ACCOUNTING_TAX_INVOICE_EXPORT_FORMAT_INVALID`. JSON returns `schema = manufacturingworks.invoicenow.v1`, boundary note, document details, seller/buyer party snapshots with UEN registration, and lines; XML returns a self-contained UBL 2.1 Invoice (PINT SG customization) with GST tax totals and lines. No automatic access-point submission occurs.
- `GET /api/v1/tax-reports/sg-gst` needs `accounting.read` at a Singapore legal entity (`ACCOUNTING_SG_GST_ENTITY_REQUIRED` otherwise), entity, period, and optional `format` (`json` default or `csv`). It aggregates posted tax transactions converted to SGD into standard-rated, zero-rated, and exempt supplies, taxable purchases, output tax, input tax, and net GST payable, plus grouped tax lines; CSV repeats the metadata block and line table. The adapter is export-only and never submits to IRAS.
- `GET /api/v1/customer-invoices/{customerInvoiceId}/paynow` needs `accounting.read` at the invoice legal entity. It is available only for Singapore entities (`ACCOUNTING_PAYNOW_ENTITY_REQUIRED`), with a registered UEN (`ACCOUNTING_PAYNOW_UEN_REQUIRED`), an SGD invoice (`ACCOUNTING_PAYNOW_CURRENCY_UNSUPPORTED`), and posted or partially paid status with open balance (`ACCOUNTING_PAYNOW_INVOICE_NOT_PAYABLE`). It returns `schema = manufacturingworks.paynow.v1`, boundary note, invoice number, payee name and UEN, open amount, bill reference, and `transferType = paynow`; it never initiates or confirms a payment.
- Tax invoices write no journal entry or tax transaction; the posted customer invoice remains the ledger record.

### Coretax submission boundary

- `POST /api/v1/tax-invoices/{taxInvoiceId}/coretax-submissions` needs `accounting.tax.submit` at the invoice legal entity and `Idempotency-Key`. It accepts only an `issued` tax invoice for an Indonesian (`countryCode = ID`) PKP seller; otherwise it fails with `ACCOUNTING_EFAKTUR_SELLER_NOT_INDONESIAN`, `ACCOUNTING_TAX_INVOICE_SELLER_NOT_VAT_REGISTERED`, or `ACCOUNTING_TAX_INVOICE_STATUS_INVALID`. Replaying the same key returns the stored submission with HTTP 200 and ETag; changed keys or payloads fail `ACCOUNTING_IDEMPOTENCY_KEY_REUSED`.
- A submission snapshots the e-Faktur JSON payload (`schema = manufacturingworks.efaktur.v1`) and starts `pending` with version 1, attempt count 0, requester, and requested timestamp. Each tax invoice has at most one active submission (`pending`, `submitted`, or `accepted`); another queue request fails 409 `ACCOUNTING_CORETAX_SUBMISSION_ACTIVE` with the existing `submissionId` and status. Failed, rejected, or cancelled submissions allow a new attempt. Queueing writes `TaxInvoiceCoretaxSubmissionRequested` and audits.
- `GET /api/v1/tax-invoices/{taxInvoiceId}/coretax-submissions` and `/{submissionId}` need `accounting.read` at the invoice entity; lists use cursor pagination ordered by id and filter by `status` (`pending`, `submitted`, `accepted`, `rejected`, `failed`, `cancelled`). `POST /{submissionId}/cancel` needs `accounting.tax.submit`, `If-Match`, and a `pending` or `submitted` submission; it sets `cancelled`, completion time, message `Cancelled before completion.`, increments version, emits `TaxInvoiceCoretaxSubmissionCompleted`, and audits.
- Adapter endpoints use `accounting.tax.submit`; `GET /api/v1/integration/coretax/submissions` is cursor-paginated, filters by `status` and `legalEntityId`, and is restricted to permitted legal entities. `GET /api/v1/integration/coretax/submissions/{submissionId}` returns the submission plus the stored e-Faktur payload. `POST /{submissionId}/claim` needs `If-Match`, only accepts `pending`, sets `submitted`, increments attempt count, records claim time and actor, and returns the payload and updated ETag. `POST /{submissionId}/result` needs `If-Match` and a `submitted` submission, accepts `status` `accepted`/`rejected`/`failed`, optional `externalSubmissionId` (required for `accepted`, max 256), and `message` (required for `rejected`/`failed`, max 1000). It sets completion time, status, external id and message, increments version, emits `TaxInvoiceCoretaxSubmissionCompleted`, and audits. Repeating the identical terminal result returns the current view without a new write. No endpoint calls the DJP Coretax network directly; an adapter claims the payload and reports the result.
 
### Posted document output
- `GET /api/v1/customer-invoices/{customerInvoiceId}/document`, `GET /api/v1/customer-credit-notes/{customerCreditNoteId}/document`, and `GET /api/v1/supplier-invoices/{supplierInvoiceId}/document` require entity `accounting.read` and return self-contained printable HTML with content type `text/html; charset=utf-8` and an `ETag` from the record version. Missing, foreign-tenant, or out-of-scope legal-entity records answer `PLATFORM_RESOURCE_NOT_FOUND` (404); a session without `accounting.read` answers `PLATFORM_PERMISSION_DENIED` (403).
- Only `posted`, `partially_paid`, and `paid` customer invoices, customer credit notes, and supplier invoices can be printed. Draft or any other status rejects with `DOCUMENT_NOT_POSTED` and HTTP 409, with `fields.status` carrying the stored status.
- Customer invoice documents are rendered as tax invoices showing invoice number, status, version, invoice and due dates, legal entity name, registered address, tax registration and VAT registration, customer identity, buyer tax registration, delivery reference, lines with item code and name, quantity, UOM, unit price, tax code, tax rate, net, tax, and gross amounts, a tax breakdown grouped by tax code and rate, totals, outstanding amount, and signature blocks.
- Customer credit note documents show credit note number, status, version, credit date, legal entity and customer details, the original customer invoice number and date, reason, lines with item code and name, quantity, UOM, unit price, tax code, net, tax, and gross amounts, tax breakdown, totals, and signature blocks.
- Supplier invoice documents print the posted supplier invoice record with internal number, supplier document number, status, version, dates, payment terms, purchase order and goods receipt references, legal entity and supplier details, itemized lines with tax code, rate, and amounts, tax breakdown, totals, outstanding amount, and signature blocks. Supplier invoice output is labelled as a posted supplier invoice and is not presented as a tax invoice issued by the legal entity.
- Rendered documents escape every value, use inline print CSS only, reference no external styles, scripts, images, or other resources, format values through shared invariant helpers, and write no Accounting rows. Each endpoint loads its own lines through the Accounting context and resolves legal entity, partner, and item details through module contracts rather than reading other module tables.

### Transaction currency and FX

- Currency: 3 uppercase letters (`PLATFORM_SETTING_VALUE_INVALID`).
- Base postings store `currency = baseCurrency`, `transactionCurrency = currency`, `exchangeRate = 1`.
- Foreign postings resolve rate to base ≤ date (`ACCOUNTING_CURRENCY_UNSUPPORTED`), store base currency, transaction currency, rate, converted base amounts.
- Conversion multiplies by rate, rounds to 4 decimal places; imbalance adjusts largest debit/credit line.
- Base settlement debits AP/credits bank for payments; debits bank/credits AR for receipts.
- Foreign settlement values AP/AR at booked rate, bank at settlement rate; difference posts to active `fx_gain_loss` (`ACCOUNTING_CONTROL_ACCOUNT_MISSING`).

### FX revaluation

- `POST /api/v1/fx-revaluations/run` needs active entity and as-of date.
- Selects supplier/customer invoices with `openAmount > 0`, status `posted`/`partially_paid`, non-base currency.
- Booked rate from invoice journal, closing rate effective ≤ as-of; missing either fails `ACCOUNTING_CURRENCY_UNSUPPORTED`.
- First run carrying = open amount × booked rate; later = prior carrying minus later payments/receipts at booked rate.
- Target = open amount × closing rate; difference = target minus carrying.
- One journal on as-of; AP loss debits `fx_gain_loss`, credits AP; AP gain debits AP, credits `fx_gain_loss`.
- AR gain debits AR, credits `fx_gain_loss`; AR loss debits `fx_gain_loss`, credits AR.
- Source `fx_revaluation`, event `fx_revalued`, stable source per entity/date; key `fx-revaluation:{legalEntityId:N}:{asOfDate:yyyy-MM-dd}`.
- One `FxRevaluationCarrying` per document stores open amount, target carrying, date, journal; rates return 8 decimals, amounts 4.
- Same entity/date repeat returns the same journal.

### Fixed assets

- Code is uppercase 1–32, unique per entity; name 1–128; `category` ≤ 64; `locationNote` ≤ 256.
- `placedInServiceDate` ≥ `acquisitionDate`; cost > 0; salvage 0 to cost; life ≥ 1 month.
- Cost/salvage in base currency; asset, accumulated, expense accounts are 3 distinct active entity accounts.
- Create stores `active`, posts no journal.
- Depreciation needs as-of date; applies to `active` assets only.
- Base = cost - salvage; months elapsed = service month through as-of inclusive, clamped 0 to life.
- Target = base at full life, else `min(base, round(base * months / life))`; charge = target minus accumulated, minimum 0.
- Run posts one journal for positive charges (debit expense, credit accumulated); source `fixed_asset_depreciation`, event `fixed_asset_depreciated`, key `depreciation:{legalEntityId:N}:{asOfDate:yyyy-MM-dd}`.
- Run updates accumulated and `lastDepreciatedThrough`; same-date replay idempotent.
- Retire needs `If-Match`, reason 1–512; only `active` assets retire (`ACCOUNTING_ASSET_NOT_ACTIVE`); sets `retired`, stops depreciation, keeps register row.
- Dispose needs `If-Match`, date, non-negative base proceeds, proceeds account; `active`/`retired` only (`ACCOUNTING_ASSET_NOT_ACTIVE`).
- Create, get, retire, and dispose emit `ETag`; missing `If-Match` fails `PLATFORM_PRECONDITION_REQUIRED`. Depreciation account lookup is restricted to the asset's legal entity.
- Disposal date ≥ `placedInServiceDate`; active assets catch up depreciation through disposal month.
- Book value = cost - accumulated including catch-up; result = proceeds - book value.
- Disposal journal debits expense and credits accumulated for catch-up, debits accumulated total, and debits proceeds for positive proceeds.
- Disposal debits expense for loss or credits expense for gain, and credits asset cost.
- Source `fixed_asset`, event `fixed_asset_disposed`, key `fixed-asset-disposal:{fixedAssetId:N}`; stores `disposed`, accumulated, last date, disposal date, proceeds.

### Online payments and provider settings

- `GET /api/v1/payment-providers` returns the provider catalog to any authenticated session: `instructionEnvironment` (`production` on a Production host, otherwise `sandbox`), and each adapter's code, name, description, callback path and absolute callback URL plus a `callbacks` list of labeled callback paths and absolute URLs with descriptions, credential field descriptors including whether a field is multiline, and supported QRIS/virtual account methods with bank codes. The callback URL prefix comes from `Api:PublicUrl` when configured, otherwise the API request origin.
- Provider settings are read with `GET /api/v1/payment-provider-settings?legalEntityId={id}` and written with `PUT /api/v1/payment-provider-settings`. `provider` must be a supported adapter (`midtrans`, `xendit`, `doku`, or `bca`, otherwise `ACCOUNTING_PAYMENT_PROVIDER_UNSUPPORTED`), `environment` must be `sandbox` or `production`, and updates require `accounting.account.manage` at the legal entity (`PLATFORM_SCOPE_FORBIDDEN` or `PLATFORM_PERMISSION_DENIED`). Settings are unique per tenant, entity, provider, and environment. Views expose `configuredFields`, `credentialVersion`, `isActive`, and `version`; they never reveal credential values. Updating an existing setting requires `If-Match` with its current version (`PLATFORM_PRECONDITION_REQUIRED` without it, `PLATFORM_CONCURRENCY_CONFLICT` on stale versions); first configuration creates version 1 without `If-Match`. Responses carry `ETag` with the stored version.
- The request carries a `credentials` object keyed by the provider's catalog fields. Unknown or duplicate fields, missing required fields, values longer than the field maximum, control characters, and colons on fields that disallow them fail `ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID` with credential field errors; multiline fields accept line breaks but no other control characters. A blank submitted value on update keeps the stored value; first configuration requires every required field. Credentials are encrypted as one Data Protection payload before storage; existing encrypted Midtrans server-key rows remain readable as `serverKey`. DOKU requires `clientId` and `secretKey`, and its callback verification snapshot binds both values. BCA requires `companyCode` (1 to 8 digits), `clientId`, `clientSecret`, and `bcaPublicKey` (PEM or base64 SubjectPublicKeyInfo RSA public key of at least 2048 bits) and accepts optional 5-digit `subCompany` defaulting to `00000`; its callback verification snapshot stores `clientSecret`. Changing credential values increments `credentialVersion`; changing only `isActive` increments `version` but not `credentialVersion`. Settings changes are audited as `accounting.payment_provider.created` or `accounting.payment_provider.updated` without secret values.
- `POST /api/v1/customer-invoices/{customerInvoiceId}/payment-instructions` requires `Idempotency-Key`, `accounting.subledger.manage` at the invoice entity, an active Indonesian (`countryCode = ID`) legal entity, an IDR invoice in `posted` or `partially_paid` status with a positive whole-rupiah open amount (`ACCOUNTING_PAYMENT_JURISDICTION_UNSUPPORTED`, `ACCOUNTING_PAYMENT_CURRENCY_UNSUPPORTED`, `ACCOUNTING_PAYMENT_INVOICE_NOT_PAYABLE`, `ACCOUNTING_PAYMENT_AMOUNT_UNSUPPORTED`), a supported provider, and an active provider setting for the deployment's instruction environment (`ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED` with provider and environment fields when absent).
- `method` is `qris` or `va` and must be supported by the selected provider (`ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED`). Virtual accounts require a bank code from that provider's catalog banks; QRIS rejects `bankCode`. Midtrans supports `bca`, `bni`, `bri`, `permata`, `cimb`, `danamon`, `bsi`, `mandiri`, `seabank`, and `saqu` virtual accounts; Xendit supports `bca`, `bni`, `bri`, `bsi`, `cimb`, `mandiri`, and `permata` virtual accounts; DOKU supports `bca`, `bni`, `bri`, `bsi`, `cimb`, `danamon`, `mandiri`, `permata`, `btn`, `bnc`, `bss`, `bjb`, `sinarmas`, and `doku` virtual accounts; direct BCA supports only virtual accounts with bank code `bca`. `bankAccountCode` is required (1–32 characters) and identifies the bank account that the eventual receipt credits.
- Creation allocates a `payment_instruction` (`PINT`) number, generates a `MW{guid:N}` provider reference, and calls the selected adapter with the exact whole-rupiah amount and selected method: Midtrans Snap on the environment's Snap host with the enabled payment type, Xendit `POST https://api.xendit.co/sessions` with `session_type = PAY`, `mode = PAYMENT_LINK`, `country = ID`, and the selected `allowed_payment_channels` code, or DOKU Checkout `POST https://api-sandbox.doku.com/checkout/v1/payment` or `https://api.doku.com/checkout/v1/payment` with `order.amount`, `order.invoice_number = reference`, `order.currency = IDR`, `payment.payment_due_date = 60`, and the selected DOKU `payment_method_types` value. DOKU requests carry `Client-Id`, `Request-Id`, UTC `Request-Timestamp`, and `Signature` = `HMACSHA256=` plus base64 HMAC-SHA256 of the secret key over newline-joined `Client-Id`, `Request-Id`, `Request-Timestamp`, `Request-Target` (`/checkout/v1/payment`), and `Digest` (base64 SHA-256 of the exact request body). Hosted-checkout adapter responses must return a provider reference and an HTTPS hosted-page URL on the environment's allowed provider host; Midtrans uses `app.sandbox.midtrans.com` or `app.midtrans.com`, Xendit uses `checkout-staging.xendit.co`/`dev.xen.to` or `checkout.xendit.co`/`xen.to`, and DOKU uses `sandbox.doku.com` in sandbox or `checkout.doku.com`/`jokul.doku.com` in production. Direct BCA creation makes no outbound call: it generates an 18-digit `customerNo`, composes the virtual account number from the setting's company code left-padded to 8 characters plus `customerNo`, stores that padded number as the provider token, and leaves the redirect URL empty. Creation stores a `pending` instruction with provider, environment, credential version, provider token, redirect URL, and an encrypted snapshot of the provider's callback verification secret (Midtrans server key, Xendit callback token, DOKU client ID plus secret key, or BCA client secret). Provider failures on hosted-checkout creation return `502 ACCOUNTING_PAYMENT_PROVIDER_UNAVAILABLE` and roll back the instruction, numbering, and idempotency record.
- Successful creation writes `accounting.payment_instruction.created` and `PaymentInstructionCreated` in the same transaction; replay with the same idempotency key and payload returns the stored instruction, while changed payload or key reuse fails `ACCOUNTING_IDEMPOTENCY_KEY_REUSED`.
- `GET /api/v1/payment-instructions` requires `accounting.read` at the query entity, supports cursor pagination and optional `customerInvoiceId`, and returns instructions in creation order with `number`, `reference`, invoice/customer ids, provider, environment, credential version, method, bank code, bank account code, currency, amount, status, redirect URL, optional BCA `virtualAccountNumber`, optional receipt id and paid time, and version. `GET /api/v1/payment-instructions/{paymentInstructionId}` and idempotent creation replays emit `ETag` with the instruction version; a missing or cross-tenant instruction answers 404.
- `POST /api/v1/integration/payments/{provider}/notification` and the legacy alias `POST /api/v1/integration/payments/midtrans/notification` are anonymous hosted-checkout provider callbacks. The adapter validates its own payload shape; malformed payloads return `400 ACCOUNTING_PAYMENT_CALLBACK_INVALID`, an unknown reference or path provider mismatch returns `404 ACCOUNTING_PAYMENT_INSTRUCTION_NOT_FOUND`, an absent provider setting for the instruction scope returns `422 ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED`, and a Production host rejects a sandbox instruction callback with `422 ACCOUNTING_PAYMENT_PROVIDER_ENVIRONMENT_UNSUPPORTED`. Direct BCA does not use this generic notification route; it uses its own SNAP endpoints below.
- Direct BCA virtual accounts expose three anonymous SNAP endpoints under `/api/v1/integration/payments/bca`: `POST /v1.0/access-token/b2b`, `POST /v1.0/transfer-va/inquiry`, and `POST /v1.0/transfer-va/payment`. BCA's registered endpoint base URL is `{PublicUrl}/api/v1/integration/payments/bca`, to which BCA appends `/v1.0/...`. Responses and protocol errors use SNAP JSON envelopes (`responseCode`, `responseMessage`, optional `virtualAccountData`) rather than `application/problem+json` so BCA can process failures; service codes are `73` for access token, `24` for inquiry, and `25` for payment. Requests require `Content-Type: application/json`; headers use BCA's `X-TIMESTAMP` with a maximum 5-minute skew, `CHANNEL-ID: 95231`, `X-PARTNER-ID` equal to the setting's company code, and `X-EXTERNAL-ID` of 1 to 36 digits.
- BCA access-token requests carry a client ID in `X-CLIENT-KEY`, `X-TIMESTAMP`, an `X-SIGNATURE` RSA-SHA256 PKCS#1 signature over `{clientId}|{X-TIMESTAMP}`, and `grantType = client_credentials`. Accounting resolves the active BCA setting in the deployment environment by its stored client identifier, verifies the signature with the configured BCA public key, and issues an encrypted 900-second bearer token; unknown clients, invalid signatures, or timestamp skew answer `4017300`, malformed grants answer `4007301` or `4007302`.
- BCA inquiry and payment requests carry `Authorization: Bearer {token}` and `X-SIGNATURE` = base64 HMAC-SHA512 of `POST:{requestPath}:{token}:{lowercase hex SHA-256 of the minified raw JSON body}:{X-TIMESTAMP}` using the BCA client secret. Accounting resolves the BCA setting by non-secret company code, requires the token's client ID to match the setting, and accepts the encrypted instruction callback-secret snapshot or the current setting secret. `partnerServiceId` is the company code left-padded to 8 characters, `customerNo` is 1 to 18 digits, and `virtualAccountNo` must equal their concatenation. Missing or mismatched partner ID, channel, token, signature, or malformed identity fields answer SNAP `400` or `401` errors.
- BCA inquiry validates `inquiryRequestId` and `trxDateInit` and returns `2002400` with `inquiryStatus = 00`, `virtualAccountTrxType = C`, customer name, amount/currency, sub-company, and bill details for a pending instruction. An unregistered virtual account answers `4042412`, a paid instruction answers `4042414`, and any other terminal instruction answers `4042419`.
- BCA payment validates `paymentRequestId`, `trxDateTime`, `channelCode`, `flagAdvise` in (`N`, `Y`), and both `paidAmount` and `totalAmount` at money precision with currency equal to the instruction; a mismatch answers `4042513`, an unknown or terminal instruction answers `4042512` or `4042519`. For a pending instruction it settles through the same customer-receipt path and idempotent receipt keys as other providers, then returns `2002500` with `paymentFlagStatus = 00`; repeated payment flags for an already-paid instruction also return `2002500` without creating another receipt. An internal settlement rejection leaves the instruction non-paid and answers HTTP 500 `5002500` so BCA suspends or retries instead of reversing a valid payment.
- Hosted-checkout callback verification accepts the encrypted callback secret captured on the instruction and the provider setting's current callback secret. Midtrans verification computes SHA-512 hex over `order_id + status_code + gross_amount + serverKey`; Xendit verification compares the `x-callback-token` header with the stored callback token; DOKU verification checks `Client-Id` against the stored client ID, hashes the raw request body with SHA-256 into the base64 `Digest`, and verifies the `Signature` header (`HMACSHA256=` plus base64 HMAC-SHA256 of the secret key over newline-joined `Client-Id`, `Request-Id`, `Request-Timestamp`, `Request-Target` request path, and `Digest`). All compare in fixed time and reject a mismatch with `403 ACCOUNTING_PAYMENT_SIGNATURE_INVALID`. The callback then checks amount at money precision and any provider currency against the instruction (`ACCOUNTING_PAYMENT_AMOUNT_MISMATCH`) before any state change.
- Midtrans settlement is `transaction_status` in (`settlement`, `capture`) with `status_code = 200` and absent or `accept` `fraud_status`; other Midtrans statuses map to `pending`, `failed`, `cancelled`, or `expired`, and unknown statuses are acknowledged without mutation. Xendit `payment_session.completed` with `data.status = COMPLETED` is paid and `payment_session.expired` with `EXPIRED` is expired; other verified Xendit status combinations are acknowledged without mutation, and unsupported event names fail callback validation. DOKU `transaction.status = SUCCESS` is paid; `FAILED` and other verified statuses are acknowledged without mutation because DOKU Checkout allows payment-method retry. A `paid` instruction never downgrades: repeated or later callbacks return HTTP 200 `{ status: "ok", paymentInstructionId, customerReceiptId }`.
- On settlement for a non-paid instruction, Accounting creates and posts a customer receipt through the same subledger path, using `payment:{instructionId:N}:receipt` as its idempotency seed, allocating `min(instruction amount, invoice open amount)` to the invoice only while it is `posted` or `partially_paid`, and using the instruction's `bankAccountCode`. The provider transaction id is the callback transaction id (truncated to 128 characters when applicable). The synthetic callback actor carries no user id; audit actor is the instruction's provider code, and the receipt's value date follows the provider paid time (or callback receipt time when absent) in the entity time zone.
- After the receipt posts, the instruction stores `paid`, the customer receipt id, the provider transaction id, and `paid_at`, writes `accounting.payment_instruction.paid`, and emits `PaymentInstructionPaid`. A duplicate callback returns the original receipt id; a receipt creation or posting failure leaves the instruction non-paid and returns the domain problem so the provider can retry idempotently.
- Non-paid status transitions update only `pending` instructions, increment `version`, store a failure reason when failed/cancelled/expired, audit as `accounting.payment_instruction.updated`, and never create a receipt. Provider callback delivery is not retried by ManufacturingWorks; Midtrans, Xendit, and DOKU retry based on non-2xx responses, and BCA retries or suspends payment flags based on its SNAP response code and flag status.
- The Web surface presents Online payments under Accounting for the selected entity with catalog-driven provider settings (provider, environment, write-only credential fields including multiline public keys, active flag, and every labeled callback URL), provider/method/bank-driven instruction creation for open IDR invoices, configured-provider summaries, and the instruction list with provider, method, payment-page links or copyable BCA virtual account numbers. It uses the same API endpoints and permission checks; credential values are never displayed.

### Bank statements and reconciliation

- Import needs active entity, bank code 1–32, base currency (`ACCOUNTING_CURRENCY_UNSUPPORTED`).
- Import accepts signed opening/closing balances and ≥ 1 line: value date, direction `in`/`out`, positive amount, reference ≤ 140.
- Import stores `open`, `matchedTotal = 0`, `difference = closingBalance`, all lines unmatched.
- Match needs `If-Match`; closed fails `ACCOUNTING_BANK_STATEMENT_CLOSED`; empty fails `ACCOUNTING_BANK_STATEMENT_OPEN_LINES`.
- Non-empty list applies explicit matches only; else auto-match.
- Auto `in`: oldest posted customer receipt with same entity, bank code, currency, exact amount; auto `out`: oldest posted supplier payment with same fields.
- One document per line; duplicate line/document fails `ACCOUNTING_BANK_ALREADY_MATCHED`.
- Explicit match: line + type `supplier_payment`/`customer_receipt`; payment matches `out`, receipt `in`.
- Document must be posted and match entity, bank code, currency, amount (`ACCOUNTING_BANK_MATCH_INVALID`).
- Matched total sums matched `in` positive, `out` negative; difference = closing - matched; writes `BankStatementMatched`.
- Closed statement returns unchanged; close fails `ACCOUNTING_BANK_STATEMENT_OPEN_LINES` when empty; total uses matched and reconciled lines.
- Non-zero difference fails `ACCOUNTING_RECONCILIATION_DIFFERENCE`, stays `open`; zero closes even with unmatched lines.
- Close stores `closed`, `closedAt`, closer, matched total, difference; writes `BankStatementClosed` with `unmatchedLineCount`.
- View lists unmatched lines with date, direction, amount, reference.

### Bank feed intake

- `POST /api/v1/integration/bank-statements` is the inbound bank-feed boundary for a scoped service account. It requires `accounting.subledger.manage` at the statement legal entity, `Idempotency-Key`, and body `externalSystem` plus `externalId`.
- Intake records the Platform inbound inbox message, creates the bank statement through the same validation and audit path as `POST /api/v1/bank-statements`, links an external reference to the `BankStatement` under module `accounting`, and marks the inbox message processed with the response view.
- A duplicate with the same key and payload returns the stored view with HTTP 200 and `X-Integration-Replay: true`; conflicting reuse fails `PLATFORM_INTEGRATION_INBOX_CONFLICT`. Domain rejection marks the delivery failed and returns the original problem response. A new delivery returns HTTP 201. Reconciliation matches remain an explicit follow-up action through the bank-statement match endpoint.

### Fiscal periods and period close

- Month: `YYYY-MM`, year 2000–9999 (`PLATFORM_SETTING_VALUE_INVALID`); provision creates 12 monthly rows per entity/year; list returns status range.
- Close checklist needs `accounting.read`, writes no data, and emits `ETag`.
- Checklist and close/reopen evaluate only the requested legal entity: accounts, journals, bank statements, partner maps, subledger rows, and control lines are restricted to that entity. Cross-entity IDs fail `PLATFORM_RESOURCE_NOT_FOUND`.
- Checks: `draft_journals` (blocking, Financial accountant), `unposted_posting_requests` (blocking, Inventory), `ap_control_reconciliation`, `ar_control_reconciliation`, `inventory_control_reconciliation`, `wip_control_reconciliation`, `gr_ir_control_reconciliation` (blocking), `bank_reconciliation` (advisory, Finance).
- GR/IR checklist detail reports open receipt value, posted supplier invoice clearing, purchase return clearing, open GR/IR, control balance, and difference.
- Rows expose key, label, owner, status, blocking flag, count, detail; `canClose` true only for open period with zero blocking rows.
- `POST /api/v1/fiscal-periods` needs `accounting.period.close`, locks entity period sequence.
- New month follows open period, or latest signed-closed period if none open (`ACCOUNTING_PERIOD_OPEN_EXISTS`).
- Open target fails `ACCOUNTING_PERIOD_OPEN_EXISTS`; a closed target reuses only with no journal entries and no signed close (`ACCOUNTING_PERIOD_EXISTS`).
- Opening with another open evaluates open checklist in same transaction.
- Blocked checklist stores discrepancies, fails `ACCOUNTING_PERIOD_NOT_CLOSABLE`; clear closes open period, writes `PeriodClosed`, opens target.
- New year creates 12 months; target `open`, others `closed`.
- Close needs `If-Match`; closed fails `ACCOUNTING_PERIOD_NOT_CLOSABLE`.
- Close runs checks, stores discrepancies, publishes `ControlMismatchDetected` per mismatch.
- Blocked close commits discrepancies, fails `ACCOUNTING_PERIOD_NOT_CLOSABLE` with blocked names/counts.
- Clear close stores `closed`, `closedAt`, closer, version; writes `PeriodClosed`.
- Reopen needs `If-Match` and a body `{ reason }` of 1–512 characters (`ACCOUNTING_REASON_REQUIRED` with `fields.reason`); open/unsigned fails `ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED`.
- With another open, target is preceding month (`ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED`).
- Open checklist must pass (`ACCOUNTING_PERIOD_NOT_CLOSABLE`, no change); success closes open period in same transaction.
- No open period: only latest signed-closed period reopens (`ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED`).
- Reopen sets `open`, clears close fields, bumps version, emits `ETag`, writes `accounting.period.reopen` audit with reason, and publishes `PeriodReopened` with reason. Period boundaries use the legal entity's timezone.

### Control reconciliation

- Covers active control accounts (`ap`, `ar`, `inventory`, `wip`, `gr_ir`, other roles); period end is month end.
- AP subledger: non-draft gross supplier invoices ≤ period end, minus posted payments/credit notes, plus posted debit notes, minus posted purchase-return AP debits (partner dimensions).
- AR subledger: non-draft gross customer invoices ≤ period end, minus posted credit notes and receipts by value date.
- Control balance: posted journal lines ≤ period end, signed by normal balance (debit - credit for debit accounts; credit - debit for credit accounts).
- Partner: `partnerId` line dimension first, else source document.
- Inventory: `IInventoryControlFactsReader.Get` (valuation, pending count); WIP: `IWipControlFactsReader.GetWipValue`.
- Inventory stock, scrap, production, purchase return, and adjustment posting amounts come from Inventory movement entries; those entries use the legal entity's moving-average, FIFO, or standard-cost valuation method, and Accounting does not recompute unit cost. FIFO issues use allocated layer values and receipts use layer values, so control and scrap account postings match the reduced valuation and the ledger entry. FIFO cost layers do not create separate accounting postings beyond the existing inventory events. Standard cost receipts post Inventory at standard and post the purchase-price variance event against `gr_ir` and `5400`; standard cost revaluation posts `inventory.standard_cost_revaluation_gain` or `inventory.standard_cost_revaluation_loss` against Inventory for the revalued owned delta; purchase returns credit Inventory at the Inventory movement value and post any supplier-price difference to `5400`. Accounting reads the Inventory movement value and standard-cost revaluation entries from Inventory so Inventory control reconciles to the stock ledger, including zero-quantity revaluation entries.
- GR/IR subledger: credits less debits on the `gr_ir` account from posted `inventory.goods_receipt`, `inventory.purchase_price_variance_loss`, and `inventory.purchase_price_variance_gain` journals up to period end, less debits less credits from posted supplier invoice and supplier note journals (posted supplier invoice clearing), less debits less credits from posted purchase return journals.
- GR/IR row exposes open receipt value and supplier invoice clearing; difference compares the `gr_ir` control balance with the GR/IR subledger.
- Missing control account: `ACCOUNTING_CONTROL_ACCOUNT_MISSING`, difference negative subledger, status `control_account_missing`.
- Difference = control - subledger; absolute > 0.0100 yields `ACCOUNTING_CONTROL_MISMATCH`, status `mismatch`; else `reconciled`.
- Output: one row per AP/AR partner, one per other control role, residual unattributed row, zero row when empty.
- Control-balance endpoint needs `accounting.read`, `legalEntityId`, `periodMonth`; hides zero-zero rows unless all zero; overall `mismatch` with any code, else `reconciled`.
- Close/open/reopen replaces discrepancies; each has code `ACCOUNTING_CONTROL_MISMATCH`, publishes `ControlMismatchDetected`.
- Sweeper reconciles every open period every 5 minutes, replaces discrepancies, publishes mismatches before close.

### Financial statements and read contracts

- Financial reports read posted entries only.
- Trial balance returns account debit/credit totals for the entity and range; balance is debit minus credit, signed by normal balance.
- A zero line has `excluded = true` and reason `zero_balance`.
- `statement` is `income-statement`, `balance-sheet`, or `cash-flow` (`PLATFORM_SETTING_VALUE_INVALID`).
- Income statement uses period range, revenue/expense accounts, basis `period`, and `revenue`, `expense`, `net_income = revenue - expense` sections.
- Balance sheet reads entries ≤ `to`, uses basis `cumulative_to`, and includes asset, liability, and equity accounts.
- Non-zero earnings add a `3999` Current earnings equity line; sections are `assets`, `liabilities`, `equity`, `liabilities_and_equity`.
- Cash flow uses `bank` controls; opening cash sums signed bank balances before `from`; closing equals opening plus net change.
- Cash flow classifies bank lines by dominant counterpart: `ar`, `ap`, `tax`, `tax_output`, `tax_input`, `inventory`, `wip`, `gr_ir` are operating.
- Other assets are investing; liabilities/equity are financing; other accounts are operating.
- Sections are `operating`, `investing`, `financing`, `net_change_cash`, `opening_cash`, `closing_cash`; no bank account yields zeros.
- Trial balance, financial statements, and cash flow restrict accounts and entries to the query legal entity and reject missing entity, default dates, or reversed ranges with `PLATFORM_SETTING_VALUE_INVALID` and fields.
- `GetControlBalances` returns posted control balances as of a date, signed by normal balance, optionally filtered by kind; control accounts and entries are restricted to the query legal entity.
- `GetArOpenItems` selects non-draft customer invoices for the entity ≤ as-of; open is gross minus posted receipt allocations and credit notes ≤ as-of, each applied once.
- `GetApOpenItems` selects non-draft supplier invoices for the entity ≤ cutoff; open is gross minus posted payment allocations and credit notes plus debit notes ≤ as-of, each applied once; allocations and notes are scoped to the entity and partner.
- Open items skip open ≤ 0; status is `partially_paid` when settled, else `posted`; days overdue ≥ 0.
- `GetIntercompanySummary` returns invoiced sales, purchases, open receivables, and open payables per partner and currency as of date.
- It uses non-draft invoices ≤ date, resolves partners via `IBusinessPartnerDirectory`, skips absent or same-entity partners, and orders by partner and currency.
- `ICreditExposureReader.Get` selects open `posted`/`partially_paid` invoices with `OpenAmount > 0` for the customer and entity; cancelled and paid invoices are excluded and credit notes already reflected in `OpenAmount` are not subtracted again.
- Invoice `OpenAmount` converts to entity base currency using the linked posted journal `exchangeRate` (`1` when invoice currency equals base); a missing, non-posted, or cross-entity journal rejects conversion with `ACCOUNTING_CURRENCY_UNSUPPORTED` and `fields.journalEntryId`. Confirmed order commitments are added once; exposure is rounded in base currency.
- Limit is profile limit or 0; `CreditExposure` compares base-currency exposure and limit and returns the entity base currency; `customerInactive` reflects inactive profile; `blocked` means exposure > limit.
- `ITaxCodeDirectory.Find` and `ISupplierInvoiceReader.GetForMatching` return a code snapshot or invoice with lines, or null.
- `IPostedJournalReader.HasPostedJournal` is true only for posted entries.

### Precision and general validation

- Money rounds to 4 decimal places, quantity 6, rate 8, half away from zero.
- Currency is 3 ASCII letters, uppercase. Quantity > 0; unit price ≥ 0; tax rate 0–1.
- Monetary payload currency equals document currency (`ACCOUNTING_CURRENCY_UNSUPPORTED`).
- A withholding tax rate is greater than 0 and at most 1; supplied withholding tax is greater than 0 and less than the payment amount (`ACCOUNTING_WITHHOLDING_INVALID`).
- Subledger create records key, operation, and request fingerprint; reuse with another operation or changed payload fails `ACCOUNTING_IDEMPOTENCY_KEY_REUSED`.
- Successful mutations audit; permission/scope failures do not.
- Create/post needs active legal entity (`ACCOUNTING_LEGAL_ENTITY_INACTIVE`).

## Contracts

Outbound: Accounting emits or calls; Inbound: Accounting implements or accepts.

| Contract or event | Direction | Counterpart | Meaning |
|---|---|---|---|
| `JournalEntryPosted` | Outbound | Reporting, source modules | Entry posted. |
| `JournalEntryReversed` | Outbound | Reporting | Reversal posted. |
| `SupplierInvoicePosted` | Outbound | Reporting, Procurement | Invoice posted. |
| `SupplierPaymentPosted` | Outbound | Reporting, Procurement | Payment posted. |
| `SupplierNotePosted` | Outbound | Reporting, Procurement | Note posted. |
| `CustomerInvoicePosted` | Outbound | Reporting | Invoice posted. |
| `CustomerReceiptPosted` | Outbound | Reporting, Sales | Receipt posted. |
| `CustomerCreditNotePosted` | Outbound | Reporting, Sales | Credit note. |
| `PeriodClosed` | Outbound | Reporting, Platform | Period closed. |
| `PeriodReopened` | Outbound | Reporting, Platform | Period reopened. |
| `ControlMismatchDetected` | Outbound | Reporting, Platform | Control mismatch. |
| `PaymentInstructionCreated` | Outbound | Platform | Payment instruction pending. |
| `PaymentInstructionPaid` | Outbound | Platform | Payment instruction settled and receipt posted. |
| `BankStatementMatched` | Outbound | Platform | Statement matched. |
| `BankStatementClosed` | Outbound | Platform | Statement closed. |
| `TaxReportGenerated` | Outbound | Reporting | Tax report. |
| `TaxInvoiceIssued` | Outbound | Reporting, Platform | Tax invoice issued or replaced. |
| `TaxInvoiceCancelled` | Outbound | Reporting, Platform | Tax invoice cancelled. |
| `TaxInvoiceCoretaxSubmissionRequested` | Outbound | Platform | Coretax adapter may claim and submit a queued tax invoice payload. |
| `TaxInvoiceCoretaxSubmissionCompleted` | Outbound | Platform | Coretax submission reached accepted, rejected, failed, or cancelled state. |
| `IAccountingPosting` | Inbound | Procurement, Inventory, Manufacturing | Posting. |
| `IAccountingPeriodLock` | Inbound | Procurement, Inventory | Period lock. |
| `ITenantAccountingProvisioning` | Inbound | Platform | Entities provisioned. |
| `ICustomerInvoicing` | Inbound | Sales | Delivery invoice. |
| `IPurchaseReturnCrediting` | Inbound | Procurement | Return credit. |
| `ICustomerReturnCrediting` | Inbound | Sales | Sales return credit. |
| `IAccountingReporting` | Inbound | Reporting | Read reports. |
| `ICreditExposureReader` | Inbound | Sales | Credit exposure. |
| `ITaxCodeDirectory` | Inbound | MasterData, Procurement | Tax codes. |
| `ISupplierInvoiceReader` | Inbound | Procurement | Matching invoice. |
| `IPostedJournalReader` | Inbound | Platform | Check. |
| `IExchangeRateReader` | Outbound | MasterData | Exchange rates. |
| `IApprovalWorkflow` | Outbound | Platform | Segregation check. |
| `IProcurementMatching` | Outbound | Procurement | Match. |
| `IPurchaseOrderInvoicing` | Outbound | Procurement | Invoiced quantity. |
| `IInventoryControlFactsReader` | Outbound | Inventory | Inventory facts. |
| `IWipControlFactsReader` | Outbound | Manufacturing | WIP value. |
| `ISalesOrderCommitmentReader` | Outbound | Sales | Order commitments. |
| `ICustomerCreditSettings` | Outbound | MasterData | Credit settings. |
| `IPaymentTermsDirectory` | Outbound | MasterData | Payment terms. |
| `IBusinessPartnerDirectory` | Outbound | MasterData | Partners. |
| `ILegalEntityDirectory` | Outbound | Platform | Entities. |
| `IDocumentNumbering` | Outbound | Platform | Numbers. |
| `IAuditTrail` | Outbound | Platform | Audit trail. |
| `IUserDirectory` | Outbound | Platform | Users. |
| `IScopeAuthorizer` | Outbound | Platform | Scope. |
| `IOpenScopeTransactionReader` | Outbound | Platform | Reader. |
