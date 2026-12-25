# Procurement

## Scope

Procurement owns the commercial commitment chain toward suppliers: purchase requisitions and approvals, RFQs and supplier quotations, purchase orders and versions, goods receipt requests, supplier invoice three-way match results, purchase returns, procurement match and over-receipt tolerances, supplier delivery performance, and purchase order quantity projections. The `Procurement` tag in the generated OpenAPI contract covers `/purchase-requisitions`, `/rfqs`, `/purchase-orders`, `/procurement/settings`, `/supplier-invoices/{supplierInvoiceId}/match-result`, `/goods-receipts`, `/purchase-returns`, and `/suppliers/{supplierId}/delivery-performance`. Receipt posting applies the legal-entity over-receipt tolerance, matching derives received facts from a referenced posted receipt, and RFQ comparison ranks only eligible quotations.

Procurement owns ordered, received, invoiced, cancelled, waived, and remaining quantities as separate facts. Procurement does not own stock quantities, stock status, stock ledger entries, valuation, lot or serial master data, supplier invoices, supplier notes, payables, payments, journal entries, or item and tax master data. Stock effects travel to Inventory through `IStockMovementPostings`. Supplier invoices, supplier notes, payables, payments, and journals belong to Accounting.

Queries, document reads, match reads, and delivery performance require `procurement.read`. Missing permission returns `PLATFORM_PERMISSION_DENIED`; missing entity scope returns `PLATFORM_SCOPE_FORBIDDEN`. Reads return only allowed legal entities.

## Domain model

### Aggregates

- `PurchaseRequisition`: legal entity, requester, status, source (`manual`, `planning_suggestion`, or `replenishment`), pegged demand reference, estimated total and currency, approval instance id and number, rejection reason, version, and document number.
- `PurchaseRequisitionLine`: item, base-UOM quantity, estimated unit price and currency, need date, and pegged demand reference.
- `Rfq`: legal entity, status, response deadline, invited supplier ids, version, and document number. Lines hold requisition line, item, base-UOM quantity, and UOM.
- `SupplierQuotation`: RFQ, supplier, status, and received time. Lines hold RFQ line, unit price, currency, UOM, delivery date, and payment terms code.
- `PurchaseOrder`: legal entity, supplier, counterpart entity or sales order id, currency, source, promised date, total, status, approval instance id/number, rejection or short-close reason, timestamps, version, and document number.
- `PurchaseOrderLine`: item, purchasing UOM, tax code, ordered, received, invoiced, cancelled, and waived quantities, invoiced unit price, unit price, price source and reference, and promised date.
- `PurchaseOrderVersion`: snapshot of line quantities and prices, status, reason, actor, and time. `PurchaseOrderInvoiceLine`: invoice, order line, item, quantity, UOM, unit price, and date.
- `ApprovalAction`: entity, version, action, actor, optional reason, and approval instance.
- `GoodsReceipt`: number, legal entity, order, warehouse, location, received time, actor, stock posting id, status, and posted time. Lines hold order line, item, quantity, rejected quantity, UOM, unit cost and currency, lot id, serial ids, location, landed cost amount, ownership, owner party id.
- `PurchaseReturn`: legal entity, purchase order, status, stock posting id, accounting reference, version, document number, creator, and posted time. Lines hold order line, item, quantity in order line UOM, reason code, warehouse, location, lot id, serial ids, ownership, and owner party id.
- `ProcurementSettings`: one row per legal entity with `priceTolerance` decimal(18,4), `quantityTolerance` decimal(18,6), `overReceiptTolerancePercent` decimal(18,4), version, updated time, and updated-by user id. `overReceiptTolerancePercent` permits values from 0 to 100 and defaults to 0.
- `IdempotencyKey`: tenant, operation, request key, request payload fingerprint, resource id, and creation time; unique per tenant, operation, and key.
- `SupplierInvoiceMatch`: one row per supplier invoice with legal entity, order id, receipt id, invoice number, currency, status, compared time, and version. Lines hold status, ordered, received, and invoiced quantities, invoice and order prices, variances, tolerance flag, override reason, actor id, and time. A referenced receipt supplies the matched received quantity from its posted accepted lines.
- `OutboxMessage`.

Money rounds to four decimals, quantities to six decimals, and rates to eight decimals with midpoint away from zero.

### States

- `PurchaseRequisition` statuses are `draft`, `submitted`, `approved`, `rejected`, and `cancelled`. Manual creation starts `submitted`; planning suggestions and replenishment drafts start `draft`; rejection moves `submitted` to `rejected`; explicit submit moves `draft` to `submitted`; revision moves `draft` or `rejected` to `draft`; cancel moves `draft` or `rejected` to `cancelled`. Invalid moves return `PROCUREMENT_REQUISITION_TRANSITION_INVALID`.
- `Rfq` statuses are `issued` and `closed`; close is explicit and the deadline does not auto-close.
- `SupplierQuotation` statuses are `received` and `rejected`. Comparison ranks only received quotations on an issued RFQ when `ReceivedAt` is at or before `ResponseDeadline` and the line uses the legal-entity base currency.
- `GoodsReceipt` statuses are `open`, `posted`, and `reversed`; only a posted receipt may be reversed, and a reversed receipt never returns to open or posted.
- `PurchaseReturn` statuses are `draft` and `completed`.
- `SupplierInvoiceMatch` status is `matched`, `passed`, or `exception`; match line status is `passed` or `exception`.
- Purchase order statuses are `draft`, `submitted`, `pending_approval`, `approved`, `issued`, `partially_received`, `fully_received`, `closed`, `rejected`, and `cancelled`.

| From | Permitted purchase order target statuses |
|---|---|
| `draft` | `submitted`, `cancelled` |
| `submitted` | `draft`, `pending_approval`, `approved`, `rejected`, `cancelled` |
| `pending_approval` | `draft`, `approved`, `rejected` |
| `approved` | `issued`, `cancelled` |
| `issued` | `partially_received`, `fully_received`, `cancelled` |
| `partially_received` | `fully_received`, `closed`, `cancelled` |
| `fully_received` | `closed` |
| `rejected` | `draft`, `cancelled` |
| `cancelled`, `closed` | none |

- Invalid purchase order transitions return `PROCUREMENT_PO_TRANSITION_INVALID` and keep the stored status.
- Reject stores `rejected` with its reason and clears the approval instance id. Revision stores `draft` and clears rejection and approval fields.

### Invariants

