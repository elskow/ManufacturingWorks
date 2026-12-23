# Sales

## Scope

Sales owns commercial commitments for the `Sales` OpenAPI tag: quotations, sales orders, pricing, discounts, credit evaluation, reservations, delivery requests, pick tasks, packing records, shipping instructions, shipment tracking, proof of delivery, invoice requests, returns, and intercompany links.

Sales stores no stock, status, movement, receivable, or posted invoice. Inventory owns availability, reservations, goods issue, return receipts, genealogy, and lot status. Accounting owns exposure, invoices, and credit notes. Master Data owns items, partners, price lists, payment terms, tax registrations, and item settings. Quality owns returned-stock inspection and disposition.

## Domain model

### Aggregates

- `Quotation` and `QuotationRevision`: quotation header stores customer, legal entity, current revision identifier, current revision number, dates, validity end, currency, total, status, version, rejection time, and rejection reason. Header commercial fields mirror its current revision. `QuotationRevision` stores revision number, status, dates, validity end, currency, total, acceptance and rejection fields, creator, timestamps, and version. `QuotationRevisionLine` stores item, base quantity and unit, price and discount fields, and amount. Legacy `QuotationLine` rows migrate into revision 1.
- `SalesOrder` and `SalesOrderLine`: customer, legal entity, optional source quotation and intercompany link, optional customer purchase order number and date, optional ship-to snapshot (name, address lines, city, postal code, country code, contact name, email, and phone), dates, currency, total, status, version, credit and cancellation or rejection fields. Lines store source quotation line, item, warehouse, location, lot, serial, required date, unit, ordered, reserved, delivered, invoiced, returned, cancelled, and backorder quantities, price fields, and amount.
- `SalesOrderAmendment`: order, previous and resulting order version, previous and resulting status, required reason, previous and resulting total and currency, resulting line snapshots including reservation quantities, actor, and creation time. Amendments append only and never delete prior records.
- `SalesOrderLineReservation`: order line, reservation identifier, remaining quantity, lot, and serial.
- `DeliveryRequest` and `DeliveryRequestLine`: order, legal entity, warehouse, optional ship-to snapshot, status, planned ship date, version, confirmed time, cancellation time and reason, actual goods issue timestamp and entity-local business date, posting and invoice references, invoice date, and optional shipping instructions, carrier, tracking number, and special handling. Lines store order line, item, location, lot, serial, requested and delivered quantities, price, discount, and amount.
- `PickTask` and `PickTaskLine`: delivery request, legal entity, warehouse, optional single storage location, document number, status, creator, creation and completion times, and version. Lines store delivery line, item, lot, serial, required and picked quantities, unit, storage location, and line status.
- `PackRecord` and `PackRecordLine`: delivery request, legal entity, package number, package type, package count, optional gross weight and dimensions, packer, packed time, version, and contents. Content lines store delivery line, item, lot, serial, quantity, and unit.
- `Shipment`, `ShipmentPackage`, `ShipmentEvent`, and `ProofOfDelivery`: shipment header stores delivery request, legal entity, warehouse, `shipment` document number, status, carrier, optional tracking number, shipped time, optional estimated delivery time, delivered time, version, creator, and timestamps. Shipment packages snapshot packed package number, type, count, optional gross weight, dimensions, and pack record reference. Shipment events store UTC occurrence time, milestone status, optional location and description, recorder, shipment version, and creation time; events append only. Proof of delivery stores one active record per shipment with recipient name, received time, optional signature text, note, photo reference, document reference, recorder, creation and update times, and version.
- `CustomerInvoiceRequest` and `CustomerInvoiceRequestLine`: one per delivery with order, delivery, customer, legal entity, currency, payment terms, tax registration, idempotency key, invoice date, amounts, status, failure code, invoice references. Lines store order line, item, delivered quantity, net unit price, tax code, and amount.
- `SalesReturn` and `SalesReturnLine`: order, delivery, customer, legal entity, reason, status, version, authorized time, cancellation time and reason, posting references, stock status, disposition reference, credit note, accounting reference. Lines store order line, delivery line, item, warehouse, location, lot, serial, quantity, pricing, stock status, and disposition reference.

### States

- `Quotation` revision: `draft` → `confirmed` → `accepted` or `rejected`; a non-terminal current revision also becomes `superseded` when a newer revision is created. Only the current revision is editable, issuable, acceptable, or rejectable. Repeat issue or accept on the current revision is idempotent. `superseded`, `accepted`, and `rejected` revisions are immutable; prior accepted and rejected revisions keep their terminal status when a newer revision is created. The quotation header status mirrors the current revision and moves to `draft` when a revision is created.
- `SalesOrder` transitions:
  - `draft` → `confirmed`, `cancelled`.
  - `confirmed` → `partially_reserved`, `reserved`, `rejected`, `cancelled`.
  - `partially_reserved` → `reserved`, `partially_delivered`, `cancelled`.
  - `reserved` → `partially_delivered`, `delivered`, `cancelled`.
  - `partially_delivered` → `delivered`, `partially_invoiced`, `invoiced`, `completed`.
  - `delivered` → `partially_invoiced`, `invoiced`, `completed`.
  - `partially_invoiced` → `invoiced`, `completed`.
  - `invoiced` → `completed`. `completed`, `rejected`, and `cancelled` are terminal.
- Reservation shortfall is a line backorder quantity, not a status. Full coverage of ordered, delivered, and cancelled quantities moves `confirmed` or `partially_reserved` to `reserved`. Partial coverage moves `confirmed` to `partially_reserved`. `partially_delivered` and `partially_invoiced` keep status while reserving.
- No delivered or invoiced quantity keeps status. All lines complete moves to `completed`. All lines invoiced or cancelled moves to `invoiced`. Any invoiced quantity moves to `partially_invoiced`. All lines delivered or cancelled moves to `delivered`. Any delivered quantity from earlier statuses except `invoiced` moves to `partially_delivered`.
- `DeliveryRequest`: `open` → `confirmed` (legacy direct confirmation), `packed_ready` (pick task completed), or `cancelled`; `packed_ready` ↔ `packed` as packing becomes complete or incomplete; `packed_ready` or `packed` → `delivered` on shipment. `confirmed`, `delivered`, and `cancelled` are terminal for dispatch. `SalesReturn`: `draft` → `authorized` or `cancelled`; `authorized` → `cancelled` only before stock receipt or credit note. `CustomerInvoiceRequest`: `requested` → `posted` or `failed`; `requested` and `failed` retry through `requested`; `posted` is terminal.
- `PickTask`: `open` → `in_progress` on the first recorded picked quantity; `open` or `in_progress` → `completed` when every line is fully picked, or `cancelled`. `completed` and `cancelled` are terminal.
- `Shipment`: `planned` → `in_transit` on dispatch, `in_transit` → `delivered` when proof of delivery is recorded. `planned` → `cancelled` before dispatch. `delivered` and `cancelled` are terminal. Dispatch requires the delivery goods issue to be posted. `ProofOfDelivery`: created once while the shipment is `in_transit` and editable while `delivered`; it has no independent status.

### Invariants

- Confirmed order lines freeze price source, reference, price-list code, selected price-break minimum quantity, currency, unit, discount, and applied maximum discount. Later catalogue changes affect later orders only, except changed lines in an explicit order amendment, which reprice under the same pricing and discount rules.
- A quotation always owns at least one revision. Creating a revision copies the current revision lines and dates into a new draft revision; accepted and rejected prior revisions remain immutable evidence. A quotation-derived order consumes the current accepted revision only.
- An accepted quotation converts to at most one sales order regardless of order status. Converted order lines carry the matched `sourceQuotationLineId`.
- Confirmed order amendments require no delivery request, shipment, or customer invoice request, and no delivered, invoiced, or returned quantity. Ordered quantity cannot fall below reserved plus delivered or invoiced plus cancelled quantity. Reservation adjustments are delta-only: only changed stock keys release old reservations, and new or increased quantity requests only the delta. Unchanged lines keep their pricing and reservations.
- Order lines reference an active warehouse of the order legal entity and, when present, an active storage location of that warehouse. The actor has `sales.order.manage` scope at every referenced warehouse.
- Delivery confirmation records the actual goods issue timestamp and the legal entity business date of that timestamp. The customer invoice date equals the delivery goods issue business date, not the planned ship date. A future-dated invoice request date fails with `SALES_INVOICE_DATE_FUTURE` before Accounting.
- Customer purchase order number and date are optional on an order. A supplied ship-to snapshot requires a name and first address line and is copied to a delivery request unless the delivery request supplies its own validated snapshot.
- No delivery quantity exists without a same-line reservation.
- Sales never writes stock or stock status. All stock effects use Inventory contracts.
- No invoice request exists without posted goods issue quantity. Each delivery has one request.
- An invoice request is stored as `requested` before Accounting. Invoiced quantity and amount change only from a posted result.
- A return references a confirmed or delivered delivery and stays within delivered minus returned quantity. It stores Inventory status and disposition reference without stock writes.
- A return credits the customer only through Accounting. Return detail awaits Quality disposition while stored status and current lot status are `quality_hold`, or lot status is absent.
- An order completes only when every line has no cancelled quantity and delivered and invoiced quantities equal ordered quantity.
- Tracking identifiers persist on order, reservation, delivery, and return lines. Serial-tracked lines have quantity one.
- Reconfirming a confirmed or delivered delivery with a `requested` invoice request resumes the same request and Accounting key. It creates no second request or invoice.
- Pick tasks and pack records never write stock, stock status, or a stock movement. Picking validates reservations and available stock and records assigned locations, lots, and serials without consuming stock. Goods issue remains the sole Inventory movement effect through `IStockMovementPostings.PostGoodsIssue`.
- Only one active `open` or `in_progress` pick task exists per delivery request. Pick task lines copy open delivery lines; picked quantities cannot exceed task line or delivery line quantities. Completion requires every line fully picked and sets the delivery to `packed_ready` without exceeding delivery quantities.
- Pack content lines reference delivery lines and the completed pick task lot and serial. Packed quantity per delivery line cannot exceed its requested quantity. Shipment requires a completed pick task and, when `Sales:RequirePacking` is true (the default), a fully packed delivery. A carrier is required to dispatch an external shipment; tracking, instructions, and special handling are length-validated.
- One active shipment (`planned`, `in_transit`, or `delivered`) exists per delivery; a new shipment may be created only after the prior shipment is `cancelled`. Shipment tracking numbers, when non-empty, are unique per tenant and carrier. Shipments are tracked through delivery request and never move stock; goods issue remains the sole Inventory goods movement. A delivery has at most one proof of delivery, captured while the shipment is `in_transit`, which transitions the shipment to `delivered`.
- Sales numbering per legal entity allocates `quotation`, `sales_order`, `delivery`, `shipment`, `pick_task`, `pack_record`, and `sales_return` numbers. The `shipment` type uses prefix `SHP`, `pick_task` uses prefix `PICK`, and `pack_record` uses prefix `PKG`. Document numbering creates the current-year series from provisioning defaults when a known type has no prior row.

