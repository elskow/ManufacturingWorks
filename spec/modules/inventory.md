# Inventory

## Scope

Inventory is the single authority for stock quantity, status, reservations, valuation, lot and serial records, and genealogy. It posts every physical movement as an immutable ledger entry and maintains balance and valuation projections.

Inventory owns availability, reservation expiry, status transitions, valuation, landed cost, consignment ownership, transfers, adjustments, cycle counts, pick tasks, putaway, settings, and events.

Master Data supplies items, warehouses, locations, units, and legal entities. Platform supplies tenancy, authorization, scope, numbering, approvals, audit, and attachments. Quality decides inspection and disposition; Accounting owns the ledger.

Inventory exposes the `Inventory` OpenAPI tag with 40 operations and consumes no integration events; other modules use only its contracts.

## Domain model

### Aggregates

- **Stock key.** Tenant, legal entity, item, warehouse, storage location, lot, serial, status, ownership, owner party. Location is mandatory with warehouse default; consignment names an owner.
- **Ledger and projections.** `StockLedgerEntry` is immutable with posting ID, stock key, quantity, unit cost, value, currency, source, actor, event ID, UTC time, reversal reference. `StockBalance` projects quantity, reserved, value, average cost, version per stock key. `StockValuation` holds same per tenant, entity, item, ownership, owner.
- **`StockPosting` and `PostingKey`.** Header records kind, document, source, total, currency, actor, time, accounting type, status, journal, and optional variance amount, variance event type, variance accounting status, variance journal, and variance code. Key binds tenant, kind, idempotency key to posting.
- **`StandardCost`.** Unique tenant, legal entity, item standard unit cost with version, updating user, created and updated UTC time.
- **`Reservation`.** Records stock key, quantity, released, consumed, unit, demand, expiry, release reason, actor, version, and release or consumption history.
- **`Lot`, `SerialNumber`, `LotGenealogy`.** Unique codes per tenant and item; lot has expiry, serial optional lot. Genealogy links input lot, output lot, production order, source, quantity, unit.
- **`StockTransfer`, `StockAdjustment`, `CycleCount`.** Documents carry number, status, entity, locations, version, approval. Lines carry stock key, item, lot, serial, ownership, owner party, quantity, deltas, posting or adjustment IDs. Transfers carry source and destination ownership; adjustments, counts, reservations, and dispositions carry the ownership they affect.
- **`InventoryCostLayer`, `InventoryCostLayerAllocation`.** Cost layers record legal entity, item, warehouse, location, lot, serial, stock status, ownership, owner party, source ledger entry and line, original and remaining quantity and value, unit cost, received and created UTC time, and version. Allocations record layer, issue ledger entry and line, quantity, unit cost, value, and created UTC time. Source `(tenant, source ledger entry, source line)` is unique when supplied; allocations reference their layer and issue entry.
- **`StockDisposition`, `PickTask`, `InventorySetting`.** Disposition records reference, quality IDs, stock key, quantity, statuses. Pick task records warehouse, item, quantity, status, lines, picked. Setting records transit timeout, reservation expiry, valuation method (`moving_average` default, `fifo`, or `standard_cost`), version, updated time.

### States

`available`, `quality_hold`, `blocked`, `in_transit`, `scrap` are stock statuses; reservations are never a status. Permitted transitions:

| Status | Permitted next statuses |
|---|---|
| `available` | `quality_hold`, `blocked`, `scrap` |
| `quality_hold` | `available`, `blocked`, `scrap` |
| `blocked` | `available`, `quality_hold`, `scrap` |
| `in_transit` | `available` |
| `scrap` | None; terminal |

Transitions record actor, UTC time, reference, source document; Inventory alone applies them.

Reservation stays `active` until full release sets `released` or full consumption sets `consumed`; partial stays `active`. Transfer moves `in_transit` to `received`. Adjustment and cycle count use `pending_approval`, `posted`, `rejected`; pick task uses `open`, `completed`, `cancelled`; final states are terminal.

### Invariants

- Ledger is append-only; database trigger rejects UPDATE and DELETE on `stock_ledger_entries`.
- Corrections are new entries referencing the original and targeting the same stock key.
- Every entry carries source, actor, UTC timestamp, event ID; no stored quantity is negative.
- Standard cost revaluation writes zero-quantity ledger entries carrying the value adjustment for each affected stock key; ordinary movements carry non-zero quantity.
- Balance and valuation projections match ledger sums; mismatch is `INVENTORY_LEDGER_PROJECTION_MISMATCH`.
- Balance is unique per full stock key including ownership and owner party (owned uses null owner); valuation per tenant, entity, item, ownership, owner; lot and serial codes per tenant and item.
- Cost layers never hold negative or above-original remaining quantity or value; layer version is a concurrency token. Remaining layer quantity and value reconcile to the legal entity's valuation per item, ownership, and owner.
- A lot does not appear in two warehouses inside one ledger entry set.
- Quantities round to 6 decimals; values and unit costs to 4 decimals away from zero; postings use base unit.

## Workflows

### Post a goods receipt

1. Operator selects approved purchase order and delivery lines in Procurement.
2. Operator records accepted quantity, rejected quantity, tracking, location, ownership, landed cost.
3. Inventory validates entity, item, warehouse, location, tracking, expiry, quality gate.
4. Inventory posts entries, balances, valuation, posting, event in one transaction.

### Issue materials to production or sales demand

1. Caller selects requirement lines, source location, quantity, optional open reservation.
2. Inventory validates tracking, reservation, on-hand, available, valuation quantities.
3. Inventory consumes reservation and posts issue at current valuation.

### Transfer stock between warehouses

1. Operator selects item, tracking, source and destination locations, ownership and owner party, quantity.
2. Inventory validates and posts the issue leg into source-ownership `in_transit` at current unit cost.
3. Destination confirms arrival with `If-Match` and `Idempotency-Key`.
4. Inventory validates destination lot expiry and posts the receipt leg at the same stored unit cost and value to destination ownership `available`.

### Post a stock adjustment with approval

1. Supervisor selects stock key, status, delta, reason, evidence, reversal source.
2. Inventory computes value delta against 1 percent of on-hand value.
3. Below threshold posts; above opens Platform approval and stores `pending_approval`.
4. Approver with `inventory.adjust.approve` posts with `If-Match` and `Idempotency-Key`.

### Import opening stock

1. Administrator previews `inventory.opening_stock` through the Platform bulk-import framework.
2. Handler resolves active entity scope, warehouse and storage location, active stock-managed item and company settings, base-unit quantity, tracking, unit cost, and opening status; preview reports per-row issues without writing stock.
3. Commit posts one owned `OPENING_STOCK` adjustment per row with the supplied unit cost and status, bypasses adjustment approval, records a pending accounting stock posting, audits the posted adjustment, and returns the number of rows.