- A purchase order requires a source `purchase_requisition` in `approved` status or a `supplier_quotation` in `received` status with source id and number.
- A purchase order belongs to one legal entity and supplier; each line stores item, purchasing UOM, tax code, unit price, price source, and reference.
- Remaining quantity equals ordered quantity minus received quantity minus cancelled quantity minus waived quantity.
- Received quantity changes only after successful Inventory receipt posting; invoiced quantity changes only through `IPurchaseOrderInvoicing.RecordSupplierInvoice`.
- A receipt line requires an order line of the same order; accepted quantity equals quantity minus rejected quantity.
- Procurement writes no stock quantity, stock ledger entry, valuation amount, or journal entry.
- A cancelled line is never reopened; amendments preserve read-only version snapshots.
- Revision of a draft or rejected requisition or purchase order revalidates all create rules, keeps the legal entity, and replaces lines in one versioned write.
- A rejected requisition cannot be submitted, approved, or revised to approved. A rejected order cannot be submitted, approved, issued, received, or linked. Each rejected document can move to draft by revision or to cancelled by cancel.
- A goods receipt accepted quantity may exceed remaining order line quantity only within the legal-entity over-receipt allowance. Rejected receipt quantity never becomes accepted stock.
- A match uses an order of the invoice supplier and entity; quantities and prices normalize to line UOM. A referenced receipt must be posted and belong to the same tenant, entity, order, and supplier. Matched received quantity comes only from that receipt's accepted lines.
- Completed returns for a line never exceed received quantity.

## Workflows

### Create a purchase requisition
1. Buyer → posts legal entity, department, date, and lines → system validates `procurement.requisition.manage` and inputs.
2. System → validates items, settings, quantities, UOM, and prices → converts quantity and price to base UOM.
3. System → allocates number, calls `IApprovalWorkflow.OpenRequired`, and stores `submitted` → returns requisition with ETag version.

### Create draft requisitions from planning suggestions
1. Manufacturing → calls `IPurchaseRequisitionSuggester.Suggest` with plan and suggestions → system validates keys and inputs.
2. System → stores one `draft` requisition per new suggestion with `planning_suggestion` source, pegged reference, and zero approvals.
3. System → stores operation `mrp_purchase_suggestion`; repeated keys return originals and unresolved races return `PLATFORM_CONCURRENCY_CONFLICT`.

### Create a draft requisition from below-minimum replenishment
1. Buyer with `procurement.requisition.manage` → posts legal entity, optional required date, item ids, and optional notes with `Idempotency-Key` → system validates the entity, item list, and item settings.
2. System → reads owned stock availability per item and sums `available` in base UOM → computes `shortage = safetyStock - available`.
3. System → keeps lines with positive shortage, raises each quantity to `MinimumOrderQuantity`, rounds up to a multiple of `LotMultipleQuantity`, and resolves the item default purchase price.
4. System → stores one `draft` requisition with `replenishment` source, base-UOM lines, zero approvals, and audit reason → returns `201` with ETag.
5. System → stores operation `purchase_requisition_replenishment`; repeated keys replay the original draft, and concurrent duplicates replay the stored requisition after fingerprint verification.

### Submit, approve, or reject a purchase requisition
1. Buyer → submits `draft` with `If-Match` → system opens instance, stores `submitted`, and clears reason.
2. Procurement manager with `procurement.requisition.approve` → decides `approved` or `rejected` with optional reason ≤500 and `If-Match`.
3. System → requires `submitted`, open instance, and non-requester actor → records `Approve` or `Reject` on `IApprovalWorkflow`.
4. Approval → stores `approved` and emits `PurchaseRequisitionApproved`; rejection → stores `rejected` with reason, clears the approval instance id, and keeps the instance number.

### Revise or cancel a purchase requisition
1. Buyer with `procurement.requisition.manage` → puts the header and lines with `If-Match` on a `draft` or `rejected` requisition → system verifies entity, status, and create validations.
2. System → replaces lines, stores `draft`, clears rejection and approval fields, increments version, and audits `revised`.
3. Buyer with `procurement.requisition.manage` → posts cancel with `If-Match` on a `draft` or `rejected` requisition → system stores `cancelled`, clears rejection and approval fields, increments version, and audits `cancelled`.

### Create RFQ, record quotation, compare, and close
1. Buyer with `procurement.requisition.manage` → posts future deadline, invited suppliers, and approved requisition lines → system stores `issued`.
2. Buyer → records supplier quotation with RFQ line, price, currency, matching UOM, date, terms → system stores or updates it.
3. System → rejects uninvited supplier, UOM mismatch, or late quotation; a late invited quotation stores `rejected`.
4. Caller with `procurement.read` → fetches comparison → system ranks only received quotations on an `issued` RFQ received at or before the deadline and priced in base currency.
5. System → lists other quotation lines without rank and with `PROCUREMENT_QUOTATION_REJECTED`, `PROCUREMENT_RFQ_CLOSED`, or `ACCOUNTING_CURRENCY_UNSUPPORTED`.
6. Buyer → closes `issued` RFQ with `If-Match` → system stores `closed` or returns a closed RFQ unchanged.

### Create, submit, approve, and issue a purchase order
1. Buyer with `procurement.order.manage` → posts header and lines with optional `Idempotency-Key` → system validates entity, supplier, currency, source, and lines, rejects an already-converted requisition, and replays an identical idempotent conversion.
2. System → resolves UOM, tax code, price source, and conversions → stores `draft` version 1 and source reference.
3. Buyer → submits `draft` with `If-Match` → system stores `approved` or `pending_approval` from the threshold.
4. Procurement manager with `procurement.order.approve` → approves `pending_approval` with `If-Match` → system stores `approved`.
5. Buyer → issues `approved` order with `If-Match` → system stores `issued`, sets `issuedAt`, and emits `PurchaseOrderIssued`; unapproved orders cannot issue.
6. Procurement manager → rejects `submitted` or `pending_approval` with reason → system stores `rejected` and reason, clears the approval instance id, and keeps the instance number.

### Revise a purchase order
1. Buyer with `procurement.order.manage` → puts the full order with `If-Match` on a `draft` or `rejected` order → system verifies the same legal entity and the transition to draft.
2. System → re-runs create validations for supplier, items, UOM, tax code, prices, currency, intercompany links, and source remaining quantity excluding this order → replaces lines.
3. System → stores `draft`, clears rejection, approval, issue, and close fields, increments version, records a `revised` approval action and version snapshot, and audits `revised`; the caller submits separately.