## Workflows

### Quotation lifecycle

1. Sales representative → `POST /api/v1/quotations` → store valid quotation and revision 1 as `draft`; publish `QuotationCreated`.
2. Sales representative → `POST /api/v1/quotations/{quotationId}/revisions` → copy the current revision into a new draft revision, mark a non-terminal prior revision `superseded`, and preserve terminal prior revisions; publish `QuotationRevisionCreated`.
3. Sales representative → `PUT /api/v1/quotations/{quotationId}/revisions/{revisionId}` → edit only the current draft revision under the revision version, recomputing price, discount, validity, and total.
4. Sales representative → `POST /api/v1/quotations/{quotationId}/issue` or `POST /api/v1/quotations/{quotationId}/revisions/{revisionId}/issue` → store the current revision `confirmed`; publish `QuotationIssued`.
5. Sales representative → `POST /api/v1/quotations/{quotationId}/accept` or `POST /api/v1/quotations/{quotationId}/revisions/{revisionId}/accept` → accept only the current confirmed revision and store `accepted`; publish `QuotationAccepted`.
6. Sales representative → `POST /api/v1/quotations/{quotationId}/reject` or `POST /api/v1/quotations/{quotationId}/revisions/{revisionId}/reject` → reject the current confirmed revision with optional reason; publish `QuotationRejected`.

### Sales order creation and confirmation

1. Sales representative → `POST /api/v1/sales-orders` → validate warehouses, storage locations, tracking, warehouse scope, and one-time quotation conversion; store valid `draft` or quotation-derived order; publish `SalesOrderCreated`.
2. Sales representative → `POST /api/v1/sales-orders/{salesOrderId}/confirm` → revalidate line warehouses, locations, and tracking; validate eligibility, items, and credit; apply override when allowed; store `confirmed`; publish `SalesOrderConfirmed`.

### Reservations

1. Sales representative → `POST /api/v1/sales-orders/{salesOrderId}/reserve` → reconcile reservations and request available quantities.
2. System → store outcomes and backorder, update status, and publish `SalesOrderReserved` on change.

### Delivery fulfillment and invoice

1. Sales representative → `POST /api/v1/delivery-requests` → store valid `open` delivery with the order ship-to snapshot unless a validated snapshot is supplied; publish `DeliveryRequested`.
2. Warehouse operator → `POST /api/v1/sales/deliveries/{deliveryRequestId}/pick-tasks` → copy open delivery lines, validate reservation coverage, store an `open` pick task with allocated `pick_task` number, and publish `PickTaskCreated`.
3. Warehouse operator → `POST /api/v1/sales/pick-tasks/{pickTaskId}/record-picks` → validate picked quantities, tracking, reservations, location, and available stock; store picked quantities and assigned stock keys without consuming stock.
4. Warehouse operator → `POST /api/v1/sales/pick-tasks/{pickTaskId}/complete` → require all picked lines and store the delivery as `packed_ready`; publish `PickCompleted`.
5. Warehouse operator → `POST /api/v1/sales/deliveries/{deliveryRequestId}/packing` → create or update packages with content lines referencing delivery lines and picked lot/serial; full packing stores `packed` and publishes `PackRecorded`.
6. Sales representative → `PUT /api/v1/sales/deliveries/{deliveryRequestId}/instructions` → store carrier, tracking number, shipping instructions, and special handling under version control.
7. Sales representative → `POST /api/v1/sales/deliveries/{deliveryRequestId}/ship` → require a completed pick task, packing complete when configured, and a carrier; call Inventory `PostGoodsIssue` once, store `delivered`, confirmed times, and posting references, prepare the invoice request, sync the delivery shipment (transition an existing planned shipment or create one as `in_transit` with packages and dispatch timestamp), and publish `ShipmentStatusChanged`, `ShipmentCreated`, `ShipmentDispatched`, and `DeliveryConfirmed`.
8. System → call Accounting `RequestInvoice` → store `posted` or `failed`; publish `CustomerInvoiceRequested` when posted.
9. Warehouse operator → `POST /api/v1/delivery-requests/{deliveryRequestId}/confirm` legacy path → for an `open` delivery without an active pick task, post Inventory goods issue directly, store `confirmed`, transition an existing planned shipment to `in_transit`, and continue the same invoice request flow.
10. Sales representative → `POST /api/v1/shipments/{shipmentId}/dispatch` or `POST /api/v1/deliveries/{deliveryRequestId}/shipments` → create a planned shipment or dispatch one after goods issue; record carrier, tracking number, and optional estimated delivery.
11. Sales representative → `POST /api/v1/shipments/{shipmentId}/events` → append tracking milestones while `in_transit`; timestamps cannot precede dispatch.
12. Sales representative → `POST /api/v1/shipments/{shipmentId}/deliver` or `POST /api/v1/shipments/{shipmentId}/proof-of-delivery` → record recipient, received time, signature, note, and photo or document references; set the shipment `delivered` and publish `ShipmentDelivered` and `ProofOfDeliveryRecorded`.
13. Sales representative → `POST /api/v1/shipments/{shipmentId}/cancel` or `POST /api/v1/deliveries/{deliveryRequestId}/cancel` → cancel a planned shipment or cancel an unposted `open` delivery, releasing reservations and cancelling its planned shipments; publish `ShipmentStatusChanged` or `DeliveryCancelled`.

### Customer invoice request and retry

1. Sales representative → `POST /api/v1/customer-invoice-requests` with order, delivery, and HTTP `Idempotency-Key` → validate request. Delivery status is `confirmed` or `delivered`.
2. System → persist or replace `requested`, then call Accounting `RequestInvoice`.
3. System → store `posted` or `failed`, and return 201 for new or 200 for replay.

### Sales return lifecycle

1. Sales representative → `POST /api/v1/sales-returns` → store valid `draft`; publish `SalesReturnCreated`.
2. Sales representative → `POST /api/v1/sales-returns/{salesReturnId}/authorize` → post Inventory return receipt and store returned status.
3. System → request Accounting credit note, set `authorized`, update returned quantity, and publish `SalesReturnAuthorized`.
4. Sales representative → `POST /api/v1/sales-returns/{salesReturnId}/cancel` → for a draft or pre-posting authorized return, restore returned quantity and store `cancelled`; publish `SalesReturnCancelled`.

### Cancellation and rejection

1. Sales representative → `POST /api/v1/sales-orders/{salesOrderId}/cancel` → release remaining reservations for a draft, confirmed, partially reserved, or reserved order without delivered or invoiced quantity; set `cancelled`; publish `SalesOrderCancelled`.
2. Sales representative → `POST /api/v1/sales-orders/{salesOrderId}/reject` → release reservations; set `rejected`; publish `SalesOrderRejected`.
3. Sales representative → `POST /api/v1/sales-orders/{salesOrderId}/lines/{lineId}/cancel` → cancel unreserved line quantity; update status; publish `SalesOrderLineCancelled`.

### Sales order amendments

1. Sales representative → `POST /api/v1/sales-orders/{salesOrderId}/amendments` with a full target line list, reason, `If-Match`, and `Idempotency-Key` → validate the order has no delivery request, shipment, or customer invoice request, no delivered, invoiced, or returned quantity, and no unapproved credit hold.
2. System → validate items, units, tracking, warehouses, storage locations, and committed quantity floors; reprice changed lines, recheck discount overrides, and recheck credit for non-draft orders.
3. System → release reservations only for lines whose stock key changed, request reservation only for new or increased quantities, update lines, totals, reservations, and status, append the amendment record, increment the order version, write audit, and publish `SalesOrderAmended` atomically.
4. Sales representative → `GET /api/v1/sales-orders/{salesOrderId}/amendments` → read the cursor-paginated amendment history with resulting line and reservation snapshots.

### Intercompany link

1. Sales representative → `POST /api/v1/sales-orders/{salesOrderId}/link-purchase-order` → store valid link fields and increment version.

## Rules

### Quotations

- Quotation changes require `sales.order.manage` at the legal entity. Reads require entity `sales.read`, or tenant `sales.read` for unfiltered lists filtered to permitted entities. List filters legal entity, customer, and status; unknown status rejects with `PLATFORM_SETTING_VALUE_INVALID`. Lists use cursor pagination.
- Creating a quotation stores revision 1 and sets `currentRevisionId` and `revisionNumber` in the quotation view. Quotation list and detail read the current revision lines; revision list and detail expose every revision with an `isCurrent` flag. Lists use cursor pagination with a page-size ceiling of 200.
- Inactive legal entity rejects with `SALES_LEGAL_ENTITY_INACTIVE`. Inactive customer, non-customer partner, or inactive customer credit settings rejects with `SALES_CUSTOMER_INELIGIBLE`.
- A quotation requires at least one line. Inactive item rejects with `SALES_ITEM_INACTIVE`. Non-sellable item or missing company settings rejects with `SALES_ITEM_NOT_SELLABLE` or `MASTERDATA_ITEM_SETTINGS_MISSING`.
- Validity end date equals quotation date plus `Sales:QuotationValidityDays`. Default is 30. Negative values become zero.
- Issue rejects validity of zero or less with `SALES_QUOTATION_EXPIRED`. It rejects no line priced above zero with `SALES_PRICE_NOT_FOUND`.
- Issue succeeds only from `draft`, increments version, stores `confirmed`, and publishes `QuotationIssued`. Issue of `confirmed` returns HTTP 200. Issue of `accepted` rejects with `SALES_QUOTATION_TRANSITION_INVALID`.
- Accept requires `confirmed`. Accept of `draft` rejects with `SALES_QUOTATION_TRANSITION_INVALID`. Accept of `accepted` returns HTTP 200.
- Accept rejects a legal entity business date after validity end with `SALES_QUOTATION_EXPIRED`.
- Valid accept increments version, stores `accepted` and `acceptedAt`, appends audit, and publishes `QuotationAccepted`.
- Reject requires `sales.order.manage` at the legal entity, `If-Match` matching version, and `confirmed` status. It accepts an optional reason up to 500 characters, stores `rejected`, rejection time, and reason, increments version, appends audit, and publishes `QuotationRejected`. Already `rejected` returns HTTP 200 without another event. Other statuses reject with `SALES_QUOTATION_TRANSITION_INVALID`.