### Reserve stock for a demand

1. Processor searches eligible demands through `GET /reservation-demands`.
2. Processor submits demand, stock key, quantity, `Idempotency-Key`.
3. Inventory validates demand, entity, tracking, location, locks available balance.
4. Inventory rejects a shortfall and records reservation with legal-entity expiry.

### Release a reservation

1. Processor selects reservation and optional release quantity.
2. Inventory validates open quantity, reduces reserved, records reason and actor.

### Receive production output

1. Operator reports output, lot, destination, allocated unit cost.
2. Inventory validates tracking, quality gate, genealogy consumptions.
3. Inventory posts at the explicit allocated unit cost through normal valuation and writes genealogy.

### Return issued production material

1. Operator returns unused issued material with quantity, unit, lot or serial, and destination.
2. Inventory validates stock-managed item, tracking, location, expiry, and valuation.
3. Inventory posts a receipt with production-output accounting treatment and no inspection gate or genealogy.

### Receive a sales return

1. Clerk selects authorized sales return lines in Sales.
2. Inventory resolves lots and applies quality gate, tracking, expiry checks.
3. Inventory posts in `quality_hold` or `available`, writes delivery genealogy.

### Apply a quality disposition

1. Manager selects owned held or blocked stock, quantity, target, quality reference.
2. Inventory verifies reference, transition, lot expiry, moves owned balances, writes paired entries.
3. Scrap reduces valuation, commits pending `inventory.scrap`, calls Accounting after commit.

### Record a cycle count

1. Operator creates count for warehouse and location with counted quantities.
2. Inventory validates items, tracking, duplicate keys, ledger reconciliation.
3. Inventory computes projected, counted, difference, value delta.
4. Within threshold posts adjustments and closes `posted`; above opens approval, stores `pending_approval`.
5. Approver with `inventory.adjust.approve` posts once and closes `posted`.

### Pick and put away stock

1. Operator requests putaway suggestions and creates pick task for item and quantity.
2. Inventory allocates unexpired owned available stock by location priority then lot expiry.
3. Operator records picks; Inventory rejects expired lots and posts one goods issue and completes task.

### Query lot genealogy

1. Engineer selects lot, direction, optional legal entity.
2. Inventory resolves entity, traverses links, counts `boundaryRows`, returns graph.

## Rules

### Stock keys, master data, and ownership

- An omitted location resolves to the active warehouse default.
- Warehouse outside the legal entity fails with `INVENTORY_WAREHOUSE_ENTITY_MISMATCH`.
- Location outside the named warehouse fails with `INVENTORY_LOCATION_WAREHOUSE_MISMATCH`.
- Missing or inactive location, warehouse, or active default fails with `INVENTORY_LOCATION_INVALID`.
- Inactive legal entity fails with `INVENTORY_LEGAL_ENTITY_INACTIVE`; inactive item fails with `INVENTORY_ITEM_INACTIVE`.
- Item not stock-managed in the legal entity fails with `INVENTORY_ITEM_NOT_STOCK_MANAGED`.
- Ownership is `owned` or `consignment`. Owned stock stores a null owner party; consignment requires a non-empty owner party that is an active supplier business partner, else `INVENTORY_OWNERSHIP_INVALID` (422).
- Consignment stock has a separate balance, ledger key, and valuation per owner and legal entity, and does not post owned-inventory journal amounts.
- Stock queries, availability, balances, reservations, transfers, adjustments, cycle counts, and dispositions resolve and persist the requested ownership key; quantities convert to item base unit and round with shared quantity/money helpers.
- Availability and balance queries require `inventory.stock.read` at the legal entity, default to `owned` when ownership is omitted, require `ownerPartyId` for `consignment`, and filter warehouse, location, status, lot, and serial.
- Conversion to item base unit failure returns `INVENTORY_UOM_MISMATCH`.

### Availability and quantity rules

- Inventory computes available quantity server-side and ignores any client value.
- Available is `available` status quantity minus reserved quantity, floored at 0.
- Availability filters by resolved ownership (default owned) and excludes `in_transit` and `scrap` from on-hand.
- Availability excludes expired lots and lots without a valid expiry for expiry-controlled items from `available`, `reserved`, and `qualityHeld` quantities while keeping `onHand`, `blocked`, and `inTransit` visible.
- Availability groups by item, warehouse, location, lot, serial; reports `onHand`, `reserved`, `qualityHeld`, `blocked`, `inTransit`, `available`, and batch-loaded `lotExpiresAt` on contract rows.
- Missing `legalEntityId` or `storageLocationId` on availability fails with `INVENTORY_STOCK_KEY_INCOMPLETE`.
- An issue without reservation requires `quantity - reserved >= issue quantity`, else `INVENTORY_INSUFFICIENT_AVAILABLE`.
- No setting disables negative-stock or over-allocation checks; non-positive quantity fails with `INVENTORY_QUANTITY_INVALID`.

### Postings, ledger, and idempotency

- A posting writes ledger entries, balances, valuation, stock posting, posting key, outbox event in one transaction.
- Outbox event carries event ID, legal entity, source reference, UTC time.
- Rollback leaves zero ledger entries, balance changes, outbox events.
- A posting creates missing balances in-transaction and never without ledger movement.
- A line requires positive quantity; optional rejected quantity is zero to quantity, else `INVENTORY_QUANTITY_INVALID`. Ownership resolves on every line; ledger entries and outbox payloads carry ownership and owner party.
- Accepted is quantity minus rejected; zero accepted writes no ledger or balance change.
- Empty line list fails with `INVENTORY_POSTING_EMPTY`.
- Posting requires complete source reference.
- Repeated idempotency key with the same request fingerprint returns the original result with 0 new entries; a deterministic SHA-256 fingerprint of the request payload is stored on the posting key.
- A key bound to another document or replayed with a changed payload fails with `INVENTORY_IDEMPOTENCY_KEY_REUSED` (409); a key without posting fails with `INVENTORY_POSTING_REPLAY_FAILED`.
- An issue validates on-hand, available, valuation quantities; shortage fails with `INVENTORY_INSUFFICIENT_ON_HAND`.
- An issue posts a negative entry at current legal-entity unit cost; a receipt posts positive after the quality gate.
- Result lines report accepted and rejected quantities, status, location, identifiers, reservation, reference.
- Ledger query requires `legalEntityId`, validates `stockStatus`, filters item, warehouse, location, status, time, newest first, and exposes entry ownership and owner party.
- `GET /api/v1/inventory-cost-layers` requires `legalEntityId` and `inventory.stock.read` at the entity; filters item, warehouse, location, lot, serial, stock status, ownership/owner party, and `remainingOnly`; pages oldest-first by received time then ID with cursor metadata; returns item code/name/base UOM, location, lot/serial codes, status, ownership, source entry and line, original and remaining quantity/value, unit cost, received/created time, `ageDays`, and version.
- Balance query requires `legalEntityId` and `inventory.stock.read`, filters ownership (default owned; consignment requires `ownerPartyId`), item, warehouse, location, status, lot, and serial, and reports lot expiry and scrap at zero cost and value with rounded quantities and values.
- Lot lists filter item, code prefix, `expired`, `expiresBefore`, and `expiresAfter`; serial lists filter item and code prefix; both page by ID.
- `expired=true` selects lots with an expiry before now; `expired=false` selects lots with no expiry or an expiry at or after now.