### Amend a purchase order
1. Buyer with `procurement.po.amend` → posts reason, `If-Match`, and line edits on an amendable order → system validates membership and rejects any posted goods receipt with `PROCUREMENT_RECEIPTS_EXIST`.
2. System → validates quantity floor against received, returned, cancelled, and waived quantity, UOM, currency, and source remaining quantity → sets manual price source on price edits.
3. System → stores version snapshot and checks approval only when quantity or price increased → stores `pending_approval` when required.
4. System → emits `PurchaseOrderAmended` with version, approval flags, and changed lines.

### Post a goods receipt
1. Warehouse operator with `procurement.receipt.post` at the warehouse → posts receipt with `Idempotency-Key` against a receivable order.
2. System → adds the legal-entity over-receipt allowance to remaining, subtracts open receipt accepted quantities, and rejects excess accepted quantity with `PROCUREMENT_OVER_RECEIPT`.
3. System → stores receipt `open`, emits `GoodsReceiptRequested` per line, and posts Inventory with key `goods-receipt:{goodsReceiptId}`.
4. Inventory → posts stock movement under the quality gate → Procurement stores `posted`, posting id, locations, rejected and received quantities.
5. System → stores `fully_received` or `partially_received` → failure leaves the receipt `open` for retry.

### Reverse a posted goods receipt
1. Warehouse operator with `procurement.receipt.post` at the warehouse → posts a trimmed reason ≤500 and `Idempotency-Key` to `POST /api/v1/goods-receipts/{goodsReceiptId}/reverse`.
2. System → locks the receipt, returns `PLATFORM_RESOURCE_NOT_FOUND` when absent, demands warehouse permission, returns an already `reversed` receipt unchanged with HTTP 200, and rejects any receipt not `posted` with `PROCUREMENT_PO_TRANSITION_INVALID`.
3. System → locks the purchase order and its lines and rejects `PROCUREMENT_PO_TRANSITION_INVALID` when a line's invoiced quantity exceeds its received quantity minus the accepted quantity reversed on this receipt.
4. System → posts accepted-only stock lines through Inventory under key `procurement:gr_reverse:{goodsReceiptId}` with source `Procurement/goods_receipt/{id}`.
5. System → decrements received quantity by accepted quantity clamped at zero; a `fully_received` or `partially_received` order becomes `issued` when every line has no received quantity and `partially_received` otherwise; order version and updated time advance.
6. System → stores receipt `reversed`, emits `GoodsReceiptReversed`, and audits `reversed`.

### Evaluate and clear a three-way match
1. Accounting or caller → calls `IProcurementMatching.Evaluate` with invoice lines, supplier, currency, and optional order or receipt → system normalizes UOM and verifies a referenced receipt is posted and belongs to the entity, supplier, and order.
2. System → allocates quantities against ordered minus invoiced capacity → rejects over-invoicing and stores variances and match status. With a referenced receipt, line received quantity is that receipt's accepted quantity; invoicing above accepted receipt quantity raises quantity variance and flags an exception unless tolerance or override applies.
3. Caller → fetches match result → system returns stored result or evaluates a draft invoice on demand and persists.
4. User with `procurement.match.override` → clears `exception` lines with reasons → system stores `passed`, reason, actor, and time.
5. Accounting → rejects `exception` before posting with `PROCUREMENT_MATCH_EXCEPTION_OPEN` → after posting calls `IPurchaseOrderInvoicing.RecordSupplierInvoice`.

### Return goods to a supplier
1. Buyer with `procurement.return.manage` at the warehouse → posts order line, quantity, reason code, warehouse, location, required lot or serials for tracked items, and `Idempotency-Key`.
2. System → validates a posted receipt, matching receipt item, lot, serials, and ownership, and checks received minus completed returns → stores `draft` and attempts completion.
3. Completion → posts Inventory issue with key `purchase-return:{purchaseReturnId}`, order line price, and receipt ownership → stores posting id before Accounting credit.
4. Completion → calls `IPurchaseReturnCrediting.CreditReturn` with order currency and the Inventory movement value → stores accounting reference, `completed`, `postedAt`, and emits `PurchaseReturnPosted`.

### Waive, cancel, or close a purchase order
1. Procurement manager with `procurement.po.waive` → posts reason and positive quantities on received-status lines with `If-Match` → adds waived quantity.
2. Buyer with `procurement.order.manage` → cancels an eligible order before any goods receipt with `If-Match`; an open or posted receipt rejects `PROCUREMENT_RECEIPTS_EXIST`.
3. Cancel → cancels all positive remaining line quantity and stores `cancelled`; version increments and `PurchaseOrderCancelled` is emitted.
4. Procurement manager with `procurement.order.approve` → closes `partially_received` or `fully_received` when every line has no positive remaining, or with a documented short-close reason → stores `closed` and emits `PurchaseOrderClosed`.

### Link an intercompany sales order
1. Buyer with `procurement.order.manage` → posts sales order and counterpart entity with `If-Match` → system validates status and supplier link.
2. System → rejects a different link or same legal entity → stores version+1 and audit `intercompany.linked`.

### Query supplier delivery performance
1. Caller with `procurement.read` → requests performance with optional entity and range → system validates active supplier and range.
2. System → counts posted accepted receipt lines by business date against promised date → returns on-time, early, late, and totals.

## Rules