### Quotation revisions

- `POST /api/v1/quotations/{quotationId}/revisions` requires `sales.order.manage` at the quotation legal entity, `If-Match` matching quotation version, a current revision that is `draft` or `confirmed`, and an unexpired validity end date in the legal entity business date. Accepted, rejected, superseded, or expired quotations reject with `SALES_QUOTATION_TRANSITION_INVALID` or `SALES_QUOTATION_EXPIRED`. It copies the current revision dates, validity, currency, total, price, discount fields, and lines into a new draft revision with the next revision number, sets it current, supersedes the prior revision, increments quotation version, updates header commercial fields to the copy, and returns HTTP 201 with the revision view and quotation ETag. It publishes `QuotationRevisionCreated`.
- `GET /api/v1/quotations/{quotationId}/revisions` lists revisions with cursor pagination and reads entity `sales.read`; `GET /api/v1/quotations/{quotationId}/revisions/{revisionId}` returns one revision with its ETag. Unknown quotation or revision rejects with `PLATFORM_RESOURCE_NOT_FOUND`.
- `PUT /api/v1/quotations/{quotationId}/revisions/{revisionId}` requires `sales.order.manage`, the revision to be the current revision, revision status `draft`, an unexpired validity end date in the legal entity business date, and `If-Match` matching revision version. It recomputes prices, discounts, validity from `Sales:QuotationValidityDays`, totals, increments revision and quotation versions, replaces revision lines, and writes audit. Editing an accepted, rejected, confirmed, superseded, expired, or non-current revision rejects with `SALES_QUOTATION_TRANSITION_INVALID`, `SALES_QUOTATION_EXPIRED`, or HTTP 409 `SALES_QUOTATION_REVISION_SUPERSEDED`.
- `POST /api/v1/quotations/{quotationId}/revisions/{revisionId}/issue` marks the current draft revision `confirmed` with matching revision `If-Match`, applies the same priced-line and validity checks as issue, increments both revision and quotation versions, and publishes `QuotationIssued`.
- `POST .../revisions/{revisionId}/accept` and `POST .../revisions/{revisionId}/reject` act only on the current `confirmed` revision and require matching revision `If-Match`. Using an older revision, or a stale `X-Quotation-Revision-Id` request header on the current-revision accept or reject route, rejects with `SALES_QUOTATION_REVISION_SUPERSEDED` (409) without changing the quotation. Superseded revisions remain readable and immutable.
- Accepting a revision validates expiry against the legal entity business date, stores acceptance on both revision and header, and preserves prior revision records. Rejecting stores the optional reason on both current revision and header. Repeat current revision accept or reject returns HTTP 200 with the current revision unchanged.
- Quotation revisions preserve price, price-list code, selected break minimum quantity, discount, validity, currency, and total snapshots through existing pricing and discount helpers; tax remains resolved at customer invoice time from item settings. Order creation from a quotation resolves the current revision under the quotation lock and rejects a superseded revision with `SALES_QUOTATION_REVISION_SUPERSEDED`.

### Pricing, currency, and discounts

- Lines normalize quantity and price to item base unit. Conversion failure rejects with `MASTERDATA_CONVERSION_NOT_FOUND`. Non-positive converted quantity rejects with `SALES_QUANTITY_INVALID`.
- Explicit `unitPrice` stores source `manual` with no reference. Negative price rejects with `SALES_PRICE_INVALID`.
- Omitted `unitPrice` resolves through `IPriceResolver.ResolveSales` for customer, item, legal entity, date, unit, and requested quantity. Customer price list precedes item base sales price; the resolver applies the highest quantity price break at or below the requested quantity converted to the entry unit.
- Resolved price stores source `price_list` or `item_base`, its reference identifier as `priceReferenceId`, the matched price-list code as `priceListCode`, and the selected price-break minimum quantity as `priceBreakMinimumQuantity` (both null for base item pricing). Missing price rejects with `SALES_PRICE_NOT_FOUND`.
- `POST /api/v1/sales/pricing-preview` requires `sales.order.manage` in the body legal entity and returns the automatically priced unit amount, price source, reference id, price-list code, and selected break minimum for a customer, item, quantity, unit, and date using the same validation and pricing rules. It creates no document and does not replace server-side totals.
- Quotation and order views and amendment history expose `priceListCode` and `priceBreakMinimumQuantity` per line for audit; quotation revisions and quotation-derived orders copy both fields, and price-preserving amendments retain them.
- Converted unit price equals input price multiplied by input quantity divided by base quantity, rounded to four decimals when quantities differ.
- Line amount equals rounded base quantity multiplied by unit price multiplied by one minus discount percent divided by 100. Money rounds to four decimals, quantities to six, and percentages to four with midpoint away from zero.
- Prices must use legal entity base currency. Another currency rejects with `ACCOUNTING_CURRENCY_UNSUPPORTED`. Missing or non-three-letter currency rejects with `PLATFORM_SETTING_VALUE_INVALID`.
- Document total equals rounded sum of line amounts. Currency equals legal entity base currency.
- Views expose `priceSource`, `priceReferenceId`, `discountPercent`, `appliedMaxDiscountPercent`, `discountOverrideActorId`, and `discountOverrideReason`.
- Discount percent must be between 0 and 100. Otherwise, reject with `SALES_DISCOUNT_INVALID`.
- `Sales:MaxDiscountPercent` defaults to 0. Values below 0 clamp to 0; values above 100 clamp to 100.
- Discount above maximum requires `sales.discount.override` and non-empty `discountOverrideReason` up to 500 characters. Otherwise, reject with `SALES_DISCOUNT_OVERRIDE_REQUIRED`.
- Over-maximum lines store override actor, reason, and applied maximum. Later configuration changes do not alter them.
- Quotation-derived order lines must not carry positive discount. Positive discount rejects with `SALES_DISCOUNT_INVALID`, even with `sales.discount.override`.
- Manual order lines follow quotation discount maximum and override rules.

### Sales order creation and conversion

- Creating an order requires `sales.order.manage` at the order legal entity and at every referenced line warehouse, plus the quotation active entity and customer checks.
- Order needs at least one line with item, warehouse, positive quantity, and required date. Missing values reject with `PLATFORM_SETTING_VALUE_INVALID`.
- Items must be active, sellable, and have company settings in the order legal entity. Non-sellable rejects with `SALES_ITEM_NOT_SELLABLE`. Inactive rejects with `SALES_ITEM_INACTIVE`.
- Every line warehouse must exist in the tenant, belong to the order legal entity, and be active. Unknown, inactive, or foreign warehouses reject with `INVENTORY_LOCATION_INVALID` or `INVENTORY_WAREHOUSE_ENTITY_MISMATCH` and a line warehouse field.
- Every supplied storage location must exist in the tenant, belong to the line warehouse, and be active. Unknown or inactive locations reject with `INVENTORY_LOCATION_INVALID`. A location of another warehouse rejects with `INVENTORY_LOCATION_WAREHOUSE_MISMATCH`.
- Quotation-derived orders require an accepted `sourceQuotationId` for the same legal entity and customer. A quotation from another legal entity rejects with `PLATFORM_RESOURCE_NOT_FOUND`; a quotation for another customer rejects with `SALES_QUOTATION_MISMATCH`; non-accepted rejects with `SALES_QUOTATION_NOT_ACCEPTED`.
- Quotation conversion is exclusive. Order creation locks the source quotation row and checks for an existing order with that `sourceQuotationId`; a unique index on tenant and source quotation enforces the same rule concurrently. A duplicate or concurrent conversion rejects with `SALES_QUOTATION_ALREADY_CONVERTED`.
- Quotation-derived order requires one line per quotation line and stores each matched `sourceQuotationLineId`. Each line takes quotation item, effective unit price, price source, reference, and currency. Effective price equals quotation line amount divided by quoted quantity, or quoted unit price when quantity is zero.
- Quotation-derived line with the same base quantity takes the quotation line amount. Missing quotation lines or total difference rejects with `SALES_QUOTATION_MISMATCH`.
- Manual lines with explicit price use `manual`. Omitted price resolves through `ResolveSales`. Both apply discount rules.
- Line lot or serial must match item tracking. Non-lot items reject lots with `INVENTORY_LOT_NOT_APPLICABLE`. Non-serial items reject serials with `INVENTORY_SERIAL_NOT_APPLICABLE`. Empty lot or serial identifiers reject with `INVENTORY_LOT_NOT_FOUND` or `INVENTORY_SERIAL_NOT_FOUND`. A lot resolved to another item rejects with `INVENTORY_LOT_ITEM_MISMATCH`. Serial-tracked items require quantity one and reject other quantities with `INVENTORY_SERIAL_QUANTITY_INVALID`.
- Customer purchase order number is optional up to 64 characters. Customer purchase order date, when supplied, must be a valid calendar date.
- Ship-to snapshot fields are validated when any field is supplied: name up to 200 characters and address line 1 up to 200 characters are required; line 2 up to 200; city up to 120; postal code up to 20; country code is two letters; contact name up to 120; email is a valid address up to 254 characters; phone up to 32 characters. A supplied partner address is validated against the customer when a partner address contract supports the lookup; otherwise structured snapshot fields are accepted as validated order data.
- New order stores `draft`, customer purchase order and ship-to snapshot fields, allocates a `sales_order` number, increments version, and publishes `SalesOrderCreated` including source quotation line references, customer purchase order, and ship-to snapshot.
- `counterpartLegalEntityId` and `intercompanyPurchaseOrderId` must be both present or both absent. Otherwise, reject with `PLATFORM_SETTING_VALUE_INVALID`.
- Intercompany counterpart must differ from order legal entity and equal the customer partner legal entity. Otherwise, reject with `PLATFORM_SETTING_VALUE_INVALID`.

### Confirmation and credit control