### Valuation, landed cost, and accounting

- Valuation is per legal entity, item, ownership, owner party; postings lock valuation and balance rows by the full ownership stock key.
- Legal-entity valuation method is `moving_average` (default), `fifo`, or `standard_cost`, stored on `InventorySetting`, returned by settings endpoints and `IInventorySettingsReader`, and audited on update.
- Changing valuation method is rejected with `INVENTORY_VALUATION_METHOD_LOCKED` while any balance has non-zero quantity, any valuation has non-zero quantity or value, or any cost layer has remaining quantity; the rejection names field `valuationMethod`.
- Every stock posting recalculates valuation and stores unit cost and value on the movement and ledger entry.
- Receipt value is rounded quantity times receipt unit cost plus landed cost; omitted cost uses current unit cost. Landed cost scales by accepted over line quantity before addition to receipt value.
- Under moving average, average equals prior plus receipt value over prior plus receipt quantity, rounded 4 decimals; zero prior uses receipt; issue value is quantity times current unit cost rounded 4 decimals; an issue taking quantity to zero consumes remaining valuation value and resets average cost to zero.
- Under standard cost, every valued receipt, production output, sales return, production return, transfer receipt, and positive adjustment records the item standard unit cost; every valued issue, production issue, sales issue, purchase return issue, transfer issue, negative adjustment, and scrap disposition issues at the item standard unit cost; an issue taking valuation quantity to zero consumes remaining valuation value and resets average cost to zero.
- Under standard cost, postings and adjustments requiring a valued item resolve its standard cost card and fail `INVENTORY_STANDARD_COST_MISSING` when absent; standard costs are non-negative, round to 4 decimals, and are expressed in the legal entity base currency.
- Under standard cost, an owned procurement goods receipt compares actual receipt value (quantity times provided unit cost, or the standard cost when omitted, plus landed cost) with the standard receipt value; the difference stores as posting variance and posts `inventory.purchase_price_variance_loss` when actual exceeds standard or `inventory.purchase_price_variance_gain` when actual is below standard using account `5400` against `gr_ir`. The primary goods receipt posts Inventory at standard; variance failure leaves the posting failed.
- Under standard cost, purchase returns pass the Inventory movement value to Accounting; the purchase return journal credits Inventory at that movement value and posts the difference from the supplier credit to account `5400` as a purchase-price variance loss or gain.
- Changing a standard cost while the legal entity uses standard cost revalues every valued balance and valuation for the item to the new standard, writes zero-quantity ledger adjustment entries per affected stock key, and creates a `standard_cost_revaluation` stock posting; an increase posts `inventory.standard_cost_revaluation_gain` and a decrease posts `inventory.standard_cost_revaluation_loss` against Inventory for the owned delta. Accounting failure leaves the posting failed and the standard cost view `revaluationPending`; revaluation postings retry through the normal accounting retry path. Consignment-only revaluation writes ledger entries and a not-required posting without an Accounting event.
- Under FIFO, every receipt, production output, sales return, production return, positive adjustment, and transfer receipt creates a cost layer at the exact receipt value and unit cost for its full stock key and ownership; stock status `in_transit` and `scrap` carry no valued layers.
- Under FIFO, every issue, production issue, sales issue, purchase return issue, transfer issue, negative adjustment, and scrap disposition consumes the oldest remaining layers of the exact stock key by `receivedAt`, then `createdAt`, then layer ID, using decimal allocations; partial consumption updates remaining quantity and value, full consumption leaves zero with no negative quantity or value.
- FIFO issue ledger entries carry the allocated total value and weighted unit cost rounded 4 decimals; allocation rows preserve each layer, quantity, value, and unit cost. Valuation value moves by the exact allocated total and valuation average is weighted remaining value over quantity.
- FIFO landed cost is included in the receipt layer's original value and remaining value; purchase landed costs capitalize into the receipt layer.
- FIFO transfers between warehouses or locations carry the exact issue value and unit cost through `in_transit` and create the destination layer at that same value and unit cost on receipt.
- FIFO status dispositions consume source layers and move the same allocated quantities, values, and receipt age to target-status layers preserving cost; source `in_transit` to `available` creates a destination layer at carried cost; scrap writes off the consumed layer value to valuation and scrap accounting.
- FIFO adjustments create layers for positive valued adjustments at explicit or current cost and consume layers for negative valued adjustments. Reversal of a FIFO receipt consumes the original source layer allocation and rejects when the source layer no longer covers the reversal; reversal of a FIFO issue restores its recorded layer allocations; a legacy moving-average issue reversal with no recorded allocations creates a layer at the original value.
- FIFO manufacturing material issues consume layers through the central posting pipeline; production outputs and production returns create layers at the explicit allocated unit cost supplied by Manufacturing, including co-product WIP allocations. Production report reversals post ordinary goods issue and production return movements against the current cost layers and do not recompute WIP allocations.
- Views show legal-entity unit cost; scrap target shows zero cost and value. Average cost displayed for FIFO is weighted remaining value over remaining valuation quantity.
- Adjustment on `in_transit` or `scrap` does not change valuation.
- Non-scrap disposition transfers value at source cost, full value when moving whole row.
- Disposition from `in_transit` to `available` adds value through moving average or FIFO carried cost.
- Scrap disposition debits source quantity and valuation by issued cost, credits scrap at zero.
- Valuation quantity or value change emits `InventoryValuationChanged`.
- Stock commits before Inventory calls Accounting for the journal entry.
- Accounting uses stable keys, event types, document types, amount codes, Inventory amounts.
- Accounting rejection or unavailability leaves stock committed and returns `INVENTORY_ACCOUNTING_PENDING`.
- `AccountingRetryService` retries pending and failed postings with same key every 2 minutes in batches of 50.
- `GET /stock-postings` requires `legalEntityId` and `inventory.stock.read` at the entity, filters `sourceModule`, `sourceType`, `sourceId`, `accountingStatus`, and `documentNumber`, returns posted-newest cursor pages, and reports accounting status, code, journal reference, variance value, variance event type, variance accounting status, variance journal reference, and variance code for each posting.
- `GET /api/v1/inventory-standard-costs` requires `legalEntityId` and `inventory.stock.read` at the entity, optionally filters `itemId`, pages by item ID with cursor metadata, and returns item code, name, base UOM, unit cost in entity currency, version, updated time, and `revaluationPending` when a standard cost revaluation posting for the item is pending or failed.
- `PUT /api/v1/inventory-standard-costs/{itemId}` requires `legalEntityId`, `inventory.adjust.manage` at the entity, active entity, stock-managed item, and a non-negative `unitCost` amount in entity base currency; existing rows require `If-Match`, new rows create version 1, successful responses return `ETag`, and updates audit the previous and new cost, version, revaluation delta, and posting.
- `GET /stock-postings/{postingId}` returns one tenant-scoped posting when the caller can read its legal entity.
- `POST /stock-postings/{postingId}/retry` requires `Idempotency-Key` and `inventory.stock.post`; it retries only `pending` or `failed` postings with the stored accounting key, returns the current status for posted or not-required postings, and rejects with the accounting error when retry fails.
- Document views and the inventory postings page surface pending and failed accounting status; document-number lookups report the most severe unresolved posting for that document.
- Purchase return issue is `not_required` for Accounting.
- Accounting event types are `inventory.goods_receipt`, `inventory.goods_receipt_reversal`, `inventory.goods_issue`, `inventory.production_output`, `inventory.production_issue`, `inventory.sales_return_receipt`, `inventory.adjustment_gain`, `inventory.adjustment_loss`, `inventory.scrap`, `inventory.purchase_price_variance_loss`, `inventory.purchase_price_variance_gain`, `inventory.standard_cost_revaluation_loss`, and `inventory.standard_cost_revaluation_gain`.