### Purchase requisitions
- Create requires `procurement.requisition.manage`, active legal entity (`PROCUREMENT_LEGAL_ENTITY_INACTIVE`), and optional active department of that legal entity (`PROCUREMENT_DEPARTMENT_INVALID`).
- Each line requires positive quantity, convertible UOM, active purchasable item, and item company settings (`PROCUREMENT_QUANTITY_INVALID`, `PROCUREMENT_UOM_MISMATCH`, `PROCUREMENT_ITEM_INACTIVE`, `PROCUREMENT_ITEM_NOT_PURCHASABLE`, `PROCUREMENT_ITEM_SETTINGS_MISSING`).
- Explicit `unitPrice` or `estimatedUnitPrice` must be non-negative in legal-entity base currency (`PROCUREMENT_PRICE_INVALID`, `ACCOUNTING_CURRENCY_UNSUPPORTED`).
- Without explicit price, a requisition resolves only the item default purchase price and rejects a missing price with `PROCUREMENT_PRICE_NOT_FOUND`.
- Requisition quantity and estimated unit price store in base UOM; estimated total equals the sum of quantity times price.
- Create starts `submitted` with a `purchase_requisition` approval instance id and number.
- Create and planning suggestions store the pegged demand reference on requisition and line.
- Submit requires `procurement.requisition.manage`, `If-Match`, status `draft`, and opens a new approval instance.
- Approve and reject require `procurement.requisition.approve`, `If-Match`, status `submitted`, and decision `approved` or `rejected` with optional reason ≤500.
- The requester must not decide the own requisition (`WORKFLOW_SELF_APPROVAL_FORBIDDEN`); a missing instance rejects `WORKFLOW_APPROVAL_CONFIGURATION_INVALID`.
- Approval stores `approved` and emits `PurchaseRequisitionApproved`; rejection stores `rejected`, clears `approvalInstanceId`, keeps `approvalInstanceNumber`, and records the reason.
- Revise via `PUT /api/v1/purchase-requisitions/{purchaseRequisitionId}` requires `procurement.requisition.manage`, `If-Match`, status `draft` or `rejected`, and the same legal entity; it reruns create validations, replaces lines, stores `draft`, clears rejection and approval fields, increments version, and audits `revised`.
- Cancel via `POST /api/v1/purchase-requisitions/{purchaseRequisitionId}/cancel` requires `procurement.requisition.manage`, `If-Match`, and status `draft` or `rejected`; it stores `cancelled`, clears rejection and approval fields, increments version, and audits `cancelled`.
- Submit, approve, or reject of any status other than the required source status returns `PROCUREMENT_REQUISITION_TRANSITION_INVALID`; revise or cancel of any other status returns the same code.
- Planning suggestions require unique keys per request, planned order id, positive quantity, need date, UOM ≤16, and key ≤200.
- Repeated suggestion keys return the original requisition; concurrent duplicates return existing requisitions or `PLATFORM_CONCURRENCY_CONFLICT`.
- `POST /api/v1/purchase-requisitions/from-below-minimum` requires `procurement.requisition.manage` at the legal entity, an `Idempotency-Key` ≤200, a non-empty deduplicated `itemIds` list with non-empty ids, and optional `notes` ≤500.
- Replenishment rejects a missing or inactive entity, unknown or inactive or non-purchasable items, missing item settings, negative replenishment settings, non-base resolved prices, or no selected item below safety stock with existing validation codes.
- Replenishment sums owned `available` quantity per item in base UOM; shortage rounds to quantity precision; a zero shortage is omitted; a positive shortage uses `Maximum(shortage, MinimumOrderQuantity)` then rounds up to `LotMultipleQuantity` when positive.
- Replenishment lines use item base UOM, required date (default legal-entity business date), item default purchase price, and the replenishment source; the header stores `draft`, zero approvals, estimated total, and allocated `purchase_requisition` number.
- Replenishment notes are recorded in the audit entry; a repeated idempotency key replays the stored draft with `201` and its ETag, and a changed payload rejects `PROCUREMENT_IDEMPOTENCY_KEY_REUSED`.

### RFQs, quotations, and comparison
- RFQ create requires `procurement.requisition.manage`, active legal entity, future deadline (`PROCUREMENT_RFQ_DEADLINE_INVALID`), and at least one active supplier (`PROCUREMENT_RFQ_SUPPLIER_REQUIRED`, `PROCUREMENT_SUPPLIER_REQUIRED`).
- Each RFQ line requires an approved requisition line of the same legal entity and item (`PROCUREMENT_SOURCE_REQUIRED`).
- Create stores `issued`, distinct suppliers, base-UOM lines, and an `rfq` number.
- Quotation recording requires `procurement.requisition.manage`, non-negative price, currency, matching UOM (`PROCUREMENT_UOM_MISMATCH`), and non-default delivery date.
- Only invited suppliers can quote (`PROCUREMENT_SUPPLIER_NOT_INVITED`); one quotation exists per supplier and RFQ, with one line per RFQ line.
- Re-recording a supplier RFQ line replaces price, currency, delivery date, and payment terms; the first record sets `received`.
- A quotation after the deadline or on a non-`issued` RFQ returns `PROCUREMENT_RFQ_CLOSED`; a quotation at the deadline is accepted.
- A late invited quotation stores or updates `rejected` unless a `received` quotation exists; the request still returns `PROCUREMENT_RFQ_CLOSED`.
- Comparison ranks only eligible quotation lines per RFQ line by delivery date, unit price, payment terms code (missing last), supplier id, then quotation id.
- Eligible quotation lines require an `issued` RFQ, a `received` quotation, `ReceivedAt` at or before `ResponseDeadline`, and line currency matching the legal-entity base currency.
- Ineligible lines return with null rank, `Eligible` false, and an exclusion code: `PROCUREMENT_QUOTATION_REJECTED` for a non-received quotation, `PROCUREMENT_RFQ_CLOSED` for a closed RFQ or late receipt, and `ACCOUNTING_CURRENCY_UNSUPPORTED` for non-base currency.
- Comparison displays money with currency and line UOM.
- Close requires `procurement.requisition.manage` and `If-Match`; `issued` moves to `closed` with version+1; a closed RFQ returns unchanged.