- Confirmation requires `sales.order.manage` at the order legal entity and at every line warehouse, and matching version. `sales.credit.override` alone does not authorize confirmation.
- Confirmation revalidates every line warehouse, storage location, lot/serial tracking applicability, serial quantity one, and lot item match using the same rejection codes as creation.
- Only `draft` confirms. Other statuses reject with `SALES_ORDER_TRANSITION_INVALID`.
- Source quotation must be `accepted`. Otherwise, reject with `SALES_QUOTATION_NOT_ACCEPTED`. Legal entity business date must not exceed validity end. Otherwise, reject with `SALES_QUOTATION_EXPIRED`.
- Confirmation requires active customer with active credit settings for the legal entity. Otherwise, reject with `SALES_CUSTOMER_INELIGIBLE`.
- Items must be active, sellable, and have company settings in the order legal entity. Missing settings rejects with `SALES_CUSTOMER_INELIGIBLE`. Non-sellable rejects with `SALES_ITEM_NOT_SELLABLE`. Inactive rejects with `SALES_ITEM_INACTIVE`.
- Credit check calls `ICreditExposureReader.Get(customerId, legalEntityId)` with five-second timeout. Failure, timeout, or null rejects with `SALES_CREDIT_CHECK_UNAVAILABLE` and HTTP 503. Sales uses no cache.
- Exposure combines Accounting open customer invoice amounts with open order commitments from `ISalesOrderCommitmentReader.GetConfirmedCommitment`.
- Commitment equals rounded non-negative sum of `LineAmount - InvoicedAmount` for lines of orders in `confirmed`, `partially_reserved`, `reserved`, `partially_delivered`, `delivered`, and `partially_invoiced`.
- Credit limit 0 is zero, not unlimited. Customer inactive or exposure plus order total above limit blocks confirmation.
- Blocked confirmation requires `sales.credit.override` at the legal entity and non-empty `overrideReason` up to 500 characters. Missing permission or reason rejects with `SALES_CREDIT_BLOCKED` and HTTP 409. Longer reason rejects with `PLATFORM_SETTING_VALUE_INVALID`.
- The user who created the order cannot approve its credit override with `overrideReason`; the system rejects with `SALES_CREDIT_OVERRIDE_FORBIDDEN` and HTTP 403 even when that user holds `sales.credit.override`. Rejected or cancelled orders cannot be confirmed and reject with `SALES_ORDER_TRANSITION_INVALID`.
- Non-blocked orders confirm without consulting `sales.credit.override`.
- Confirmation stores line price source, reference, currency, unit, and quantity, plus exposure, limit, decision, observation time, `confirmedAt`, and optional override actor and reason. It increments version and publishes `SalesOrderConfirmed`.
- Confirmation and `SalesOrderConfirmed` commit together. Failed validation writes no confirmation event.
- Confirmation creates no production order. Manufacturing reads demand through `ISalesDemandReader`.

### Sales order amendments

- `POST /api/v1/sales-orders/{salesOrderId}/amendments` requires `sales.order.manage` at the order legal entity, `If-Match` matching order version, HTTP `Idempotency-Key`, and a non-empty reason up to 500 characters. It returns the amended order view with the new ETag.
- Idempotency stores operation `sales_order_amendment`, key, resulting amendment identifier, and a SHA-256 fingerprint of the order identifier, reason, target lines, and optional credit override reason. Replaying the same key and payload returns HTTP 200 with the order view and writes no duplicate amendment or reservation change. Reusing the key with another payload rejects with `SALES_IDEMPOTENCY_KEY_REUSED` (409).
- Amendment is allowed only for `draft`, `confirmed`, `partially_reserved`, or `reserved` orders with no delivery request, customer invoice request, or existing shipment, no delivered, invoiced, or returned quantity, and no unapproved credit hold (`creditDecision = blocked` without an override actor). Otherwise, reject with `SALES_ORDER_AMENDMENT_BLOCKED` (409).
- The request `lines` array is the full target line list. Every supplied line identifier must belong to the order and appear once; unknown identifiers reject with `PLATFORM_RESOURCE_NOT_FOUND`, duplicates or malformed payloads with `PLATFORM_SETTING_VALUE_INVALID`, and at least one line is required.
- Each line revalidates active sellable item settings, UOM conversion to base unit, tracking shape, warehouse and storage location scope, lot context, and required date. Item, quantity, unit, warehouse, storage location, lot, and serial may change only within the order legal entity and permission scope.
- Ordered quantity may not fall below the sum of existing reserved quantity, maximum delivered and invoiced quantity, and cancelled quantity. Reducing below that floor, or omitting such a committed line, rejects with `SALES_ORDER_QUANTITY_BELOW_COMMITTED` (422). Uncommitted omitted lines are removed; remaining lines are renumbered and at least one must remain.
- Price reuses existing line fields when item, base quantity, and unit are unchanged and no explicit unit price is supplied. Otherwise, explicit unit price is parsed as manual base-currency price; omitted price resolves again through `IPriceResolver.ResolveSales` at the order date and customer. Discount reuses existing percent when omitted or recalculated when supplied; over-maximum discount requires `sales.discount.override` and a reason (line override reason or amendment reason), storing the current actor and applied maximum, otherwise rejecting with `SALES_DISCOUNT_OVERRIDE_REQUIRED`.
- Draft amendments keep `draft`, reprice and update lines, totals, and version under the same order version rules, and defer credit and reservation evaluation until confirmation.
- Non-draft amendments revalidate active customer settings and call `ICreditExposureReader.Get`. The observed exposure already includes the current confirmed order, so projected exposure equals observed minus previous order total plus amended total. Inactive customer or projected exposure above credit limit requires `sales.credit.override`, a different actor from the order creator, and non-empty override reason (body `creditOverrideReason` or amendment reason). Missing permission rejects with `SALES_CREDIT_BLOCKED`; creator self-override rejects with `SALES_CREDIT_OVERRIDE_FORBIDDEN`. Approved credit clears prior override fields; blocked-with-override stores the new override actor and reason.
- Reservation adjustment reconciles active reservations first. Lines whose item, warehouse, storage location, lot, or serial changes release all old reservation rows through `IStockReservations.Release`; new lines, changed-key lines, and increased lines request only the needed quantity delta through `IStockReservations.ReserveMany` with key `sales-amend:{orderId}:{newOrderVersion}:{lineId}`. Unchanged lines keep existing reservations. Insufficient availability leaves a backorder rather than failing the amendment.
- Non-draft status is recomputed from amended lines: all ordered quantities covered by reserved, delivered or invoiced, and cancelled quantity become `reserved`; any reservation becomes `partially_reserved`; otherwise `confirmed`. Zero reservation changes never duplicate reservation rows.
- The amendment atomically stores the order and lines, appends a `SalesOrderAmendment` snapshot containing previous and resulting versions, statuses, totals, reason, and resulting line views with reserved quantities, writes the idempotency row, appends audit, and publishes `SalesOrderAmended`. Replayed or failed requests publish no duplicate event.
- `GET /api/v1/sales-orders/{salesOrderId}/amendments` requires entity `sales.read` and returns cursor-paginated amendment history with resulting line reservation snapshots, up to 200 rows per page.

### Reservations and sales order cancellation

- Status changes must follow the transition table. Invalid transitions reject with `SALES_ORDER_TRANSITION_INVALID` and leave status unchanged.
- Order lists filter legal entity, customer, and status. Unknown status rejects with `PLATFORM_SETTING_VALUE_INVALID`. Without `legalEntityId`, lists contain only entities permitted by `sales.read`; with `legalEntityId`, the actor must have `sales.read` scope at that entity.
- Order detail, list, reservation, and delivery paths reconcile each line from Inventory `GetActiveByDemand` with demand reference `Sales/sales_order/{id}`.
- Reconciliation removes inactive rows and updates remaining quantities. It sets reserved quantity to the active remaining sum. It sets backorder to ordered minus reserved minus delivered minus cancelled, with a floor of zero. It fills lot or serial from active reservations when absent.
- Reservation allows `confirmed`, `partially_reserved`, `reserved`, `partially_delivered`, and `partially_invoiced` only. Other statuses reject with `SALES_ORDER_TRANSITION_INVALID`.
- Reservation requires a storage location per line and validates tracking. Missing location rejects with `SALES_STORAGE_LOCATION_REQUIRED`. Missing lot rejects with `INVENTORY_LOT_REQUIRED`. Missing serial rejects with `INVENTORY_SERIAL_REQUIRED`.
- Non-lot items reject lots with `INVENTORY_LOT_NOT_APPLICABLE`. Non-serial items reject serials with `INVENTORY_SERIAL_NOT_APPLICABLE`. Serial-tracked lines require quantity one and reject other quantities with `INVENTORY_SERIAL_QUANTITY_INVALID`.
- Reservation checks the remaining quantity as ordered minus reserved minus maximum of delivered and invoiced minus cancelled. Non-serial availability queries Inventory through `IStockAvailabilityReader.Get` with the order legal entity, warehouse, storage location, lot, serial, and owned ownership scope; it never reads another legal entity's stock. Convert to line unit, subtract earlier allocation in the attempt, and request lesser of remaining and available quantity.
- Zero availability creates no reservation and reports full backorder. Shortfall never changes ordered quantity.
- Reservation expiry is now plus Inventory `ReservationExpiryDays`. Idempotency key is `sales-reserve:{orderId}:{lineId}:{orderVersion}:{attemptNumber}`, with `attemptNumber` equal to existing line rows.
- Outcome without a reservation leaves the line uncovered. Stored quantity comes from Inventory. Lot, serial, and storage location come from the request.
- Reservation moves `confirmed`, `partially_reserved`, or `reserved` to `reserved` when every line reserved plus delivered plus cancelled covers ordered quantity. It moves `confirmed` or `partially_reserved` to `partially_reserved` when any quantity is reserved. Other states keep status.
- Changed reservation increments version and publishes `SalesOrderReserved`. Unchanged attempt returns HTTP 200 with no version change or event.
- Cancellation requires `sales.order.manage` and matching version. Already `cancelled` returns HTTP 200. Only `draft`, `confirmed`, `partially_reserved`, and `reserved` orders with zero delivered and invoiced quantity qualify; other states reject with `SALES_ORDER_NOT_CANCELLABLE` and HTTP 409 without changing status.
- Cancellation reconciles reservations, calls Inventory `Release` for every remaining reservation row, removes the rows, and adds ordered minus maximum of delivered and invoiced minus cancelled to line cancelled quantity. It zeroes reserved and backorder and clears reservation references.
- Cancellation stores `cancelled`, optional reason up to 500 characters, cancellation time, increments version, writes audit, and publishes `SalesOrderCancelled` in the same transaction.
- Rejection requires `sales.order.manage`, matching version, and `confirmed` status. Already `rejected` returns HTTP 200.
- Rejection releases open reservations, removes rows, and zeroes reserved and backorder quantities. It stores `rejected`, an optional reason up to 500 characters, rejection time, increments version, and publishes `SalesOrderRejected`.
- Line cancellation is allowed only in `confirmed`, `partially_reserved`, `reserved`, `partially_delivered`, or `partially_invoiced`. It requires `sales.order.manage`, matching version, and an order line.
- Line cancellation quantity defaults to ordered minus maximum of delivered and invoiced minus reserved minus cancelled. Only unreserved, undelivered, uninvoiced quantity can be cancelled; supplied quantity must be positive and not above that remaining quantity. Otherwise, or with no remaining quantity, the system rejects with `SALES_QUANTITY_INVALID`.
- Line cancellation adds cancelled quantity and recomputes backorder as ordered minus reserved minus delivered minus cancelled with a zero floor. Existing reservations, reservation references, and reserved quantity stay intact; the ordered quantity never falls below delivered, invoiced, or cancelled quantity.
- If every line has zero delivered and invoiced quantity and cancelled quantity at least ordered quantity, the order becomes `cancelled`. Otherwise status follows fulfillment, then reservation coverage when unchanged. Invalid resulting transitions reject.
- Line cancellation sets cancellation reason and time when it cancels the order. It increments version and publishes `SalesOrderLineCancelled`.