### Receipts, issues, returns, and production output

- Goods receipt, sales return, production output call `RequiresInspection(itemId, sourceType, legalEntityId)` before status.
- `PostGoodsReceiptReversal` posts reversal stock movements under kind `goods_receipt_reversal` as a goods issue with no inspection gate, emits `GoodsReceiptReversed`, and uses `inventory.goods_receipt_reversal` accounting.
- Gate true posts `quality_hold`; false posts `available`.
- Gate timeout or failure returns `INVENTORY_QUALITY_GATE_UNAVAILABLE` and writes 0 entries.
- After committing held stock, Inventory calls `OpenInspection` for positive entries and returns `dispositionReference`.
- Cited reservation must match tenant, entity, stock key, status, and be unreleased, unexpired, open, else `INVENTORY_RESERVATION_NOT_OPEN`.
- Issue above reservation open quantity fails with `INVENTORY_RESERVATION_EXCEEDS_OPEN`.
- Valid citation consumes reservation in posting transaction, reduces reserved, records history, emits `ReservationConsumed`.
- Production output requires lot for lot-tracked item and quantity 1.000000 for serial-tracked item.
- Production output lines carry the explicit unit cost allocated by Manufacturing; Inventory values each receipt line at that unit cost through the legal entity's valuation method (moving-average receipt, FIFO cost layer, or the item standard cost) and posts `inventory.production_output` accounting. Receipts without an explicit unit cost fall back to current valuation cost, or standard cost under standard cost valuation.
- Production report reversal issues output stock at the recorded output unit cost and does not recompute Manufacturing WIP allocations; under FIFO the reversal consumes existing output layers in FIFO order, and under standard cost it records the item standard cost.
- Production return receipts use the recorded unit cost, the legal entity's receipt valuation (moving-average receipt, FIFO layer, or item standard cost), and `inventory.production_output` accounting event; they skip inspection gates and genealogy checks and publish `ProductionReturnReceived`.
- `IQualitySourceEventReader` lists positive `quality_hold` ledger entries and maps goods receipt to Procurement `goods_receipt`, production output to Manufacturing `production_order`, and sales return to Sales `sales_return`.
- If output lot exists, every input lot with negative ledger entry for order must appear in `LotConsumptions`, else `INVENTORY_GENEALOGY_CONSUMPTIONS_REQUIRED`.
- Issued input lots come from ledger, not caller.
- Production output writes one `LotGenealogy` row per consumed lot, production order ID for Manufacturing `production_order`.
- Sales return applies gate and expiry, writes delivery-lot genealogy when supplied.

### Lot and serial tracking

- Master Data tracking policy decides `LotTracked`, `SerialTracked`, `ExpiryRequired` at posting; the item snapshot also supplies optional `ShelfLifeDays` for receipt and production output default lot expiry.
- Lot-tracked without lot fails with `INVENTORY_LOT_REQUIRED`; serial-tracked without serial fails with `INVENTORY_SERIAL_REQUIRED`.
- Serial line quantity other than 1.000000 base unit fails with `INVENTORY_SERIAL_QUANTITY_INVALID`.
- Lot or serial code is 1 to 64 characters after trim, else `PLATFORM_SETTING_VALUE_INVALID`.
- Lot code on non-lot-tracked item fails with `INVENTORY_LOT_NOT_APPLICABLE`; serial code on non-serial-tracked item fails with `INVENTORY_SERIAL_NOT_APPLICABLE`.
- Both identifier and code for same lot or serial fails with `INVENTORY_TRACKING_INVALID`.
- Identifier and code resolving differently fail with `INVENTORY_LOT_MISMATCH` or `INVENTORY_SERIAL_MISMATCH`.
- Missing lot or serial fails with `INVENTORY_LOT_NOT_FOUND` or `INVENTORY_SERIAL_NOT_FOUND`.
- Lot or serial for another item fails with `INVENTORY_LOT_ITEM_MISMATCH` or `INVENTORY_SERIAL_ITEM_MISMATCH`.
- Ledger and balance rows carry lot or serial identifier and code.
- Serial assigned to another lot fails with `INVENTORY_SERIAL_LOT_MISMATCH`.
- Receipts create missing lot or serial by code, reuse later, fill absent expiry or lot.
- Goods receipt and production output lot creation derive a missing `ExpiresAt` from the item snapshot's `shelfLifeDays` when present: the business date of the receipt (`ReceivedAt`) or production report (`ReportedAt`) in the legal entity timezone plus `shelfLifeDays`, taken as 23:59:59 on that expiry day in the legal entity timezone and converted to UTC. An explicit line `LotExpiresAt` always wins; a lot that already carries an expiry keeps it.
- The owning Procurement and Manufacturing callers pass the derived expiry through `StockMovementLine.LotExpiresAt` alongside the lot code; Inventory persists it on the lot and applies it before the existing expiry checks. A derived expiry is never earlier than the receipt/report date.
- An expiry-controlled item (`ExpiryRequired`) still requires an explicit or derived expiry; a lot with no expiry or a past expiry fails with `INVENTORY_LOT_EXPIRED` as before. Derived default expiry does not bypass expiry validation for any other posting.
- Non-receipt postings, adjustments, transfers, reservations, cycle counts resolve existing records only.
- Expiry-controlled item requires lot expiry at or after current time, else `INVENTORY_LOT_EXPIRED`.
- Expiry applies to postings, reservations, adjustments, transfers, transfer receipts, cycle counts, picking, and dispositions to `available`; expired lots remain eligible for `blocked` and `scrap` dispositions.