### Purchase orders
-- Create requires `procurement.order.manage`, active entity, three-letter currency, active supplier (`PROCUREMENT_SUPPLIER_REQUIRED`), promised date, and a line. Optional `Idempotency-Key` stores the request fingerprint and replays the original order for the same payload or returns `PROCUREMENT_IDEMPOTENCY_KEY_REUSED` when the payload changes.
- Source requires type `purchase_requisition` or `supplier_quotation` and non-empty document id (`PROCUREMENT_SOURCE_REQUIRED`).
-- A requisition source must belong to the legal entity, be `approved`, and cover every ordered item (`PROCUREMENT_SOURCE_REQUIRED`). A non-cancelled, non-rejected order already converted from the requisition rejects `PROCUREMENT_REQUISITION_ALREADY_CONVERTED`; an idempotent replay of the same create returns that original order.
- A quotation source must belong to the supplier, be `received`, come from the same entity, and cover every ordered item (`PROCUREMENT_PRICE_NOT_FOUND`).
- Base-UOM ordered totals must not exceed source quantity minus open non-cancelled non-rejected orders on the source (`PROCUREMENT_SOURCE_QUANTITY_EXCEEDED`).
- Amendments recheck source remaining quantity for every final line and exclude the amended order.
- Intercompany links require both counterpart legal entity and sales order, different legal entities, and a supplier linked to the counterpart (`PLATFORM_SETTING_VALUE_INVALID`).
- Create stores `draft`, version 1, allocated `purchase_order` number, lines, and snapshot.
- Submit requires `procurement.order.manage`, `If-Match`, status `draft`, and transition to `submitted`.
- Submit evaluates `IApprovalWorkflow.Decide` for `purchase_order`, legal entity, ordered total, and UTC date; missing configuration returns `WORKFLOW_APPROVAL_CONFIGURATION_INVALID`.
- Submit stores `approved` without an instance when threshold does not require approval; otherwise opens the next instance with id and number and stores `pending_approval`.
- Approve requires `procurement.order.approve`, `If-Match`, status `pending_approval`, and an instance id; other statuses return `PROCUREMENT_PO_TRANSITION_INVALID`.
- Approve rejects the creator with `WORKFLOW_SELF_APPROVAL_FORBIDDEN`; non-approved workflow status keeps `pending_approval` and updates instance fields.
- Reject requires `procurement.order.approve`, `If-Match`, required reason ≤500, and status `submitted` or `pending_approval`.
- Reject calls `IApprovalWorkflow.Reject` when an instance exists; without an instance, the creator cannot reject (`WORKFLOW_SELF_APPROVAL_FORBIDDEN`).
- Revise via `PUT /api/v1/purchase-orders/{purchaseOrderId}` requires `procurement.order.manage`, `If-Match`, status `draft` or `rejected`, and the same legal entity; it reruns create validations including supplier, item company settings, UOM, tax code, price and currency, intercompany link, and source remaining quantity excluding this order, replaces lines, stores `draft`, clears rejection, approval, issued, and closed fields, increments version, records a `revised` version snapshot and approval action, and audits `revised`.
- Reject stores `rejected`, `rejectionReason`, clears `approvalInstanceId`, keeps `approvalInstanceNumber`, increments version, and records a `rejected` approval action.
-- Issue requires `procurement.order.manage`, `If-Match`, and transition `approved` to `issued`; lines with received quantity store `partially_received` instead. Unapproved orders cannot be issued.
- Issue stores `issuedAt` when empty, increments version, and emits `PurchaseOrderIssued`.
- Amend requires `procurement.po.amend`, `If-Match`, required reason ≤500, at least one line, and status `approved`, `issued`, or `partially_received`.
- Amend when any posted goods receipt exists rejects `PROCUREMENT_RECEIPTS_EXIST` (409); otherwise it rejects quantity below received plus cancelled plus waived or below completed returned quantity, and mismatched UOM (`PROCUREMENT_QUANTITY_BELOW_RECEIVED`, `PROCUREMENT_UOM_MISMATCH`).
- Amended unit price uses `priceSource` `manual` and clears `priceReferenceId`; its currency must match the order (`ACCOUNTING_CURRENCY_UNSUPPORTED`).
- A quantity or unit-price increase evaluates `IApprovalWorkflow.Decide`; required approval opens an instance and stores `pending_approval`; other changes keep status.
- Each amendment stores a version snapshot with reason and actor, increments version, and emits `PurchaseOrderAmended`.
- Cancel requires `procurement.order.manage`, `If-Match`, no open or posted goods receipt and no received quantity for the order; a receipt rejects `PROCUREMENT_RECEIPTS_EXIST`. Other disallowed transitions reject `PROCUREMENT_PO_TRANSITION_INVALID`. A `rejected` order can be cancelled, and cancel increments version, cancels the positive remaining quantity on each line, and emits `PurchaseOrderCancelled`.
- Waive requires `procurement.po.waive`, `If-Match`, required reason ≤500, status `partially_received` or `fully_received`, and positive quantity (`PROCUREMENT_WAIVE_EXCEEDS_REMAINING`).
- Waive rejects UOM mismatch (`PROCUREMENT_UOM_MISMATCH`) and records an approval action with actor and reason.
- Close requires `procurement.order.approve`, `If-Match`, and status `partially_received` or `fully_received`. Close with positive remaining on any line requires a documented short-close reason ≤500; absent reason rejects `PROCUREMENT_PO_NOT_CLOSABLE`.
- Close stores `closed`, `closedAt`, and the optional `closeReason`, increments version, and emits `PurchaseOrderClosed` with ordered, received, cancelled, waived totals, and short-close facts.
- Link sales order requires `procurement.order.manage`, `If-Match`, non-empty identifiers, and a non-cancelled, non-rejected, non-closed order.
- Link rejects a different existing link or same legal entity (`PLATFORM_SETTING_VALUE_INVALID`) and stores version+1 with audit `intercompany.linked`.
- Version listing returns all versions in ascending order with stored line snapshots.
- Endpoints requiring `If-Match` return `PLATFORM_PRECONDITION_REQUIRED` when missing and `PLATFORM_CONCURRENCY_CONFLICT` when stale.

### Pricing, tax, and UOM
- Items must exist, be active, be purchasable, and hold company settings for the legal entity (`PROCUREMENT_ITEM_SETTINGS_MISSING`, `PROCUREMENT_ITEM_INACTIVE`, `PROCUREMENT_ITEM_NOT_PURCHASABLE`).
- Purchasing UOM is `ItemCompanySettings.PurchasingUomCode` when non-empty; otherwise the item base UOM.
- Line quantity converts through base UOM to purchasing UOM; a zero result rejects `PROCUREMENT_QUANTITY_INVALID`.
- Purchase price resolves via `IPriceResolver.ResolvePurchase` on the legal-entity business date: active supplier price first, then `BasePurchasePrice` as `item_default`.
- A missing purchase price rejects `PROCUREMENT_PRICE_NOT_FOUND`; requisitions and suggestions resolve only the item default price.
- Explicit order price uses `manual` and no reference; resolved price stores `supplier` or `item_default` with resolved id.
- Prices must match the order currency (`ACCOUNTING_CURRENCY_UNSUPPORTED`); requisition prices use legal-entity base currency.
- Conversion preserves line total: converted unit price equals unit price times source quantity divided by target quantity.
- Order tax code resolves from line `taxCode`, then `PurchasingTaxCode`, then `DefaultTaxCode`, limited to 32 characters.
- A missing, inactive, or unknown tax code rejects `ACCOUNTING_TAX_CODE_NOT_FOUND`.
- Receipt unit cost defaults to order line `unitPrice`; supplied unit cost must match the order currency (`ACCOUNTING_CURRENCY_UNSUPPORTED`).