### Delivery requests and goods issue

- Creating, confirming, or cancelling a delivery requires `sales.delivery.manage` at the warehouse. Reading requires `sales.read` at the legal entity, or tenant-level `sales.read` for unfiltered lists filtered to permitted entities.
- Delivery request requires order, warehouse, ship date, and at least one line. Order status must be `partially_reserved`, `reserved`, `partially_delivered`, or `partially_invoiced`. Other statuses reject with `SALES_ORDER_TRANSITION_INVALID`.
- A delivery request accepts an optional validated ship-to snapshot. When omitted, it copies the order ship-to snapshot. When supplied with any field, the same name, address, contact, country, and email rules as order creation apply.
- Every delivery line must reference an order line. Foreign lines reject with `PLATFORM_RESOURCE_NOT_FOUND`.
- Delivery warehouse must equal every order line warehouse. Otherwise, reject with `SALES_DELIVERY_WAREHOUSE_MISMATCH`. The warehouse and every resolved storage location must belong to the delivery legal entity and be active; missing or foreign references reject with 404 and business mismatches reject with 422.
- Supplied lot or serial must match the order line value when present. Mismatch rejects with `INVENTORY_LOT_MISMATCH` or `INVENTORY_SERIAL_MISMATCH`. Tracking and serial quantity one rules apply.
- Storage location is required from request or order line. Otherwise, reject with `SALES_STORAGE_LOCATION_REQUIRED`.
- Deliverable quantity equals reserved quantity minus pre-shipment delivery request quantities (`open`, `packed_ready`, and `packed`) for the line, with zero floor. Cumulative requested quantity above deliverable rejects with `SALES_DELIVERY_EXCEEDS_RESERVATION` and writes no delivery.
- Delivery lines copy order line price, discount, currency, unit, and amount. New delivery stores `open`, allocates a `delivery` number, increments version, and publishes `DeliveryRequested`.
- Confirming `open` needs matching version. Another non-open status rejects with `SALES_DELIVERY_TRANSITION_INVALID`.
- Confirmation requires order status `partially_reserved`, `reserved`, `partially_delivered`, or `partially_invoiced`. Other statuses reject with `SALES_ORDER_TRANSITION_INVALID`.
- Confirmation reconciles reservations, validates tracking and serial matching, and requires active reserved quantity above zero per line. Missing reservation rejects with `SALES_RESERVATION_MISSING`.
- Line requested quantity above order line reserved quantity rejects with `SALES_DELIVERY_EXCEEDS_RESERVATION`.
- Movement lines come from active reservations matching item, warehouse, storage location, lot, and serial. Each cites one reservation identifier. Reserved quantity must cover every delivery line; uncovered or mismatched quantity rejects with `SALES_DELIVERY_EXCEEDS_RESERVATION`.
- Confirmation calls Inventory `PostGoodsIssue` with key `sales-issue:{deliveryRequestId}`, source `Sales/delivery/{deliveryRequestId}`, and the exact delivery movement lines. Accepted quantity and line coverage must equal the requested lines and quantities; any partial acceptance, rejection, or difference rejects with `SALES_DELIVERY_ISSUE_MISMATCH` and rolls back all Sales changes.
- Inventory and Accounting rejections propagate unchanged through Sales delivery and return endpoints and roll back Sales changes. Inventory stock, location, reservation, and ledger codes plus Accounting invoice codes are documented by their owning modules; Sales wraps internal stock-result shape mismatches as Sales-owned codes. Rejected issues change no delivered quantity.
- Delivery line delivered quantity equals accepted Inventory quantity. Order line delivered quantity increments by accepted quantity.
- After issue, reserved quantity recomputes from active reservations. Backorder equals ordered minus reserved minus delivered minus cancelled with zero floor. Order status follows fulfillment rules.
- Shipment or legacy confirmation records `goodsIssueAt` as the actual goods issue instant and `goodsIssueDate` as the legal entity business date of that instant, stores `delivered` or `confirmed`, confirmed time, stock posting identifier and number, and increments delivery version.
- Shipment or legacy confirmation prepares one `CustomerInvoiceRequest` for lines with delivered quantity above zero and persists it as `requested` before commit and before Accounting. The request invoice date is the delivery `goodsIssueDate`, not the planned `shipDate`. The delivery stores the same invoice date.
- Confirmation and goods issue events expose `goodsIssueAt`, `goodsIssueDate`, and `invoiceDate`. Delivery views expose `goodsIssueAt`, `goodsIssueDate`, `invoiceDate`, and the ship-to snapshot; order views expose customer purchase order fields, ship-to snapshot, and source quotation line references.
- Posted result sets request `posted` with invoice identifier, number, net, tax, and total. Delivery stores invoice references and invoice date. Order lines increment invoiced quantity and status follows fulfillment. Publish `CustomerInvoiceRequested`.
- Accounting failure sets request `failed` with failure code or `SALES_INVOICE_UNAVAILABLE`. Delivery stays `confirmed` or `delivered`, invoiced quantities and amounts stay unchanged, and `DeliveryConfirmed` is published.
- Reconfirming a `confirmed` delivery or retrying a `delivered` delivery with a `requested` request resumes Accounting with stored request and key. It keeps one request per delivery and creates no second invoice. A `posted` request returns HTTP 200 without an Accounting call.
- Inventory `GoodsIssuePosted` events also project confirmation. Inbox discards duplicate event IDs. Matching delivery posting returns unchanged. Invalid status rejects with `SALES_DELIVERY_TRANSITION_INVALID`. Unmatched quantity rejects with `INVENTORY_LEDGER_PROJECTION_MISMATCH` and records failure code.
- Delivery lists filter legal entity, order, and status. Status must be `open`, `packed_ready`, `packed`, `confirmed`, `delivered`, or `cancelled`. Other values reject with `PLATFORM_SETTING_VALUE_INVALID`. Delivery views expose shipping instructions, carrier, tracking number, special handling, latest pick task identifier, number, status, and packing completion; lines expose picked and packed quantities.
- `POST /api/v1/deliveries/{deliveryRequestId}/cancel` and `POST /api/v1/delivery-requests/{deliveryRequestId}/cancel` cancel an unposted delivery. They require `sales.delivery.manage` at the delivery warehouse, `If-Match` on version, and `Idempotency-Key`. Already `cancelled` deliveries return HTTP 200 without releasing stock twice.
- Cancelling an `open` delivery releases its remaining reservation lines through Inventory, cancels any active pick task, cancels planned shipments for the delivery with `ShipmentStatusChanged` events, reconciles order line reserved quantities, increments delivery, order, and cancelled shipment versions, writes audit, and publishes `DeliveryCancelled`. A pre-shipment `packed_ready` or `packed` delivery rejects cancellation with `SALES_DELIVERY_TRANSITION_INVALID`. A `confirmed` or `delivered` delivery or one with a stock posting rejects with `SALES_DELIVERY_POSTED` and HTTP 409; posted deliveries are corrected through returns or Inventory reversal paths instead.

### Pick tasks