### Quality transitions and dispositions

- Unknown status fails with `INVENTORY_STOCK_STATUS_INVALID`; disallowed transition fails with `INVENTORY_STATUS_TRANSITION_INVALID`.
- Public disposition has no source override; server derives source from balances matching the resolved ownership key.
- Public target is `available`, `quality_hold`, `blocked`, `scrap`; endpoint takes one line, `ApplyDisposition` multiple.
- Disposition applies to one balance row matching the resolved ownership key permitting transition and covering quantity; shortage fails with `INVENTORY_INSUFFICIENT_ON_HAND`.
- `quality_hold` clears only through `ApplyDisposition` or `POST /stock-dispositions`, sharing the status applier.
- `ApplyDisposition` requires inspection or nonconformance ID; public endpoint requires 1 to 64 character reference, else `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`.
- GUID reference without quality IDs is tried as inspection then nonconformance.
- Blocked stock may move to `quality_hold` for rework or re-inspection; a supplied quality reference is verified.
- Moving `blocked` stock to `available` requires a verified Quality inspection or nonconformance reference; a free-text reference alone fails with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`.
- Moving stock to `available` fails with `INVENTORY_LOT_EXPIRED` when the affected lot is expired for an expiry-controlled item; `blocked` and `scrap` targets remain allowed.
- Inventory verifies each line through `IQualityReferenceReader.VerifyDisposition` for tenant, entity, item, lot, quantity, target, and status.
- Verification passes `null` as the current status for target `available`, `available` for target `quality_hold`, and `quality_hold` otherwise; a passed inspection accepts `null`, `quality_hold`, or `blocked` so reworked blocked stock can be released.
- Invalid, mismatched, closed, pending, exhausted references fail with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED` before stock changes.
- Inspection reference is `passed` with enough unreleased quantity, or released quantity for reversal to `quality_hold`.
- Nonconformance reference is `open` with remaining quantity at least request, not targeting `quality_hold` or starting `available`.
- Without a verified quality reference, `quality_hold` rows and `blocked` rows moving to `available` are not selectable; when no eligible row remains, the disposition fails with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`.
- Disposition writes paired entries and records prior, new status, reference, source document.
- Scrap writes stock posting `AccountingEventType = inventory.scrap`, `AccountingStatus = pending`, key `inventory:scrap:{dispositionId}`.
- Scrap Accounting failure after commit leaves stock committed and returns `INVENTORY_ACCOUNTING_PENDING`.

### Adjustments, reversals, and approval

- Adjustment create requires `inventory.adjust.manage` at warehouse and active entity.
- Non-zero quantity delta required, else `INVENTORY_ADJUSTMENT_EMPTY`.
- Requires known status, valid tracking, location, stock-managed item, reason 1 to 48 characters.
- Unknown tenant attachment fails with `INVENTORY_EVIDENCE_ATTACHMENT_UNKNOWN`.
- Approval required when absolute value delta exceeds 1 percent of stock key on-hand value; equal threshold posts directly.
- Above threshold opens Platform approval `stock_adjustment`, stores `pending_approval` with `approvalInstanceId`, writes 0 stock entries.
- Below threshold posts `posted` with version 1, one entry, updated projections, `StockAdjusted`.
- Adjustment create accepts ownership/owner party, resolves an active supplier owner for consignment, and stores ownership on line, ledger entry, posting, and `StockAdjusted` outbox. Pending post uses `POST /stock-adjustments/{stockAdjustmentId}/post` with `If-Match`, `Idempotency-Key`, `inventory.adjust.approve` at entity.
- Pending approval records caller decision; still pending returns unchanged adjustment.
- Rejected approval marks `rejected`; missing, unapproved, or non-`pending_approval` fails with `INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED`.
- Deciding user equal to requestor or creator fails with `WORKFLOW_SELF_APPROVAL_FORBIDDEN`.
- Successful post locks, verifies version, posts once, increments version, emits `StockAdjusted`, calls Accounting.
- Repeated key or posted adjustment returns existing with 0 new entries after Accounting retry.
- Stale `If-Match` fails with `PLATFORM_CONCURRENCY_CONFLICT`; missing fails with `PLATFORM_PRECONDITION_REQUIRED`.
- Negative adjustment requires balance quantity and, when valuation-affecting, valuation quantity, else `INVENTORY_INSUFFICIENT_ON_HAND`.
- Positive adjustment adds value at current unit cost and recalculates average unless `in_transit` or `scrap`.
- `reversalOf` must reference tenant and entity entry on same stock key, else `INVENTORY_REVERSAL_SOURCE_REQUIRED`.
- Reversal quantity must exactly negate original, else `INVENTORY_REVERSAL_QUANTITY_MISMATCH`.
- Existing posted or non-rejected pending reversal fails with `INVENTORY_REVERSAL_ALREADY_POSTED`.
- Reversal carries exact negated original value and unit cost.
- Adjustment view exposes `version`; UI shows status separately from stock status, shows Post only to `inventory.adjust.approve` holders.

### Bulk import opening stock

- `inventory.opening_stock` requires `inventory.adjust.manage` and warehouse scope for the entity; columns `legalEntityId,warehouseCode,storageLocationCode,itemCode,quantity,uom,unitCost,lotCode,lotExpiryDate,serialCode,stockStatus`; required `legalEntityId,warehouseCode,itemCode,quantity,unitCost`.
- Rows require an active legal entity, active warehouse resolved by code within the entity, and an active storage location in that warehouse; an omitted location resolves to the warehouse default. Warehouse scope failure rejects `PLATFORM_SCOPE_FORBIDDEN`; missing or invalid warehouse or location rejects `INVENTORY_LOCATION_INVALID`.
- Items must exist, be active, have active stock-managed company settings for the entity, and convert the positive quantity to the item base unit; failures reject `PLATFORM_RESOURCE_NOT_FOUND`, `INVENTORY_ITEM_INACTIVE`, `INVENTORY_ITEM_NOT_STOCK_MANAGED`, or `INVENTORY_UOM_MISMATCH`.
- `unitCost` is a non-negative decimal rounded to four decimals; `quantity` rounds to six. `stockStatus` defaults to `available` and accepts only `available`, `quality_hold`, or `blocked`.
- Tracking follows item policy: lot-tracked items require `lotCode`, non-lot items reject it, serial-tracked items require `serialCode` and base quantity `1`, non-serial items reject it, and `lotExpiryDate` requires `lotCode`; an expiry-controlled item requires a future expiry date. Serials already existing for the item or repeated within the file reject `INVENTORY_SERIAL_DUPLICATE`; other tracking failures use the standard Inventory tracking codes.
- Commit resolves or creates lot and serial records inside the adjustment transaction, writes one owned positive adjustment line with reason `OPENING_STOCK` and the explicit unit cost, sets the requested stock status, bypasses threshold approval, allocates `stock_adjustment` numbers, commits stock, appends `posted` adjustment audits, and attempts synchronous owned accounting posting per adjustment. Accounting success marks the stock posting `posted`; rejection leaves `failed` visible for retry without rolling back stock or failing the import, and the background sweeper retries pending or failed postings. The handler returns the number of imported rows.

### Cycle counts

- Cycle count create accepts ownership/owner party per line and requires `inventory.adjust.manage` at warehouse and active entity.
- Requires at least one line else `INVENTORY_POSTING_EMPTY`; counted quantity is zero or more.
- Validates stock-managed item, known status, tracking, warehouse, location.
- Duplicate stock keys fail with `INVENTORY_CYCLE_COUNT_DUPLICATE_KEY`.
- Allocates number from `cycle_count` series (`CC`); stores projected, counted, difference.
- Before adjustment, balance quantity and value must equal ledger sum per stock key, else `INVENTORY_LEDGER_PROJECTION_MISMATCH`.
- Changed projected quantity fails with `INVENTORY_LEDGER_PROJECTION_MISMATCH`.
- If a non-zero line value delta exceeds 1 percent of stock key on-hand value, open Platform approval for `cycle_count`.
- Above threshold stores `pending_approval` with `approvalInstanceId`, writes 0 stock entries; approval amount sums absolute value deltas.
- Below threshold posts one adjustment per non-zero stock key, links lines, sets `posted`; all-zero differences post 0 adjustments and set `posted`.
- Count post uses `POST /cycle-counts/{cycleCountId}/post` with `If-Match`, `Idempotency-Key`, `inventory.adjust.approve`.
- Rejection and approval errors mirror adjustments: `INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED`, `WORKFLOW_SELF_APPROVAL_FORBIDDEN`.
- Successful post verifies version, re-verifies ledger reconciliation, posts adjustments once, increments version, sets `posted`, `postedAt`.
- Repeated key or posted count returns existing with 0 new entries; key bound to another count fails with `INVENTORY_IDEMPOTENCY_KEY_REUSED`.
- Non-zero lines post through the adjustment path under the count's ownership and record `adjustmentId`.

### Stock transfers

- Create and receive require `inventory.transfer.manage` at both warehouses. Create accepts source and destination ownership/owner party; transfer issue and receipt preserve the same line unit cost and value across ownership keys.
- Requires active entity, stock-managed item, positive quantity, valid tracking, valid locations.
- Same warehouse and location fails with `INVENTORY_TRANSFER_INVALID`.
- Uses legal-entity transit timeout, default 7 days.
- Issue requires `source.Quantity - source.Reserved >= quantity`, else `INVENTORY_INSUFFICIENT_AVAILABLE`.
- Issue requires valuation quantity cover, else `INVENTORY_INSUFFICIENT_ON_HAND`.
- Issue removes quantity and value at current unit cost, creates `in_transit` at source warehouse.
- Issue writes two entries under one posting and event ID: source `available` decrease, source `in_transit` increase.
- Issue emits `StockTransferred` with `legType = issue`.
- Transfer stores `in_transit`, issue and ship times, planned arrival as issue plus timeout.
- Receipt requires `If-Match` current version and `Idempotency-Key`; non-`in_transit` fails with `INVENTORY_TRANSFER_ALREADY_RECEIVED`.
- Receipt rejects an expired destination lot for an expiry-controlled item with `INVENTORY_LOT_EXPIRED`.
- Receipt requires source `in_transit` cover, else `INVENTORY_INSUFFICIENT_ON_HAND`.
- Receipt adds stored line value and quantity to valuation through moving average or, under FIFO, creates a destination layer at the stored value and unit cost.
- Receipt writes two entries: source `in_transit` decrease, destination `available` increase.
- Receipt sets `received`, receipt time, version plus one, emits `StockTransferred` with `legType = receipt`.
- `overdue=true` returns only `in_transit` transfers whose issue time plus current entity timeout is before now.
- Overdue query writes no ledger entry, changes no status.
- Response includes reference, item, lot, serial, quantity, source and destination locations, times, movement IDs, version, stock status `available`.

### Picking and putaway

- Putaway suggestion requires `inventory.stock.read`, lists active locations, and takes quantity in item base unit.
- Excludes locations whose capacity is below occupancy plus incoming quantity.
- Ranks by preferred location, `putawayPriority`, occupancy, code.
- Occupancy sums non-scrap balances; negative quantity fails with `PLATFORM_SETTING_VALUE_INVALID`.
- Pick task create requires positive quantity.
- Unknown item fails with `PLATFORM_RESOURCE_NOT_FOUND`.
- Allocation uses owned `available` stock with `quantity - reserved > 0`, optional lot filter, excluding expired lots for expiry-controlled items.
- Allocation orders by location `pickPriority`, lot expiry with null last, location code, lot ID, serial ID.
- Allocation creates one line per balance row taking smaller of available and remaining.
- Allocation below request fails with `INVENTORY_INSUFFICIENT_AVAILABLE`.
- Creation stores `open`, version 1, no movement or reservation.
- Completion requires status `open`, else `INVENTORY_PICK_TASK_NOT_OPEN`.
- Omitted lines pick zero; picked below zero or above allocation fails with `PLATFORM_SETTING_VALUE_INVALID`.
- Serial lines pick 0 or 1 only, else `PLATFORM_SETTING_VALUE_INVALID`.
- No picked quantity above zero fails with `INVENTORY_POSTING_EMPTY`.
- Completion rejects expired lots for expiry-controlled items with `INVENTORY_LOT_EXPIRED`, posts one goods issue from picked locations with lot and serial, sets `completed`, stores posting ID and completion time.
- Completion uses stable posting key so retry cannot post twice.
- Cancellation requires status `open` and reason 1 to 512 characters.
- Non-open completion or cancel fails with `INVENTORY_PICK_TASK_NOT_OPEN`; cancel sets `cancelled`, no stock effect.
- Pick task list requires `legalEntityId` and filters `open`, `completed`, `cancelled`.

### Product genealogy

- Production output and sales return receipts write `LotGenealogy` rows from supplied consumptions.
- Row carries entity, source module, type, ID, quantity, unit, timestamp, production order ID for Manufacturing `production_order`.
- Consumption requires non-empty lot ID and positive quantity, else `INVENTORY_QUANTITY_INVALID`.
- Same-unit consumption scales by accepted over line quantity; another unit keeps its quantity.
- Query requires existing lot in tenant, else `PLATFORM_RESOURCE_NOT_FOUND`; direction `backward` or `forward`, else `PLATFORM_SETTING_VALUE_INVALID`.
- Missing `legalEntityId` resolves from unique balance, ledger, genealogy ownership; ambiguity fails with `PLATFORM_SETTING_VALUE_INVALID`.
- Traversal requires `inventory.stock.read` at resolved entity.
- Traversal follows tenant links from output lot for `backward`, input lot for `forward`, max depth 20.
- Stops and increments `boundaryRows` when link entity differs or next lot belongs only to another entity.
- Start lot owned only by another entity returns 0 edges and counts adjacent links.
- Lot without edges returns lot node with 0 quantity, not an error.
- Response has `asOf`, nodes, edges, `boundaryRows`; `deliveryId` only for Sales `delivery` source.
- Query writes 0 ledger entries.

### Reconciliation, settings, and jobs

- Reconciliation requires `legalEntityId`, `inventory.stock.read` at entity, optional `itemId`.
- Compares ledger quantity and value with balances per stock key and reports differences with `matches`.
- Valuation reconciliation excludes `in_transit` and `scrap` entries, compares with `stock_valuations` per item, ownership, owner.
- For FIFO legal entities, reconciliation compares aggregate remaining cost-layer quantity and value with valuation per item, ownership, and owner; for moving-average and standard-cost entities only active layers are compared so ordinary stock without layers is not flagged. Layer discrepancies count in `discrepancyCount`, emit `INVENTORY_COST_LAYER_MISMATCH` log entries from the daily sweep, and appear in reconciliation `layers`.
- Returns `balanced`, `discrepancyCount`, writes no ledger, balance, valuation, audit row.
- Daily job scans every tenant and legal entity, logs `INVENTORY_LEDGER_PROJECTION_MISMATCH` without mutation.
- Settings get requires `legalEntityId`, else `INVENTORY_STOCK_KEY_INCOMPLETE`; defaults 7 and 30 days, version 0.
- Settings get and update include `valuationMethod`.
- Settings put requires active entity, days 1 to 365, and valuation method `moving_average`, `fifo`, or `standard_cost`, else `PLATFORM_SETTING_VALUE_INVALID` or `INVENTORY_LEGAL_ENTITY_INACTIVE`; omitted method keeps the current method.
- Settings put rejects a valuation method change while stock on hand, valuation quantity/value, or remaining cost layers exist with `INVENTORY_VALUATION_METHOD_LOCKED`.
- Settings put creates version 1 or increments, sets UTC `updatedAt`, audits, maps conflict to `PLATFORM_CONCURRENCY_CONFLICT`.
- `IInventorySettingsReader.Get` returns the same settings with defaults, including valuation method.
- Reservation creation uses `ReservationExpiryDays`; transfer planned arrival and overdue use `TransitTimeoutDays`.
- Expiry job runs default every 5 minutes (`Inventory:ReservationExpiryMinutes`), releases up to 500 per tenant per sweep.
- Expiry job releases under the reservation ownership/owner party full key, returns availability, emits `ReservationReleased` with reason `expired`, actor `system:reservation-expiry-job`, key `expiry:{reservationId:N}:{version}`.
- Expired reservations are excluded from active queries and demand projections.

### Reservations, release, and consumption

- Creation resolves demand only through registered `IReserveDemandSource`.
- Eligible sales statuses: `confirmed`, `partially_reserved`, `reserved`, `partially_delivered`, `partially_invoiced`.
- Eligible production statuses: `released`, `in_progress`.
- Unknown, cross-entity, mismatched, non-reservable demand fails with `INVENTORY_DEMAND_INVALID`.
- Quantity above eligible available fails with `INVENTORY_INSUFFICIENT_AVAILABLE`; no shortfall split.
- Endpoint expiry is now plus `ReservationExpiryDays`; non-future contract expiry fails with `INVENTORY_RESERVATION_EXPIRED`.
- Creation requires positive quantity, valid tracking, location, active entity, stock-managed item, demand reference.
- Open quantity equals quantity minus released minus consumed.
- Repeated key returns 200 original before entity, item, demand, status checks.
- Creation resolves ownership/owner party (owned default; consignment requires an active supplier owner), handles storage location, allocates against the full-key `available` balance row, locks it, updates reserved and version, and emits ownership in `ReservationCreated`.
- Batch reservation returns per-request outcomes and retries one `INVENTORY_CONCURRENCY_CONFLICT`; persistent conflict fails with that code.
- Release requires `inventory.reservation.manage`, `If-Match` current version, idempotency key.
- Omitted release quantity uses remaining; provided quantity is converted from its UOM to item base unit; non-positive quantity fails with `INVENTORY_QUANTITY_INVALID` and above remaining fails with `INVENTORY_RESERVATION_EXCEEDS` (422).
- Release matches the reservation's ownership, owner party, warehouse, and storage location full stock key, reduces reserved, records history, sets `ReleasedAt` only on full release, reason, actor, audit, and emits `ReservationReleased` with ownership.
- No open quantity returns existing reservation with 0 new records.
- Consume requires `Idempotency-Key`, warehouse, location, positive quantity, optional unit, source.
- Consume posts goods issue in one transaction so on-hand, value, ledger, consumed, reserved change together.
- Consume records remaining open, emits `ReservationConsumed` with posting ID and demand.
- Repeated consume key returns original movement without double consumption.
- Views expose quantities, open, status, release reason and actor, demand, expiry, creation time, version.
- `GetActiveByDemand` returns unreleased, unexpired reservations with positive open quantity, ordered creation then ID.
- `GET /reservation-demands` requires `legalEntityId` and permission, aggregates sources, sorts number then module, reports reservability.
- Backorder handling derives remaining demand from active open quantities; Inventory stores no backorder document or status.
- `ILotContextReader` returns context from the current tenant and requested entity only, else null.

### Authorization and errors

- Every operation requires authentication and Platform scope check.
- Missing permission fails with `PLATFORM_PERMISSION_DENIED`; missing scope fails with `PLATFORM_SCOPE_FORBIDDEN`.
- Availability, balances, stock queries, adjustment and cycle count list, transfer list, disposition get, genealogy require `inventory.stock.read` at the legal entity; availability and balance ownership defaults to owned and consignment queries require `ownerPartyId`.
- Dispositions and pick task create, complete, cancel require `inventory.stock.post`.
- Reservations require `inventory.reservation.manage`; adjustments, cycle counts, settings require `inventory.adjust.manage`; posting requires `inventory.adjust.approve`; transfers require `inventory.transfer.manage`.
- Missing stock query identifiers fail with `INVENTORY_STOCK_KEY_INCOMPLETE`.
- Stock-affecting writes require `Idempotency-Key` of 1 to 200 characters; repeated stock posting keys with changed request payloads fail with `INVENTORY_IDEMPOTENCY_KEY_REUSED` (409).

## Contracts

Inventory consumes no integration events. It uses synchronous contracts and publishes events through the transactional outbox; Platform dispatches them.

| Contract or event | Direction | Counterpart | Meaning |
|---|---|---|---|
| `IReserveDemandSource` | Inbound | Sales, Manufacturing | Resolves reservable demand. |
| `IInspectionGate.RequiresInspection` | Inbound | Quality | Decides `quality_hold` or `available` from active inspection plans. |
| `IInspectionGate.OpenInspection` | Inbound | Quality | Opens inspection for committed held receipt. |
| `IQualityReferenceReader.VerifyDisposition` | Inbound | Quality | Verifies inspection or nonconformance reference. |
| `IItemCatalog` | Inbound | Master Data | Supplies tracking policy, base unit, stock-managed state, and optional shelf life days. |
| `IWarehouseDirectory` | Inbound | Master Data | Resolves warehouse, location, default, activity, capacity, priorities. |
| `ILegalEntityDirectory` | Inbound | Platform | Supplies active state, base currency, time zone. |
| `IScopeAuthorizer` | Inbound | Platform | Enforces permission and scope. |
| `IUomConverter` | Inbound | Master Data | Converts quantities to and from base unit. |
| `IDocumentNumbering` | Inbound | Platform | Allocates document numbers. |
| `IApprovalWorkflow` | Inbound | Platform | Opens, reads, decides approvals. |
| `IAuditTrail` | Inbound | Platform | Appends audit entries. |
| `IAttachmentDirectory` | Inbound | Platform | Verifies evidence attachments. |
| `IUserDirectory` | Inbound | Platform | Resolves actor email. |
| `IAccountingPosting.Post` | Inbound | Accounting | Posts stock, scrap, adjustment journals. |
| `IStockMovementPostings` | Outbound | Procurement, Sales, Manufacturing | Posts receipts, reversals, issues, `PostGoodsReceiptReversal`, `PostProductionIssue`, `PostProductionOutput`, and `PostProductionReturn`. |
| `IStockReservations` | Outbound | Sales, Manufacturing | `Reserve`, `ReserveMany`, `Release`, `GetActiveByDemand`. |
| `IStockAvailabilityReader` | Outbound | Sales, Manufacturing, Quality, Master Data | Central `Get` and `GetMany` availability including `LotExpiresAt`. |
| `IItemUnitCostReader` | Outbound | Manufacturing | Returns effective item unit costs (`standard_cost`, `moving_average`, or `fifo`) and cost source for a legal entity. |
| `IStockStatusApplier` | Outbound | Quality | Applies transition with verified reference. |
| `IQualitySourceEventReader` | Outbound | Quality | Lists quality-hold source events. |
| `ILotContextReader` | Outbound | Sales | Returns lot context or null. |
| `IInventorySettingsReader` | Outbound | Sales, Manufacturing | Returns timeout, expiry, valuation method, version. |
| `ITrackingDirectory` | Outbound | Procurement, Manufacturing | Resolves lot or serial by code. |
| `IItemStockMovementReader` | Outbound | Master Data | Reports ledger existence for item. |
| `IInventoryControlFactsReader` | Outbound | Accounting | Returns valuation excluding scrap; pending postings. |
| `IOpenScopeTransactionReader` | Outbound | Platform | Lists open transfers, adjustments, reservations, non-zero balances. |
| `GoodsReceiptPosted` | Outbound | Procurement, Accounting, Reporting | Receipt posting, document, lines, accounting status. |
| `GoodsReceiptReversed` | Outbound | Procurement, Accounting, Reporting | Reversal posting, document, lines, accounting status. |
| `GoodsIssuePosted` | Outbound | Sales, Manufacturing, Accounting, Reporting | Issue posting, document, lines, accounting status. |
|`ProductionOutputRecorded` | Outbound | Manufacturing, Quality, Accounting, Reporting | Output posting, document, lines with explicit allocated unit costs, accounting status. |
| `ProductionIssuePosted` | Outbound | Manufacturing, Accounting, Reporting | Issue posting, document, lines. |
| `ProductionReturnReceived` | Outbound | Manufacturing, Accounting, Reporting | Return receipt posting, document, lines, accounting status. |
| `SalesReturnReceived` | Outbound | Sales, Quality, Accounting | Return posting, status lines, accounting status. |
| `PurchaseReturnIssued` | Outbound | Procurement, Reporting | Return issue posting, document, lines. |
| `StockTransferred` | Outbound | Accounting, Reporting | Transfer leg, reference, `legType`, lines, value. |
| `StockAdjusted` | Outbound | Accounting, Reporting | Adjustment posting, approval, deltas, accounting status. |
| `StockStatusChanged` | Outbound | Quality, Sales, Manufacturing, Reporting | Disposition, prior and new status, lines. |
| `ReservationCreated` | Outbound | Sales, Manufacturing | Reservation, stock key, quantity, demand, expiry. |
| `ReservationReleased` | Outbound | Sales, Manufacturing | Released quantity, reason, actor. |
| `ReservationConsumed` | Outbound | Sales, Manufacturing, Reporting | Consumption, posting, demand, remaining open. |
| `InventoryValuationChanged` | Outbound | Accounting, Reporting | Valuation quantity, value, unit cost. |