### Goods receipts
- Create and retry require `procurement.receipt.post` at the warehouse, an active warehouse and storage location belonging to the receipt legal entity, and a valid `Idempotency-Key` (`PLATFORM_SETTING_VALUE_INVALID`, `INVENTORY_WAREHOUSE_ENTITY_MISMATCH`).
- The order must match the receipt legal entity (`PROCUREMENT_LEGAL_ENTITY_MISMATCH`), be `issued` or `partially_received` (`PROCUREMENT_PO_TRANSITION_INVALID`), and match a supplied receipt supplier (`PROCUREMENT_SUPPLIER_MISMATCH`).
- Every line requires an order line, positive quantity, and non-negative rejected quantity not above quantity (`PROCUREMENT_QUANTITY_INVALID`).
- Accepted quantity equals quantity minus rejected quantity. The legal-entity over-receipt allowance equals ordered quantity times `overReceiptTolerancePercent` divided by 100, rounded to quantity precision; accepted plus open-receipt accepted must not exceed remaining plus allowance (`PROCUREMENT_OVER_RECEIPT`).
- Posting locks the purchase order and line rows, rechecks accepted quantity against remaining plus allowance (`PROCUREMENT_OVER_RECEIPT`), and updates received quantities and order status in the same transaction; accepted quantity may exceed remaining only within that allowance and rejected quantity is not accepted or posted to stock.
- Receipt quantities convert to order line UOM; lines store UOM, currency, tracking, location, landed cost, ownership.
- An omitted line location uses header location; an omitted header location uses warehouse default at posting; `Guid.Empty` rejects `PLATFORM_SETTING_VALUE_INVALID`.
- A serial-tracked line must not store rejected quantity (`PROCUREMENT_SERIAL_QUANTITY_INVALID`); serial id count must equal accepted quantity. Duplicate serial ids reject `INVENTORY_SERIAL_DUPLICATE`; serials must exist in the tenant and match the item and lot (`INVENTORY_SERIAL_NOT_FOUND`, `INVENTORY_SERIAL_ITEM_MISMATCH`, `INVENTORY_SERIAL_LOT_MISMATCH`), and creating a new serial code that already exists for the item rejects `INVENTORY_SERIAL_DUPLICATE`.
- A serial code requires accepted quantity one; lot id and code are exclusive; serial ids and code are exclusive (`PROCUREMENT_TRACKING_AMBIGUOUS`).
- Lot code requires lot tracking (`INVENTORY_LOT_NOT_APPLICABLE`); serial code requires serial tracking (`INVENTORY_SERIAL_NOT_APPLICABLE`).
- Explicit lot ids must exist for the same item (`INVENTORY_LOT_NOT_FOUND`, `INVENTORY_LOT_ITEM_MISMATCH`). Lot codes resolve or create through `ITrackingDirectory.ResolveLot` with optional `lotExpiresAt`, preserving expiry and ownership; serial codes resolve through `ResolveSerial`.
- Ownership defaults to `owned`; `consignment` defaults `ownerPartyId` to the supplier; other values reject `INVENTORY_OWNERSHIP_INVALID`.
- Landed cost must be non-negative in order currency; for serial lines each serial receives an equal share and the last receives the remainder.
- Create stores `open`, emits one `GoodsReceiptRequested` per line, and calls `PostGoodsReceipt` with key `goods-receipt:{goodsReceiptId}` and source `Procurement/goods_receipt/{id}`.
- Inventory applies the Quality gate and records accepted stock as `available` or `quality_hold`; gate failure rejects `INVENTORY_QUALITY_GATE_UNAVAILABLE` and leaves the receipt `open`.
- On success, posting stores `posted`, `stockPostingId`, `postedAt`, resolved locations, and actual rejected quantities; received quantity rises by accepted quantity.
- If order currency differs from base currency, posting converts unit cost and landed cost using a rate effective on or before the received date (`ACCOUNTING_CURRENCY_UNSUPPORTED`).
- Inventory movement must cover every line accepted plus rejected quantity (`INVENTORY_POSTING_REPLAY_FAILED`).
- Posting stores `fully_received` when all lines have no positive remaining; otherwise `issued` becomes `partially_received` when total accepted is positive.
- Retry posting requires `Idempotency-Key` and replays the same posting key; a `posted` receipt returns unchanged and a failed receipt stays `open`.
- Repeated create `Idempotency-Key` with the same request fingerprint returns the original receipt; a changed payload for the same key rejects `PROCUREMENT_IDEMPOTENCY_KEY_REUSED` (409); concurrent unique violation resolves to the existing receipt after fingerprint verification.
- Reverse via `POST /api/v1/goods-receipts/{goodsReceiptId}/reverse` requires `procurement.receipt.post` at the receipt warehouse, `Idempotency-Key`, and a trimmed reason ≤500 (`PLATFORM_SETTING_VALUE_INVALID`).
- Reverse returns `PLATFORM_RESOURCE_NOT_FOUND` for an unknown receipt, returns the existing view with HTTP 200 for an already `reversed` receipt, and rejects any receipt not `posted` with `PROCUREMENT_PO_TRANSITION_INVALID`.
- Reverse locks the purchase order and its lines and rejects `PROCUREMENT_PO_TRANSITION_INVALID` when an affected line's invoiced quantity from `PurchaseOrderInvoiceLines` exceeds its received quantity minus the reversed accepted quantity.
- Reverse builds accepted-only stock lines, expanding serials and allocating landed cost across serials, and calls `PostGoodsReceiptReversal` with key `procurement:gr_reverse:{goodsReceiptId}` and source `Procurement/goods_receipt/{id}`.
- Reverse decrements received quantity by accepted quantity clamped at zero; a `fully_received` or `partially_received` order becomes `issued` when every line has received quantity zero and `partially_received` otherwise; order version and updated time advance.
- Reverse stores receipt `reversed`, emits `GoodsReceiptReversed`, and audits `reversed`.