- `POST /api/v1/sales/deliveries/{deliveryRequestId}/pick-tasks` requires `sales.delivery.manage` at the warehouse, `If-Match` matching the delivery version, and HTTP `Idempotency-Key`. Replaying the key returns the existing task with HTTP 200; reusing it for another delivery rejects with `SALES_IDEMPOTENCY_KEY_REUSED` (409).
- Pick task creation requires an `open` delivery. A posted delivery rejects with `SALES_DELIVERY_POSTED`; any other status rejects with `SALES_DELIVERY_TRANSITION_INVALID`. A second active task for the same delivery rejects with `SALES_PICK_TASK_DUPLICATE` (409), enforced by a partial unique index on active statuses.
- Generation copies each open delivery line in line order, assigns a sequential task line number, and requires positive reserved coverage matching item, warehouse, storage location, lot, and serial. Missing or short coverage rejects with `SALES_DELIVERY_EXCEEDS_RESERVATION` (422) and writes no task.
- New pick tasks allocate a `Sales/pick_task` number (`PICK` prefix), store `open`, version 1, and the creator, and publish `PickTaskCreated`. Creation does not increment the delivery version.
- `GET /api/v1/sales/pick-tasks` filters legal entity, delivery request, and status (`open`, `in_progress`, `completed`, `cancelled`) with cursor pagination and page-size ceiling 200. `GET /api/v1/sales/pick-tasks/{pickTaskId}` returns the task and lines with ETag and requires `sales.read` at the task legal entity.
- `POST /api/v1/sales/pick-tasks/{pickTaskId}/record-picks` requires `sales.delivery.manage` at the task warehouse, matching task `If-Match`, and an active task. Payload lines identify task lines and absolute picked quantities; duplicate or foreign line identifiers and non-positive quantities reject. Picked quantity above the task line or delivery line quantity rejects with `SALES_PICK_QUANTITY_INVALID` (422).
- Recording picks validates tracking through item tracking rules, requires the chosen storage location to be active in the task warehouse and legal entity, validates active reservation coverage for the picked quantity and stock key, and validates available owned stock at the location through `IStockAvailabilityReader.Get`. Insufficient stock rejects with `INVENTORY_INSUFFICIENT_AVAILABLE` (422); invalid location rejects with `SALES_LOCATION_INVALID`; short reservation rejects with `SALES_DELIVERY_EXCEEDS_RESERVATION`. Recording picks does not consume stock or reservations.
- A valid record-picks call updates the selected task lines, stores picked status on full lines, moves the task to `in_progress`, increments task version, writes audit, and returns the task with ETag. A zero picked quantity is not accepted; quantities above the task line remain unchanged on rejection.
- `POST /api/v1/sales/pick-tasks/{pickTaskId}/complete` requires matching task `If-Match` and an active task whose delivery is still `open`. Every task line must have picked quantity equal to required quantity, and task coverage must match every delivery line requested quantity; otherwise reject with `SALES_PICK_TASK_NOT_COMPLETE` (409). Completion also validates reservation coverage and available stock.
- Completion stores `completed`, completion time, increments task and delivery versions, stores delivery `packed_ready`, writes audit, and publishes `PickCompleted`. A task line quantity above delivery quantity rejects with `SALES_PICK_QUANTITY_INVALID`.
- `POST /api/v1/sales/pick-tasks/{pickTaskId}/cancel` requires matching task `If-Match`, accepts optional reason up to 500 characters, stores `cancelled`, increments version, writes audit, and returns the task. Already cancelled returns HTTP 200 with the same version. Completed tasks reject with `SALES_PICK_TASK_TRANSITION_INVALID` (409). Delivery cancellation also cancels active tasks.

### Packing and shipping instructions

- `GET /api/v1/sales/deliveries/{deliveryRequestId}/packing` requires `sales.read` at the delivery legal entity, returns `packages`, per-delivery-line requested, packed, and remaining quantities, packing completion, and delivery version with ETag.
- `POST /api/v1/sales/deliveries/{deliveryRequestId}/packing` requires `sales.delivery.manage` at the warehouse, matching delivery `If-Match`, a completed pick task, and delivery status `packed_ready` or `packed`. Posted deliveries reject with `SALES_DELIVERY_POSTED`; other statuses reject with `SALES_DELIVERY_TRANSITION_INVALID`.
- Packing payloads create packages or update existing packages owned by the delivery. Updates accept an optional package `version`; mismatch rejects with `PLATFORM_CONCURRENCY_CONFLICT` (409). Package type is required up to 64 characters; package quantity defaults to one, must be positive, and is rounded to six decimals; gross weight is non-negative when supplied; dimensions are up to 128 characters.
- Every package requires at least one content line referencing a delivery line with a positive quantity in the delivery line unit. Content lot and serial default to the completed pick task lot and serial and, when supplied, must match; mismatch rejects with `INVENTORY_LOT_MISMATCH` or `INVENTORY_SERIAL_MISMATCH`. Tracking rules apply, duplicate delivery line/lot/serial content in one package rejects, and aggregate packed quantity per delivery line above requested quantity rejects with `SALES_PACKING_INVALID` (422).
- Creating a package allocates a `Sales/pack_record` number (`PKG` prefix). Updates preserve the package number, increment package version, and replace content lines. Delivery version increments, and full packing marks the delivery `packed` while partial packing keeps or returns it to `packed_ready`. Packing writes audit and publishes `PackRecorded`. Packing never posts stock.
- `PUT /api/v1/sales/deliveries/{deliveryRequestId}/instructions` requires `sales.delivery.manage` at the warehouse, matching delivery `If-Match`, and an `open`, `packed_ready`, or `packed` delivery. Posted deliveries reject with `SALES_DELIVERY_POSTED`; other statuses reject with `SALES_DELIVERY_TRANSITION_INVALID`. Protected updates keep prior values on rejection, increment version, append audit, and return ETag.
- Instruction lengths are bounded: `shippingInstructions` up to 2000, `carrier` up to 128, `trackingNumber` up to 128, and `specialHandling` up to 500 characters. Empty values clear the field. A tracking number without a carrier rejects with `SALES_DELIVERY_INSTRUCTION_INVALID` (422).
- `POST /api/v1/sales/deliveries/{deliveryRequestId}/ship` requires `sales.delivery.manage` at the warehouse, matching delivery `If-Match`, and HTTP `Idempotency-Key`. It requires delivery status `packed_ready` or `packed`, a completed pick task covering the delivery quantities, a non-empty carrier, and valid instruction lengths. When `Sales:RequirePacking` is true (default), status must be `packed`; otherwise reject with `SALES_PACKING_INCOMPLETE` (409). Missing carrier rejects with `SALES_DELIVERY_INSTRUCTION_INVALID`.
- Shipment builds goods issue lines from the actual picked storage location, lot, and serial of each pick line and its active reservation, validates the Inventory result line shape and quantity exactly matches, and calls `IStockMovementPostings.PostGoodsIssue` with key `sales-issue:{deliveryRequestId}`. Inventory and stock-result validation rejections propagate unchanged and roll back shipment.
- Shipment updates delivered and order quantities, sets delivery `delivered`, stores goods issue timestamp and business date, stocks posting references, invoice date, and increments delivery version. It stores one `CustomerInvoiceRequest` as `requested`, appends audit, synchronizes the delivery shipment (transitioning an existing planned shipment or creating a new `in_transit` shipment with its package snapshots and `ShippedAt = goodsIssueAt`), publishes `ShipmentStatusChanged` or `ShipmentCreated` plus `ShipmentDispatched` and `DeliveryConfirmed`, and continues the same invoice request flow as direct confirmation.
- Shipment records its `sales_delivery_ship` idempotency key on success and posts goods issue only once. Replaying the same key or calling ship on an already confirmed or delivered delivery returns the existing delivery with HTTP 200 and no second stock or invoice effect. Reusing the ship key for another delivery rejects with `SALES_IDEMPOTENCY_KEY_REUSED` (409).
- The legacy `POST /api/v1/delivery-requests/{deliveryRequestId}/confirm` endpoint stays available for an `open` delivery with no active pick task and sets `confirmed`; it uses the same goods issue, invoice, audit, and retry rules. Once shipped, `delivered` and `confirmed` deliveries accept customer invoice requests and returns.

### Shipments and proof of delivery

- `GET /api/v1/shipments` requires `sales.read` scoped to the legal entity, or tenant `sales.read` without a legal entity filter filtered to permitted entities. Filters legal entity, delivery request, status (`planned`, `in_transit`, `delivered`, `cancelled`), carrier, and tracking number; carrier and tracking match case-insensitive substrings. Unknown status rejects with `PLATFORM_SETTING_VALUE_INVALID`. Lists use cursor pagination with a page-size ceiling of 200 and return shipment summaries with package snapshots and proof of delivery but omit tracking event history.
- `GET /api/v1/shipments/{shipmentId}` requires `sales.read` at the shipment legal entity and returns shipment detail including delivery and order numbers, package snapshots, tracking events ordered by occurrence and creation time, and proof of delivery with ETag. Missing, foreign-tenant, or unpermitted-entity identifiers answer 404.
- Delivery view and list expose the latest non-cancelled shipment summary, or the latest cancelled shipment when none is active: identifier, number, status, carrier, tracking number, shipped time, estimated delivery time, delivered time, proof recipient and received time, and version. Order detail rolls up the latest shipment per delivery and order list fulfillment includes the latest shipment status.
- `POST /api/v1/deliveries/{deliveryRequestId}/shipments` requires `sales.delivery.manage` at the delivery warehouse, matching delivery `If-Match`, and HTTP `Idempotency-Key`. It creates a `planned` shipment with a `Sales/shipment` number (`SHP` prefix), snapshots current delivery package records, and increments no delivery version. A cancelled delivery rejects with `SALES_DELIVERY_TRANSITION_INVALID` (409); an existing non-cancelled shipment rejects with `SALES_SHIPMENT_DUPLICATE` (409).
- Shipment carrier is required up to 128 characters; tracking number is optional up to 128 characters and, when non-empty, unique per tenant and carrier; estimated delivery time is stored in UTC. Duplicate tracking rejects with `SALES_SHIPMENT_TRACKING_DUPLICATE` (409). Creation stores operation `sales_shipment_create`, the key, resulting shipment identifier, and a SHA-256 fingerprint of the delivery identifier, normalized carrier, tracking number, and estimated delivery time. Replaying the same key and payload returns HTTP 200 with the shipment, ETag, and no duplicate shipment or event; reusing the key for another payload rejects with `SALES_IDEMPOTENCY_KEY_REUSED` (409). Successful creation writes audit and publishes `ShipmentCreated`.
- `PATCH /api/v1/shipments/{shipmentId}` requires `sales.delivery.manage` at the shipment warehouse and matching shipment `If-Match`. It replaces editable carrier, tracking number, and estimated delivery time; it cannot change delivery or legal entity. `delivered` and `cancelled` shipments reject with `SALES_SHIPMENT_TERMINAL` (409). Tracking uniqueness applies excluding the shipment itself, and success increments version, writes audit, and returns ETag.
- `POST /api/v1/shipments/{shipmentId}/dispatch` requires `sales.delivery.manage` at the shipment warehouse and matching shipment `If-Match`. Only a `planned` shipment whose delivery is `confirmed` or `delivered` with a goods issue posting can dispatch; otherwise reject with `SALES_SHIPMENT_TRANSITION_INVALID` or `SALES_DELIVERY_NOT_CONFIRMED` (409). Dispatch sets `in_transit`, `ShippedAt` to the delivery goods issue time (or current time for a standalone dispatch), refreshes package snapshots, increments version, writes audit, and publishes `ShipmentStatusChanged` and `ShipmentDispatched`. Dispatch posts no stock movement; goods issue remains the Inventory posting.
- Dispatch on `POST /api/v1/sales/deliveries/{deliveryRequestId}/ship` transitions an existing planned shipment to `in_transit` using the goods issue timestamp and emits the same status and dispatch events; when no active shipment exists, it creates an `in_transit` shipment from the delivery carrier and tracking number, snapshots packages, writes audit, and publishes `ShipmentCreated` and `ShipmentDispatched`. Legacy confirmation transitions an existing planned shipment to `in_transit` but does not auto-create one without carrier instruction. Replaying `ship` returns the existing delivery and performs no second shipment or stock effect.
- `POST /api/v1/shipments/{shipmentId}/events` requires `sales.delivery.manage` at the shipment warehouse and matching shipment `If-Match`. Tracking milestone status is required up to 64 characters; location is optional up to 200; description is optional up to 1000; occurrence time defaults to current UTC. Events are accepted only while the shipment is `in_transit`; `planned` rejects with `SALES_SHIPMENT_TRANSITION_INVALID` (409), `delivered` and `cancelled` reject with `SALES_SHIPMENT_TERMINAL` (409), and occurrence before `ShippedAt` rejects with `SALES_SHIPMENT_EVENT_TIMESTAMP_INVALID` (422). Appending an event stores the current shipment version on the event, increments shipment version, writes audit, returns the shipment view with events, and changes no shipment status or stock.
- `POST /api/v1/shipments/{shipmentId}/deliver` and `POST /api/v1/shipments/{shipmentId}/proof-of-delivery` require `sales.delivery.manage` at the shipment warehouse and matching shipment `If-Match`. Only an `in_transit` shipment with no proof can record a proof; `planned` rejects with `SALES_SHIPMENT_TRANSITION_INVALID` (409), `cancelled` rejects with `SALES_SHIPMENT_TERMINAL` (409), and an existing proof or `delivered` shipment rejects with `SALES_PROOF_OF_DELIVERY_EXISTS` (409). Recipient name is required up to 200; received time is required UTC and cannot precede `ShippedAt` (`SALES_PROOF_OF_DELIVERY_INVALID`, 422); signature up to 2000, note up to 1000, photo reference and document reference up to 500 are optional. Recording creates the one proof with `recordedBy` from the session, sets shipment `delivered` and `DeliveredAt` to received time, increments versions, writes audit, and publishes `ShipmentStatusChanged`, `ShipmentDelivered`, and `ProofOfDeliveryRecorded`. No stock or financial effect is posted.
- `PATCH /api/v1/shipments/{shipmentId}/proof-of-delivery` requires `sales.delivery.manage` at the shipment warehouse and matching shipment `If-Match`. It is allowed only for a `delivered` shipment with an existing proof; `cancelled` rejects with `SALES_SHIPMENT_TERMINAL` (409), other statuses with `SALES_SHIPMENT_TRANSITION_INVALID` (409), and missing proof with `PLATFORM_RESOURCE_NOT_FOUND` (404). It validates the same fields and timestamp rule, increments proof and shipment versions, updates `DeliveredAt` to the corrected received time, writes audit, returns ETag, and publishes `ProofOfDeliveryRecorded` with action `updated`.
- `POST /api/v1/shipments/{shipmentId}/cancel` requires `sales.delivery.manage` at the shipment warehouse and matching shipment `If-Match`, and accepts an optional reason up to 500 characters. Only `planned` shipments cancel; `in_transit` rejects with `SALES_SHIPMENT_TRANSITION_INVALID` (409), `delivered` and `cancelled` reject with `SALES_SHIPMENT_TERMINAL` (409). Cancellation stores `cancelled`, increments version, writes audit, and publishes `ShipmentStatusChanged` with the reason. Delivery cancellation cancels planned shipments and rejects cancellation when any shipment is `in_transit` or `delivered` with `SALES_DELIVERY_POSTED` (409).

