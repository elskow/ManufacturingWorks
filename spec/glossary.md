# Glossary

## Writing rules

This specification uses STE100-style writing with this project glossary. It does not claim certified STE100 dictionary compliance.

- Write in American English.
- Use active voice and simple present or imperative.
- Put the condition first: `If X, the system must Y.`
- Limit a procedural or step sentence to 20 words.
- Limit a descriptive sentence or rule to 25 words.
- Write one rule per sentence.
- Use a vertical list for a sequence of steps.
- Use one term for one meaning.
- Use `must` for obligation, `must not` for prohibition, and `can` for permission or possibility.
- Do not use other modal verbs for obligation, advice, permission, or possibility.
- Do not use Latin abbreviations for examples, restatement, or list continuation; write `for example`, `that is`, or an explicit list.
- Do not use slash conjunctions; write `and` or `or`.
- Put exact identifiers, status values, error codes, permissions, contract names, event names, and endpoint paths in backticks.
- Keep code identifiers exactly as written, including spelling.
- Do not use requirement identifiers, decision identifiers, stage names, or section references.

## Canonical terms

| Term | Definition |
|---|---|
| Accounts payable (`AP`) | Supplier amounts in the payable subledger. |
| Accounts receivable (`AR`) | Customer amounts in the receivable subledger. |
| Aggregate | A consistency boundary that protects entity invariants. |
| Bill of materials (`BOM`) | The component lines of a discrete production definition revision with quantity per parent and issue policy. |
| Bounded context | A module boundary with its own model, data schema, and contract language. |
| Chart of accounts | A legal entity's ledger accounts by type and normal balance. |
| Characteristic (`InspectionCharacteristic`) | A check in an inspection plan revision with code, type `numeric`, `attribute`, or `visual`, and optional limits. |
| Consignment stock | Supplier-owned stock in a separate key; it posts no journal and is excluded from availability. |
| Corrective action (`CorrectiveAction`) | A tracked action with owner, due date, and status `open` or `closed`, linked to nonconformances. |
| Customer invoice (`CustomerInvoice`) | A receivable document for a delivery with status `draft`, `posted`, `partially_paid`, or `paid`. |
| Customer invoice request (`CustomerInvoiceRequest`) | A request to Accounting to invoice a delivery with status `requested`, `posted`, or `failed`. |
| Delivery request (`DeliveryRequest`) | A request to issue reserved sales order quantity with status `open` or `confirmed`. |
| Department (`Department`) | An organizational unit of a legal entity, optionally tied to a facility and cost center code. |
| Disposition (`Disposition`) | A quality decision with value `accept`, `reject`, `rework`, `return_to_supplier`, `scrap`, or `reverse_release`. |
| Facility (`Facility`) | An operating site of a legal entity that can group warehouses and departments. |
| Fiscal period (`FiscalPeriod`) | A monthly accounting period per legal entity with status `open` or `closed` and at most one open period. |
| Fixed asset (`FixedAsset`) | A registered asset with cost, salvage, life, accounts, and status `active`, `retired`, or `disposed`. |
| Formula | The process production structure in a revision with input and output lines and yields that total 100.0000. |
| FX revaluation | A run that revalues open foreign-currency balances at the rate for `asOfDate`. |
| General ledger | The authoritative record of posted journal entries and account balances. |
| Goods receipt (`GoodsReceipt`) | A receipt against a purchase order that posts stock and carries status `open` or `posted`. |
| Idempotency key | A stable source identity that makes a retried command return the original result without repeating the effect. |
| Inspection (`Inspection`) | A quality check opened for a source event with status `pending`, `in_progress`, `passed`, or `failed`. |
| Inspection plan (`InspectionPlan`) | A plan per item, legal entity, and source type with versioned revisions, characteristics, and a sampling rule. |
| Integration event | A published business fact that other modules consume through the outbox. |
| Intercompany trading | Linked sales and purchase orders between two legal entities, each recorded in its own books. |
| Item (`Item`) | A tenant-scoped material, product, or service with a base unit of measure and tracking policy. |
| Item category (`ItemCategory`) | A hierarchical item classification with optional default tracking policy and receipt stock status. |
| Journal entry (`JournalEntry`) | A double-entry ledger document in a fiscal period with status `draft` or `posted`. |
| Landed cost | A freight, duty, or handling charge that posting capitalizes into receipt stock value. |
| Legal entity (`LegalEntity`) | A registered company with its own country, time zone, base currency, and financial books. |
| Lot (`Lot`) | A traceable group of a lot-tracked item with a code and optional expiry date. |
| Modular monolith | One deployable application composed of modules with separate data schemas and contracts. |
| MRP | Material requirements planning: it nets demand and supply over a horizon and outputs planned orders for explicit confirmation. |
| Nonconformance (`Nonconformance`) | A recorded quality failure on an item, inspection, or lot with status `open` or `closed`. |
| Operation (`ProductionOrderOperation`) | A production order step with sequence, work center, planned quantity, and status `pending`, `in_progress`, or `completed`. |
| Organization (`Organization`) | The top unit under a tenant that groups legal entities. |
| Outbox | A table that stores a business change and its message to publish in the same transaction. |
| Planned order (`PlannedOrder`) | An MRP output with a `produce` or `purchase` action, need date, pegged demand, and status `planned`, `confirmed`, or `ignored`. |
| Posting rule (`PostingRule`) | A versioned mapping from a source event type to debit, credit, and optional control accounts. |
| Presentation currency | An optional financial statement currency converted at the base-to-presentation exchange rate effective on the `to` date. |
| Production definition (`ProductionDefinition`) | A manufacturing definition for an item with model `process` or `discrete` and versioned revisions. |
| Production order (`ProductionOrder`) | An order to produce an item against pinned revisions with status `draft`, `planned`, `released`, `in_progress`, `on_hold`, `completed`, `closed`, or `cancelled`. |
| Purchase order (`PurchaseOrder`) | A supplier commitment with status `draft`, `submitted`, `pending_approval`, `approved`, `issued`, `partially_received`, `fully_received`, `closed`, `rejected`, or `cancelled`. |
| Purchase requisition (`PurchaseRequisition`) | An internal purchase request with lines and status `draft`, `submitted`, or `approved`. |
| Quality hold | The stock status `quality_hold` for quantity awaiting a quality disposition, excluded from available stock. |
| Read model | A projection built from published events for reporting, never for transactional decisions. |
| Reservation (`Reservation`) | A hold on stock quantity for a demand document with status `active`, `released`, or `consumed`. |
| Revision (`ProductionDefinitionRevision`) | A versioned production structure with status `draft`, `active`, or `inactive` and an effective date range. |
| Revision pin | The definition revision identifiers that a released production order keeps for its life. |
| RFQ (`Rfq`) | A request for quotation issued to invited suppliers with a response deadline and status `issued` or `closed`. |
| Routing (`RoutingOperation`) | The ordered work-center operations of a revision with sequence, setup minutes, and run time per unit. |
| Sales order (`SalesOrder`) | A customer order with status `draft`, `confirmed`, `partially_reserved`, `reserved`, `partially_delivered`, `delivered`, `partially_invoiced`, `invoiced`, `completed`, `rejected`, or `cancelled`. |
| Sales quotation (`Quotation`) | A price offer to a customer with status `draft`, `confirmed`, or `accepted` and a validity window. |
| Serial (`SerialNumber`) | A uniquely tracked unit of a serial-tracked item with a code and optional lot link. |
| Stock status | A stock classification with value `available`, `quality_hold`, `blocked`, `in_transit`, or `scrap`. |
| Storage location (`StorageLocation`) | A mandatory bin in a warehouse that forms part of the stock balance key. |
| Supplier invoice (`SupplierInvoice`) | A supplier payable document linked to purchase order or receipt data with status `draft`, `posted`, `partially_paid`, or `paid`. |
| Supplier quotation (`SupplierQuotation`) | A supplier price response to an RFQ with unit prices, currency, unit, and delivery dates. |
| Tax code (`TaxCode`) | A legal-entity tax with rate, kind, jurisdiction, recoverable flag, and posting account. |
| Tenant (`Tenant`) | The customer boundary that isolates every tenant-owned record by the session tenant claim. |
| Tenant isolation | No request can read or write another tenant's data. |
| Three-way match (`SupplierInvoiceMatch`) | A comparison of purchase order, goods receipt, and supplier invoice lines with status `matched`, `passed`, or `exception`. |
| Transaction currency | A posting or invoice currency different from the legal entity base currency and converted at an effective rate. |
| Trial balance | A statement of total debit and credit balances from posted journal entries over a range. |
| Unit of measure (`Uom`) | A quantity unit with a code and optional item conversion factor. |
| Valuation area | The legal entity, item, ownership, and owner scope in which the legal entity's moving-average, FIFO, or standard-cost valuation applies. |
| Standard cost | A per-legal-entity, per-item unit cost used to value stock movements, with purchase-price and revaluation variances posted to Accounting. |
| Warehouse (`Warehouse`) | A stock-holding site under a legal entity created with a default storage location. |
| Weighted average cost | The moving unit cost per legal entity and item, recomputed after each receipt. |
| Work center (`WorkCenter`) | A production resource of a legal entity and facility with capacity calendar and cost rates. |
| Work center calendar | Weekday capacity minutes and dated exceptions that define a work center's available time. |
| Work in progress | The accumulated material, labor, and overhead cost of open production orders. |

## Preferred terms

| Avoid | Use |
|---|---|
| `utilize` | `use` |
| `prior to` | `before` |
| `in order to` | `to` |
| `due to the fact that` | `because` |
| `in the event that` | `if` |
| `at this point in time` | `now` |
| `commence` | `start` |
| `terminate` | `end` |
| `obtain` | `get` |
| `transmit` | `send` |
| `demonstrate` | `show` |
| `facilitate` | `help` |
| `approximately` | `about` |
| `numerous` | `many` |
| `regarding` | `about` |
| `subsequent to` | `after` |
| `in accordance with` | `under` |
| `batch` | `lot` |
| `delivery` | `delivery request` |
| `UOM` | `unit of measure` |
| Modal for obligation | `must` |
| Modal for advice or expectation | `must` |
| Modal for permission | `can` |
| Modal for possibility | `can` |
| Latin abbreviation for example | `for example` |
| Latin abbreviation for restatement | `that is` |
| Latin abbreviation for list continuation | explicit list |
| Slash conjunction | `and` or `or` |