### Three-way match and tolerances
- `Evaluate` requires non-empty tenant, invoice, entity, supplier, invoice number ≤64, currency, and a line.
- A receipt reference must exist in the tenant (`PLATFORM_RESOURCE_NOT_FOUND`), match the legal entity (`PROCUREMENT_LEGAL_ENTITY_MISMATCH`), belong to the same purchase order as an explicit order (`PLATFORM_SETTING_VALUE_INVALID`), and be `posted` (`PROCUREMENT_RECEIPT_NOT_POSTED`); each receipt line must belong to an order line of that order.
- A purchase order must match the invoice legal entity (`PROCUREMENT_LEGAL_ENTITY_MISMATCH`) and supplier (`PROCUREMENT_SUPPLIER_ORDER_MISMATCH`) and use invoice currency (`ACCOUNTING_CURRENCY_UNSUPPORTED`).
- Invoice line quantity must be positive, UOM must convert to item base UOM (`PROCUREMENT_UOM_MISMATCH`), and unit price must be non-negative (`PLATFORM_SETTING_VALUE_INVALID`).
- Evaluation converts invoice quantity to base UOM and derives unit price from converted total so quantities and prices normalize.
- Evaluation allocates invoice quantities across order lines of the same item in line order against capacity `orderedQuantity - invoicedQuantity`.
- Remaining quantity on an item with order lines rejects `PROCUREMENT_QUANTITY_INVALID`; an item without order lines becomes an unmatched exception line.
- With a referenced receipt, each order line received quantity equals the sum of accepted quantities (quantity minus rejected quantity, not below zero) on that receipt for the order line; without a receipt reference it equals the order line cumulative received quantity.
- Invoiced quantity above the referenced receipt accepted quantity yields positive quantity variance and an exception unless tolerance or a prior override applies.
- Tolerances come from legal entity `ProcurementSettings`; absent settings use price tolerance zero and quantity tolerance zero. Over-receipt tolerance does not affect matching.
- `quantityVariance` equals projected invoiced quantity minus received quantity; `priceVariance` equals invoice unit price minus order unit price.
- `amountVariance` equals quantity variance times order unit price plus price variance times allocated quantity, rounded to money precision.
- A line is within tolerance when absolute quantity variance is at most quantity tolerance and absolute price variance is at most price tolerance.
- A line is `passed` when within tolerance or carrying a prior non-empty override reason; otherwise it is `exception`.
- Match status is `exception` when any line is `exception`, `passed` when any variance is non-zero without exception, and `matched` otherwise.
- Evaluation persists one match per invoice with version+1, replaces lines, and preserves prior override reason, actor, time on matching lines.
- Concurrency conflicts during match persistence reject `PLATFORM_CONCURRENCY_CONFLICT`.
- `GetMatchResult(supplierInvoiceId)` returns the stored result or null; HTTP get for a draft with no result reads and evaluates the supplier invoice.
- Clear via `POST /api/v1/supplier-invoices/{supplierInvoiceId}/match-result/clear` requires `procurement.match.override` at the legal entity or rejects `PROCUREMENT_MATCH_OVERRIDE_FORBIDDEN`; a missing match returns `PLATFORM_RESOURCE_NOT_FOUND`.
- Clear requires at least one line, unique ids, `exception` lines, and non-empty trimmed reason ≤500 per line (`PROCUREMENT_MATCH_OVERRIDE_REASON_REQUIRED`).
- Clear sets selected lines to `passed`, stores reason, actor id, and UTC time, recomputes match status, and increments match version.
- Supplier invoice posting evaluates the match and rejects `exception` with `PROCUREMENT_MATCH_EXCEPTION_OPEN`; posting accepts no override and writes no journal entry.
- The posted journal entry stores the match reference; after posting, Accounting calls `RecordSupplierInvoice`.

### Supplier invoice recording and projections
- `RecordSupplierInvoice` is idempotent per supplier invoice id under operation `supplier_invoice_match` and resolves the order through request or receipt.
- It returns without changes when the request has neither an order reference nor a receipt reference.
- When `GoodsReceiptId` is supplied, the receipt must exist in the tenant (`PLATFORM_RESOURCE_NOT_FOUND`), match the invoice legal entity (`PROCUREMENT_LEGAL_ENTITY_MISMATCH`), agree with an explicit order (`PLATFORM_SETTING_VALUE_INVALID`), be `posted` (`PROCUREMENT_RECEIPT_NOT_POSTED`), and contain only lines of that order (`PLATFORM_SETTING_VALUE_INVALID`).
- It verifies order legal entity (`PLATFORM_RESOURCE_NOT_FOUND`) and supplier (`PROCUREMENT_SUPPLIER_ORDER_MISMATCH`).
- It allocates invoice quantities across order lines of the item in line order and skips items absent from the order.
- It rejects non-positive quantities and quantities above remaining ordered capacity (`PROCUREMENT_QUANTITY_INVALID`).
- It accumulates `invoicedQuantity` and weighted average `invoicedUnitPrice` in line UOM and stores `PurchaseOrderInvoiceLine` rows.
- Supplied invoice unit price must be non-negative and converts through base UOM to line UOM.
- It does not clear prior match override evidence.
- Return availability equals `receivedQuantity - sum(completed return quantities)` for the line (`PROCUREMENT_RETURN_EXCEEDS`).
- Open order projection subtracts completed returns from posted accepted receipts and uses invoice lines and cancellation or waive timestamps.
- Platform scope deactivation sees draft, submitted, and rejected requisitions, non-terminal orders, open receipts, and draft returns via `IOpenScopeTransactionReader`.

### Purchase returns
- Create and complete require `procurement.return.manage` at the warehouse; create and complete require a valid `Idempotency-Key`.
- Create requires non-empty order, order line, warehouse, and storage location, positive quantity, and required reason code ≤48.
- The line must belong to the order, match an active legal-entity warehouse and storage location, and item company settings must exist.
- Quantity must convert to positive order line UOM quantity and not exceed received minus completed returns (`PROCUREMENT_RETURN_EXCEEDS`, 422).
- A posted goods receipt for the line is required (`PROCUREMENT_RECEIPT_NOT_POSTED`). A lot-tracked item requires an existing lot of the item that was received on a posted receipt for that line (`INVENTORY_LOT_REQUIRED`, `INVENTORY_LOT_NOT_FOUND`, `INVENTORY_LOT_ITEM_MISMATCH`, `INVENTORY_LOT_MISMATCH`).
- A serial-tracked item requires one existing serial of the item per returned unit; serials must appear on posted receipt lines for the order line and match the lot (`INVENTORY_SERIAL_REQUIRED`, `PROCUREMENT_RETURN_SERIAL_COUNT`, `INVENTORY_SERIAL_DUPLICATE`, `INVENTORY_SERIAL_NOT_FOUND`, `INVENTORY_SERIAL_ITEM_MISMATCH`, `INVENTORY_SERIAL_LOT_MISMATCH`). Untracked items reject supplied lot or serials.
- The return line inherits the single ownership and owner party of matching posted receipt lines; mixed ownership rejects `INVENTORY_OWNERSHIP_INVALID` and consignment requires an owner party.
- Create stores `draft` with an allocated `purchase_return` number and completes it in the same request.
- Completion posts one Inventory issue using key `purchase-return:{purchaseReturnId}`, order line `unitPrice`, matching ownership and owner party, and per-serial issue lines for serial returns.
- Completion stores `stockPostingId` and the movement value before calling credit; credit uses key `purchase-return-credit:{purchaseReturnId}`; when resuming after a stored posting, Procurement reads the posting value through `IStockMovementPostings.GetPostingTotalValueAsync`.
- Completion stores `accountingReference`, `postedAt`, and `completed`, then emits `PurchaseReturnPosted`.
- Accounting credit posts one journal crediting Inventory at the Inventory movement value, debiting AP or GR/IR, reversing input tax, and posting any supplier-price difference to standard cost variance; Procurement stores its number.
- Completion retry resumes at credit when `stockPostingId` exists; a `completed` return returns unchanged. Concurrent completion rechecks cumulative returned quantity under row locks (`PROCUREMENT_RETURN_EXCEEDS`).
- Repeated create `Idempotency-Key` with the same request fingerprint returns the original return or completes an existing draft; changed payload rejects `PROCUREMENT_IDEMPOTENCY_KEY_REUSED` (409).