### Customer invoice requests and tax

- Listing requires entity `sales.read`, or tenant `sales.read` without legal entity filter. Status filters allow `requested`, `posted`, and `failed`. Other values reject with `PLATFORM_SETTING_VALUE_INVALID`.
- Create or retry requires `sales.delivery.manage` at delivery legal entity and HTTP `Idempotency-Key`. Replayed HTTP key returns stored request with HTTP 200.
- Delivery must belong to supplied order. Otherwise, reject with `SALES_DELIVERY_ORDER_MISMATCH`. Delivery must be `confirmed` or `delivered`. Otherwise, reject with `SALES_DELIVERY_NOT_CONFIRMED`.
- Delivery has one invoice request. A `posted` request returns HTTP 200 without Accounting call.
- New, `requested`, and `failed` requests persist or replace as `requested` before Accounting. The request invoice date is the delivery `goodsIssueDate`; a legacy confirmed delivery without a goods issue date uses its planned ship date as the fallback invoice date. Concurrent unique conflict returns existing delivery request with HTTP 200.
- A request invoice date after the legal entity current business date is not sent to Accounting. The request stores `failed` with failure code `SALES_INVOICE_DATE_FUTURE`.
- Request line quantity equals delivery line delivered quantity. Net unit price equals order line unit price multiplied by one minus discount divided by 100, rounded to four decimals. Line amount uses delivered quantity, order unit price, and discount.
- Request currency is order currency. Payment terms code and tax registration come from customer credit settings for the delivery legal entity when non-empty.
- Line tax code comes from item settings `SalesTaxCode`, then `DefaultTaxCode`. Missing both fails request with `SALES_TAX_CODE_MISSING` without incrementing invoiced quantity. Settings failure stores its code and skips Accounting.
- Accounting idempotency key reuses the stored key when present. Otherwise it is `sales:CustomerInvoiceRequest:{deliveryRequestId}:{deliveryVersion}`.
- `ICustomerInvoicing.RequestInvoice` receives the key, tenant, actor, legal entity, customer, delivery identifier, and delivery number. It also receives the request invoice date equal to the actual goods issue business date, currency, payment terms, tax registration, and lines with tax code.
- Accounting rejection stores its code as failure code. Unavailability stores `SALES_INVOICE_UNAVAILABLE`. Failure stores `failed` and changes no invoiced quantity or amount.
- Posted result stores invoice identifier, number, currency, net, tax, and total. Invoiced quantity increments per order line. Net amount apportions by request line amount, with last group receiving rounding remainder.
- Retrying a `failed` or `requested` request needs a fresh HTTP key, reuses the stored Accounting key, and returns HTTP 200. New request returns HTTP 201.
- Invoiced quantity and amount come only from Accounting results. No Sales endpoint sets invoiced quantity directly.

### Sales returns and credit notes

- Reading requires entity `sales.read`, or tenant `sales.read` without filter; unfiltered lists return only permitted entities. Status filters allow `draft`, `authorized`, and `cancelled`. Other values reject with `PLATFORM_SETTING_VALUE_INVALID`.
- Creating requires `sales.return.manage` at delivery warehouse, order, delivery, non-empty reason up to 500 characters, and at least one positive line. Missing delivery rejects with `SALES_RETURN_DELIVERY_REQUIRED`.
- Delivery must belong to order and be `confirmed` or `delivered`. Otherwise, reject with `SALES_RETURN_DELIVERY_REQUIRED`.
- Each line must reference an order line and its matching delivery line. Missing delivery line defaults to the matching line. Foreign lines reject with `SALES_RETURN_DELIVERY_REQUIRED` or `SALES_RETURN_ITEM_MISMATCH`.
- Supplied item identifier must match delivered item. Otherwise, reject with `SALES_RETURN_ITEM_MISMATCH`.
- Lot and serial default to delivery line values. Differing supplied values reject with `INVENTORY_LOT_MISMATCH` or `INVENTORY_SERIAL_MISMATCH`. Tracking and serial quantity one rules apply.
- Returnable quantity equals delivered minus authorized and draft return quantities. Excess rejects with `SALES_RETURN_EXCEEDS_DELIVERED`.
- New return stores `draft`, allocates a `sales_return` number, stores price, discount, currency, and line amounts, increments version, and publishes `SalesReturnCreated`.
- Authorization requires `sales.return.manage` for every line warehouse and matching version. Already `authorized` returns HTTP 200. Non-draft rejects with `SALES_RETURN_TRANSITION_INVALID`.
- Authorization revalidates quantity against delivered minus authorized returns. Excess rejects with `SALES_RETURN_EXCEEDS_DELIVERED`. Line mismatch rejects with `SALES_RETURN_ITEM_MISMATCH`.
- Authorization calls Inventory `PostSalesReturnReceipt` with key `sales-return:{salesReturnId}`, source `Sales/sales_return/{salesReturnId}`, and original delivery lot consumptions when both lots exist. Result lines must equal return lines. Otherwise, reject with `INVENTORY_LEDGER_PROJECTION_MISMATCH`.
- Sales stores each line stock status and disposition reference from Inventory. Sales never writes stock status. Inventory applies its quality gate and opens inspection when required.
- Header stock status is the single distinct line status, `quality_hold` if multiple statuses include it, or the first status. Header disposition reference is the single distinct reference, the first `quality_hold` line reference if multiple exist, or the first reference.
- Authorization calls `ICustomerReturnCrediting.CreditReturn` with key `sales-return-credit:{salesReturnId}` and tenant, actor, legal entity, customer, delivery, return identifier, and return number. It supplies item, quantity, unit lines, first-line currency, current UTC date, reason, and correlation identifier.
- Accounting returns a credit note only with a posted or partially paid invoice for the delivery and a valid credit. Otherwise credit fields stay null and the return authorizes.
- Authorization adds returned quantities to order lines and stores `authorized`, time, stock posting identifier, and stock posting number. It also stores header stock status and disposition reference, credit fields, increments version, and publishes `SalesReturnAuthorized`.
- Return detail loads lot status through `GetLotContext` for authorized returns with a lot. A line awaits Quality disposition when stored status is `quality_hold` and lot status is absent or `quality_hold`. Header awaits when any line awaits or no lines exist and header status is `quality_hold`.
- `POST /api/v1/sales-returns/{salesReturnId}/cancel` cancels a `draft` or an `authorized` return before stock receipt or credit note. It requires `sales.return.manage` at every line warehouse, `If-Match`, and `Idempotency-Key`. Already `cancelled` returns HTTP 200 without changing quantities twice.
- Return cancellation restores order returned quantities only when the return was authorized, stores `cancelled`, cancellation time, optional reason up to 500 characters, increments version, writes audit, and publishes `SalesReturnCancelled`. A return with a stock posting or credit note rejects with `SALES_RETURN_POSTED` and HTTP 409; posted returns are reversed through Inventory return-receipt reversal and Accounting credit-note reversal in their owning modules.

### Intercompany linking

- Linking requires `sales.order.manage` at order legal entity and matching version. Both `purchaseOrderId` and `counterpartLegalEntityId` must be non-empty. Otherwise, reject with `PLATFORM_SETTING_VALUE_INVALID`.
- Cancelled or rejected orders cannot link. Existing links to another order or counterpart reject. Counterpart must differ from order legal entity and equal customer partner legal entity. Invalid links reject with `PLATFORM_SETTING_VALUE_INVALID`.
- Valid link stores both fields, increments version, and appends audit.
 
### Document output
- `GET /api/v1/quotations/{quotationId}/document`, `GET /api/v1/sales-orders/{salesOrderId}/document`, `GET /api/v1/deliveries/{deliveryRequestId}/document`, and `GET /api/v1/sales-returns/{salesReturnId}/document` require entity `sales.read` and return self-contained printable HTML with content type `text/html; charset=utf-8` and an `ETag` from the record version. Missing, foreign-tenant, or out-of-scope legal-entity records answer `PLATFORM_RESOURCE_NOT_FOUND` (404); a session without `sales.read` answers `PLATFORM_PERMISSION_DENIED` (403).
- Quotation and sales order documents show document number, status, version, legal entity name, address, and tax registration, customer code and name, dates, revision or customer purchase order and ship-to details where applicable, and lines with item code and name, UOM, quantities, unit prices, discounts, line amounts, tax where present, and order totals. Sales orders include ordered, delivered, returned, and reserved quantities; quotation documents include the selected current or historical revision.
- Delivery notes show document number, status, version, legal entity and customer identity, sales order reference, planned and actual ship dates, goods issue date, shipping instructions, carrier, tracking number, special handling, lines with ordered, requested, delivered quantities and prices, and signature blocks. Return notes show document number, status, version, legal entity and customer identity, original order and delivery references, return reason, lines with ordered, delivered, and returned quantities and prices, stock status, disposition reference, credit note reference, and signature blocks.
- Sales documents are not tax invoices. Every rendered sales document includes an explicit notice that it is not a tax invoice, uses inline print CSS only, references no external styles, scripts, images, or other resources, escapes every rendered value, and formats dates, quantities, and money through shared invariant helpers.
- Rendering documents writes no Sales, Inventory, Accounting, Quality, or audit rows.

### Integration order intake

- `POST /api/v1/integration/sales-orders` is the inbound customer-order adapter for a scoped service account. It requires `sales.order.manage` at the target legal entity, `Idempotency-Key`, and body `externalSystem` plus `externalId`.
- Intake records the delivery in the Platform inbound inbox, maps the payload to the same sales-order domain creation rules (pricing, discounts, reservations, credit checks, numbering, audit, and `SalesOrderCreated` outbox event), links an external reference to the created `SalesOrder` under module `sales`, and marks the inbox message processed with the response view.
- A duplicate with the same key and payload returns the stored view with HTTP 200 and `X-Integration-Replay: true`; a key reused with a different payload fails `PLATFORM_INTEGRATION_INBOX_CONFLICT`. A domain rejection marks the delivery failed and rethrows the original problem response. A valid delivery returns HTTP 201.

### Projections and scope controls

- `ISalesOrderCommitmentReader.GetConfirmedCommitment` supplies rounded non-negative open order line amount minus invoiced amount to Accounting credit exposure.
- `ISalesDemandReader.ReadDemand` supplies demand for orders in `confirmed`, `partially_reserved`, `reserved`, `partially_delivered`, and `partially_invoiced`. Quantity is ordered minus delivered minus cancelled, limited to positive values and horizon. Required date clamps to horizon start. Lines order by required date, document number, and line identifier.
- `IOpenSalesOrderLineReader.HasOpenLines` reports item presence on orders outside `cancelled`, `rejected`, and `completed`. Master Data uses it before item deactivation.
- `IReserveDemandSource` exposes reservable orders in `confirmed`, `partially_reserved`, `reserved`, `partially_delivered`, or `partially_invoiced` to Inventory demand search.
- `IOpenScopeTransactionReader` reports open Sales documents for legal entity, warehouse, and storage location scope. Open orders exclude `completed`, `cancelled`, and `rejected`. Open deliveries use `open`, `packed_ready`, and `packed`. Open returns use `draft`. Open invoice requests exclude `posted`. Delivery creation counts `open`, `packed_ready`, and `packed` delivery quantities against remaining reservation availability.
- Sales mutations check scope authorization at legal entity, warehouse, or storage location. Unfiltered read lists need tenant-level permission and filter to permitted legal entities. Detail reads require `sales.read` scope at the record legal entity; missing, foreign-tenant, or unpermitted-entity identifiers answer 404.
- Attachment validators register `sales.quotation`, `sales.order`, `sales.delivery`, and `sales.return` with `IAttachmentEntityValidator`, resolving the owning record tenant and legal entity scope.

## Contracts

| Contract or event | Direction | Counterpart | Meaning |
|---|---|---|---|
| `IStockReservations.GetActiveByDemand` | Inbound | Inventory | Reconcile reservations and backorder. |
| `IStockReservations.ReserveMany` | Inbound | Inventory | Reserve quantities with expiry and tracking. |
| `IStockReservations.Release` | Inbound | Inventory | Release reservation on order cancellation. |
| `IStockReservations.ReleaseQuantity` | Inbound | Inventory | Release line reservation quantity on delivery cancellation. |
| `IStockAvailabilityReader.Get` | Inbound | Inventory | Read availability scoped to legal entity, warehouse, location, lot, serial, and owned stock. |
| `IInventorySettingsReader.Get` | Inbound | Inventory | Read `ReservationExpiryDays`. |
| `IStockMovementPostings.PostGoodsIssue` | Inbound | Inventory | Post goods issue and return accepted quantities. |
| `IStockMovementPostings.PostSalesReturnReceipt` | Inbound | Inventory | Post return receipt and return status and disposition reference. |
| `ILotContextReader.GetLotContext` | Inbound | Inventory | Read lot status for return detail and reject a lot resolved to another item on order lines. |
| `IWarehouseDirectory` | Inbound | Platform | Validate warehouse legal entity and active state, and storage location warehouse and active state, for order lines. |
| `GoodsIssuePosted` | Consumed | Inventory | Project delivery confirmation and invoice preparation. |
| `ICreditExposureReader.Get` | Inbound | Accounting | Read exposure, limit, and inactive flag. |
| `ICustomerInvoicing.RequestInvoice` | Inbound | Accounting | Issue idempotent invoice. |
| `ICustomerReturnCrediting.CreditReturn` | Inbound | Accounting | Credit returned lines. |
| `ISalesOrderCommitmentReader.GetConfirmedCommitment` | Outbound | Accounting | Supply order commitment. |
| `ISalesDemandReader.ReadDemand` | Outbound | Manufacturing | Supply sales demand. |
| `IShipmentReader.ReadShipments` | Outbound | Reporting | Supply tenant and legal-entity shipment summaries with delivery, order, status, carrier, tracking, shipped, estimated delivery, delivered, recipient, and received times for a shipped-time window. |
| `IOpenSalesOrderLineReader.HasOpenLines` | Outbound | Master Data | Check item open lines. |
| `IReserveDemandSource` | Outbound | Inventory | Expose reservable orders. |
| `QuotationCreated` | Published | Platform webhooks, Reporting | New draft quotation. |
| `QuotationIssued` | Published | Platform webhooks, Reporting | Confirmed quotation. |
| `QuotationAccepted` | Published | Platform webhooks, Reporting | Accepted quotation. |
| `QuotationRejected` | Published | Platform webhooks, Reporting | Rejected quotation with reason. |
| `QuotationRevisionCreated` | Published | Platform webhooks, Reporting | New draft quotation revision copied from current. |
| `SalesOrderCreated` | Published | Platform webhooks, Reporting | New draft order. |
| `SalesOrderConfirmed` | Published | Accounting, Manufacturing, Procurement, Reporting | Confirmed order with credit result. |
| `SalesOrderReserved` | Published | Platform webhooks, Reporting | Reservation result. |
| `SalesOrderCancelled` | Published | Manufacturing, Reporting | Cancelled order with reason. |
| `SalesOrderRejected` | Published | Reporting | Rejected order with reason. |
| `SalesOrderLineCancelled` | Published | Reporting | Line cancellation result. |
| `SalesOrderAmended` | Published | Platform webhooks, Inventory, Accounting, Reporting | Confirmed order amendment with totals, credit, and reservations. |
| `DeliveryRequested` | Published | Inventory, Reporting | Open delivery request. |
| `PickTaskCreated` | Published | Platform webhooks, Reporting | Open pick task generated from delivery lines. |
| `PickCompleted` | Published | Platform webhooks, Reporting | Pick task completed and delivery packed-ready. |
| `PackRecorded` | Published | Platform webhooks, Reporting | Pack records created or updated with contents. |
| `ShipmentCreated` | Published | Platform webhooks, Reporting | Shipment opened with delivery, carrier, tracking, and package snapshots. |
| `ShipmentStatusChanged` | Published | Platform webhooks, Reporting | Shipment status transition with previous and resulting status and reason. |
| `ShipmentDispatched` | Published | Platform webhooks, Inventory, Accounting, Reporting | Shipment in transit with goods issue and carrier details. |
| `ShipmentDelivered` | Published | Platform webhooks, Reporting | Shipment delivered with proof recipient and delivered time. |
| `ProofOfDeliveryRecorded` | Published | Platform webhooks, Reporting | Proof of delivery created or updated with recipient, received time, and references. |
| `DeliveryConfirmed` | Published | Inventory, Reporting | Confirmed or delivered delivery with posting and invoice. |
| `DeliveryCancelled` | Published | Inventory, Reporting | Cancelled delivery with released reservations. |
| `CustomerInvoiceRequested` | Published | Reporting | Posted invoice result. |
| `SalesReturnCreated` | Published | Platform webhooks, Reporting | New draft return. |
| `SalesReturnAuthorized` | Published | Inventory, Quality, Accounting, Reporting | Authorized return with status, disposition, and credit. |
| `SalesReturnCancelled` | Published | Reporting | Cancelled draft or pre-posting return with reason. |