### Integration goods receipt intake

- `POST /api/v1/integration/goods-receipts` accepts supplier ASN or receipt confirmation payloads for a scoped service account. It requires `procurement.receipt.post` at the target warehouse, `Idempotency-Key`, and body `externalSystem` plus `externalId`.
- Intake records the Platform inbound inbox message, applies the same goods-receipt validation, over-receipt tolerance, document numbering, stock posting, accounting posting, and audit path as `POST /api/v1/goods-receipts`, links an external reference to the created `GoodsReceipt` under module `procurement`, and stores the response view on the inbox message.
- Duplicate delivery with the same key and payload returns the stored view with HTTP 200 and `X-Integration-Replay: true`; conflicting reuse fails `PLATFORM_INTEGRATION_INBOX_CONFLICT`. Domain rejection marks the delivery failed and returns the original problem response. A new delivery returns HTTP 201.

### Procurement settings
- `GET` and `PUT /api/v1/procurement/settings` require `procurement.match.override` at the legal entity and an active legal entity.
- Missing settings return `priceTolerance` 0, `quantityTolerance` 0, `overReceiptTolerancePercent` 0, and version 0.
- Update accepts optional tolerances; omitted values keep existing values or default to zero.
- Price tolerance must be non-negative with at most four decimals; quantity tolerance must be non-negative with at most six decimals; `overReceiptTolerancePercent` must be from 0 to 100 with at most four decimals (`PLATFORM_SETTING_VALUE_INVALID`).
- Update stores version+1, updated tolerances, updated time, and updated-by user with audit entry; concurrency conflict returns `PLATFORM_CONCURRENCY_CONFLICT`.

### Delivery performance
- Delivery performance requires an active supplier (`PROCUREMENT_SUPPLIER_REQUIRED`) and limits to order legal entities allowed at `procurement.read`.
- `from` must not be after `to` (`PLATFORM_SETTING_VALUE_INVALID`); filtering uses legal-entity business dates.
- Only posted receipts with accepted quantity count; classification compares posting business date to promised date.
- Equal date counts on-time; earlier counts early; later counts late.
- Results group per order line with on-time, early, late, and total counts.

## Contracts

| Contract or event | Direction | Counterpart | Meaning |
|---|---|---|---|
| `PurchaseRequisitionApproved` | Outbound | Manufacturing; Reporting | Requisition id, number, entity, pegged reference, lines. |
| `PurchaseOrderIssued` | Outbound | Reporting; Accounting | Order id, version, number, supplier, entity, currency, and lines. |
| `PurchaseOrderAmended` | Outbound | Reporting | Order id, versions, reason, approval flags, status, instance, and changed lines. |
| `PurchaseOrderClosed` | Outbound | Reporting | Order id, number, close time, and ordered, received, cancelled, waived totals. |
| `PurchaseReturnPosted` | Outbound | Reporting; Accounting | Return id, order line, item, quantity, UOM, reason, posting id, accounting reference. |
| `GoodsReceiptRequested` | Outbound | Inventory; External subscribers | Per-line request id, order line, quantity, warehouse, location, user. |
| `GoodsReceiptReversed` | Outbound | Reporting; External subscribers | Receipt id, order id, legal entity, reversal posting id, and reason. |
| `IStockMovementPostings.PostGoodsReceipt(StockMovementRequest)` | Outbound | Inventory | Post quantities, cost, tracking, landed cost, ownership under key `goods-receipt:{id}`. |
| `IStockMovementPostings.PostGoodsReceiptReversal(StockMovementRequest)` | Outbound | Inventory | Reverse accepted stock under key `procurement:gr_reverse:{id}`. |
| `IStockMovementPostings.PostPurchaseReturnIssue(StockMovementRequest)` | Outbound | Inventory | Issue returned goods under key `purchase-return:{id}` and return posting, locations, and value; `GetPostingTotalValueAsync` retrieves stored posting value on resume. |
| `IPurchaseReturnCrediting.CreditReturn(PurchaseReturnCreditRequest)` | Outbound | Accounting | Credit return quantity, price, tax code, currency, reason, and Inventory movement value under key `purchase-return-credit:{id}`. |
| `IApprovalWorkflow` | Outbound | Platform | Open, decide, approve, reject `purchase_requisition` and `purchase_order` instances. |
| `IPriceResolver.ResolvePurchase(PriceQuery)` | Outbound | Master Data | Resolve supplier or item-default price for item, entity, supplier, date, UOM. |
| `ITrackingDirectory` | Outbound | Inventory | Resolve or create lot and serial references for receipt lines. |
| `ISupplierInvoiceReader.GetForMatching` | Outbound | Accounting | Read supplier invoice lines for draft match evaluation. |
| `IProcurementMatching` | Inbound | Accounting | `Evaluate` persists matches; `GetMatchResult` reads; `ClearExceptions` records override evidence. |
| `IPurchaseOrderInvoicing.RecordSupplierInvoice(SupplierInvoiceMatchRequest)` | Inbound | Accounting | Accumulate posted invoice quantities and weighted prices on order lines. |
| `IPurchaseRequisitionSuggester.Suggest(PurchaseSuggestionRequest)` | Inbound | Manufacturing | Create draft requisitions from planning suggestions with idempotent results. |
| `IProcurementSupplyReader.ReadSupply` | Inbound | Manufacturing | Read issued and partially received order remaining quantities within a horizon. |
| `IOpenPurchaseOrderLineReader.HasOpenLines` | Inbound | Master Data | Report whether an item has an open-status purchase order line. |
| `IPurchaseOrderReferenceReader.FindByPurchaseOrder` | Outbound | Quality | Resolve a purchase order to its supplier, legal entity, and document number. |
| `IPurchaseOrderReferenceReader.FindByGoodsReceipt` | Outbound | Quality | Resolve the purchase order behind a goods receipt to its supplier, legal entity, and document number. |
| `IOpenScopeTransactionReader.FindOpenAsync` | Inbound | Platform | List open documents blocking scope deactivation. |
