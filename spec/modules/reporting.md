# Reporting

## Scope

Reporting owns the `Reporting` OpenAPI tag and 29 read-only GET endpoints under `/api/v1/reports/...`. It covers inventory, procurement, sales, manufacturing, quality, supplier quality, financial, group, intercompany, and KPI reports.

Reporting reads live data and performs no writes. It stores no projection and owns no business fact. It owns only the `reporting` schema and `reporting.kpi_definitions` table. It publishes no integration events.

Reporting can read module schemas, including `accounting`, by read-only SQL or read contracts. It does not own stock, documents, journals, financial arithmetic, subledgers, tax, exchange rates, or entity records.

## Domain model

### Aggregates

- `KpiDefinition`: `reporting.kpi_definitions` row keyed by `code`. API fields are `code`, `formula`, `sourceModule`, `grain`, `refreshIntervalSeconds`, `version`, and `updatedAt`.
- `ReportEnvelope`: payload fields `tenantId`, `legalEntityIds`, `currency`, `asOf`, `source`, `rowCount`, `freshness`, and `retainedFrom`.

### States

- `KpiDefinition` rows are read-only and migration-seeded at `version` 1.
- `freshness` is always `live`.
- Inventory statuses: `available`, `quality_hold`, `blocked`, `in_transit`, `scrap`. Aging buckets: `0_30`, `31_60`, `61_90`, `91_180`, `over_180`.
- Reconciliation uses `reconciled` and optional `REPORTING_RECONCILIATION_MISMATCH` code.
- Group financials and intercompany set `consolidation: false` with `eliminations` `none` and `intercompany_balances`.
- Group financials and intercompany convert entity rows and counterparty amounts to group currency before totals and symmetric elimination.
- Purchase order lines use `deliveryState` `open`, `due_today`, `overdue`, and status `issued`, `partially_received`, `cancelled`.

### Invariants

- Reporting reads only.
- Every payload carries one `ReportEnvelope`; denial or source failure returns `rowCount: 0` and empty collections.
- Every figure comes from live reads; no projection, replay, or report event exists.
- Identical requests reproduce identical figures; later postings do not change earlier as-of results.
- One `reporting.view` assignment must cover all requested entities.
- As-of dates before `2021-01-01` fail; cutoffs use next local day start.
- Group totals sum translated group-currency rows; intercompany rows and linked counts include only permitted entities in the requested group.
- Requested unauthorized or unknown legal entities never appear in an envelope or result; any requested entity without `reporting.view` scope returns 403 `REPORTING_SCOPE_FORBIDDEN` with only the permitted subset in the empty envelope.

## Workflows

### View inventory balances and movements

1. Warehouse manager requests inventory balances or movements for one entity.
2. Reporting authorizes scope and returns balances with reconciliation or movements with running balances.

### Review inventory operations

1. Warehouse manager or controller requests stock card, expiring lots, below-minimum stock, dead stock, or count variance for one entity.
2. Reporting authorizes scope and returns live figures from inventory, master data, and platform lookups.

### View stock aging and valuation

1. Controller requests stock aging for one entity.
2. Reporting authorizes scope and returns buckets, totals, and reconciliation.

### Review procurement spend, performance, and open orders

1. Procurement manager requests spend, supplier performance, or open purchase orders.
2. Reporting authorizes scope, resolves KPI, and returns rows, metadata, or open lines.

### Review sales fulfillment and margin

1. Sales operations analyst requests fulfillment or margin for scope and period.
2. Reporting authorizes scope and returns quantities or margin rows.

### Review receivables and payables

1. Sales operations analyst requests outstanding invoices; controller requests AP aging.
2. Reporting authorizes scope and returns open Accounting rows.

### Review production output, scrap, and variance

1. Production planner requests output, scrap, or variance.
2. Reporting authorizes scope, resolves KPI definitions, and returns output, scrap, cost, WIP, or variance.

### Review quality metrics

1. Quality engineer requests quality metrics, nonconformance reason Pareto, disposition outcomes, or CAPA aging.
2. Reporting authorizes scope and returns per-item metrics or normalized quality detail rows.

### View financial statements

1. Controller requests a statement for one entity, period, and optional presentation currency.
2. Reporting authorizes scope, applies optional translation, and returns lines, sections, and totals.

### Review group summary and group financials

1. Controller requests group summary or group financials.
2. Reporting authorizes scope, validates currencies and closed months, and returns counts or totals.

### Review intercompany balances

1. Controller requests intercompany balances.
2. Reporting authorizes scope and returns proposed eliminations and linked counts.

### Trace a lot

1. Quality engineer requests lot genealogy for one entity and `lotId`.
2. Reporting authorizes scope and returns the lot, links, depth, and truncation.

## Rules

### Request, authorization, and envelope

- Routes are GET under `/api/v1` and require `reporting.view`; missing permission returns 403 `PLATFORM_PERMISSION_DENIED`.
- Single-entity routes need `legalEntityId`; missing or empty returns 400 `PLATFORM_SETTING_VALUE_INVALID`.
- Multi-entity routes accept repeated or comma-separated UUID `legalEntityIds`; empty or invalid returns 400 `PLATFORM_SETTING_VALUE_INVALID`.
- Duplicates are removed and response identifiers sort ascending.
- Entities resolve through `ILegalEntityDirectory`; unknown or cross-tenant return 404 `PLATFORM_RESOURCE_NOT_FOUND`.
- `IPermissionEvaluator.EvaluateCovering` checks `reporting.view` across all entities; one assignment must cover all.
- Denied scope returns 403 `REPORTING_SCOPE_FORBIDDEN` with the envelope carrying only permitted requested entities, `rowCount: 0`, and empty collections; missing authorization claims never default to all entities.
- Required envelope fields: `tenantId`, `legalEntityIds`, `currency`, `asOf`, `source`, `rowCount`, `freshness`, `retainedFrom`. `retainedFrom` is `2021-01-01`.
- `source` is `Inventory`, `Procurement`, `Sales`, `Manufacturing`, `Quality`, `Accounting`, or `Reporting`.
- `currency` is the single distinct base currency or null when mixed; translated statements use presentation currency; group financials and intercompany use the group currency (first permitted entity base currency) after conversion.
- `asOf` is the effective date: requested date, `to` for periods, or first entity local today for group summary.
- `rowCount` counts primary rows or lines, or parent plus child links for lot genealogy.
- Money uses `{amount, currency}` with four decimals; quantities use `{value, uom}` with six; percentages use two rounded away from zero.
- Period reports need `from` and `to`; missing values, `from > to`, or a declared range ceiling violation return 422 `REPORTING_FILTER_INVALID` with `fields` for `from` and `to`.
- Filter identifiers (`warehouseId`, `itemId`, `lotId`, `serialId`, `supplierId`, `customerId`) must exist in the tenant and belong to the report's legal entities; invalid identifiers return 422 `REPORTING_FILTER_INVALID` with `fields`.
- Omitted `asOf` uses entity-local today; dates before `2021-01-01` return 503 `REPORTING_DATA_UNAVAILABLE` with fields `retainedFrom: 2021-01-01` and the date field.
- Cutoff is next local day start in entity time zone; `Asia/Jakarta` on `2024-01-15` yields `2024-01-15T17:00:00Z`.
- Period timestamp ranges use start of `from` to start of day after `to`; specified date filters are inclusive.
- Multi-entity as-of reports use each entity's local date when `asOf` is omitted; envelope `asOf` is latest.
- Accounting reads time out after five seconds; failure, timeout, null, or unavailable returns 503 `REPORTING_SOURCE_UNAVAILABLE` with empty payload.
- `REPORTING_KPI_UNDEFINED`, `REPORTING_CONSOLIDATION_UNSUPPORTED`, `ACCOUNTING_CURRENCY_UNSUPPORTED`, and `REPORTING_FILTER_INVALID` return 422 with field details; malformed identifier syntax returns 422 `REPORTING_FILTER_INVALID`.

### Inventory reports

#### Inventory balances

- Parameters: `legalEntityId` required; `warehouseId`, `itemId`, `asOf` optional.
- Reporting sums `inventory.stock_ledger_entries` before cutoff by item, warehouse, storage location, lot, and serial. Keys need positive total quantity. Rows carry `itemCategoryId` and order by item code, warehouse, location, lot, serial.
- Per key, quantities cover `available`, `quality_hold`, `blocked`, `in_transit`, and `scrap`. `onHand` is available plus quality hold plus blocked.
- Row `stockStatus` priority is `available`, `quality_hold`, `blocked`, `in_transit`, then `scrap`. Separate fields carry `qualityHold`, `blocked`, `inTransit`, and `scrap` quantities.
- Row `value` sums value for the four non-scrap statuses; `scrap` has zero value.
- `unitCost` is as-of item value divided by quantity for those statuses, or zero; warehouse filter does not change it.
- `reserved` sums pre-cutoff reservations minus pre-cutoff consumptions and releases, floored per reservation at zero; `warehouseId` and `itemId` filters apply.
- `lastReceiptDate` is the local date of the latest positive entry before cutoff with posting kind `goods_receipt`, `production_output`, or `sales_return_receipt`.
- `totalsByStatus` lists positive statuses with row count, quantity, and value. `available` is on-hand minus quality hold and blocked; `scrap` value is zero; mixed units use `mixed`; `totalValue` rounds row values.
- Reconciliation calls `GetControlBalances` for `inventory` at as-of date and currency, summing rows with `controlKind` `inventory`.
- `difference` is `roundMoney(valuationTotal - controlBalance)`. Zero sets `reconciled: true` and `code: null`; otherwise `reconciled: false` and `code: REPORTING_RECONCILIATION_MISMATCH` with HTTP 200. Envelope source is `Inventory`; reconciliation source is `Accounting`.
- Unavailable Accounting returns 503 `REPORTING_SOURCE_UNAVAILABLE` with empty rows and totals, zero total value, and zero reconciliation.
- No stock returns HTTP 200 with empty rows, empty totals, and zero total value.

#### Inventory movements

- Parameters: `legalEntityId`, `from`, `to` required; `itemId`, `warehouseId`, `lotId`, `serialId`, `stockStatus` optional.
- `stockStatus` trims and lowercases; any value other than `available`, `quality_hold`, `blocked`, `in_transit`, or `scrap` returns 400 `PLATFORM_SETTING_VALUE_INVALID`.
- Reporting reads entries before the day after `to`, ordered by `posted_at` and identifier. Running quantity is cumulative per item, warehouse, location, lot, serial, and status.
- Reporting returns rows with `posted_at` on or after start of `from`.
- `direction` is `in` for non-negative quantity, `out` for negative; `movementType` is posting kind, else source type.
- Rows carry movement ID, `stockStatus`, source and document references, quantity, value, running balance, and timestamp. `occurredAt` and `postedAt` equal ledger `posted_at`; row value uses ledger currency.
- Envelope source is `Inventory`; `asOf` is `to`.

#### Stock card

- Parameters: `legalEntityId`, `from`, `to` required; `itemId`, `warehouseId`, `lotId`, `serialId`, `stockStatus` optional. Invalid `stockStatus` returns 400 `PLATFORM_SETTING_VALUE_INVALID`.
- Reporting groups pre-`to` ledger entries by item, warehouse, storage location, lot, serial, and status. A key is included when opening quantity is non-zero or at least one entry falls in the period.
- `openingQuantity` and `openingValue` sum entries before the start of `from`; `inQuantity` and `inValue` sum positive entries in the period; `outQuantity` and `outValue` sum negated negative entries in the period; `closingQuantity` and `closingValue` sum entries before the day after `to`.
- Rows carry item, warehouse, storage location, lot, serial code, status, and the four quantity/value pairs. Money uses entity base currency.
- `documents` lists distinct in-period source module, source type, source identifier, and document number; `documentCount` is its count. Documents order by document number, module, type, then identifier.
- Rows order by item code, item identifier, warehouse, storage location, lot, serial, and status. Source is `Inventory`; `asOf` is `to`.

#### Expiring lots

- Parameters: `legalEntityId` required; `warehouseId`, `itemId`, `asOf`, `withinDays` optional. `withinDays` defaults to 30 and must be 0 to 3650; invalid values return 400 `PLATFORM_SETTING_VALUE_INVALID`.
- Reporting sums entries before the day after `asOf` for statuses `available`, `quality_hold`, and `blocked` by item, warehouse, storage location, lot, serial, and status, keeping positive quantity.
- Lots need non-null `expires_at` before the local start of the day after `asOf + withinDays`; already expired lots are included.
- Rows carry lot, item, warehouse, location, serial, status, quantity, value, `expiresAt`, local `expiryDate`, `daysToExpiry` as expiry date minus `asOf` days, and `expired` when `daysToExpiry` is negative.
- Rows order by `expires_at`, item code, item identifier, warehouse, location, lot code, lot, serial, and status. Source is `Inventory`; response includes `withinDays` and envelope `asOf` equals the report date.

#### Below-minimum stock

- Parameters: `legalEntityId` required; `itemId`, `asOf` optional.
- Reporting sums entries before the day after `asOf` for statuses `available`, `quality_hold`, and `blocked` by item. On-hand quantity is zero without entries.
- Rows use `masterdata.item_company_settings.safety_stock_quantity` for the entity where safety stock is non-null and positive and on-hand quantity is lower than safety stock.
- Rows carry item, category, unit, `onHandQuantity`, `safetyStockQuantity`, `shortfallQuantity` (safety stock minus on-hand), and `shortfallPercentage` (shortfall times 100 divided by safety stock, rounded to two decimals). Quantities use item base unit.
- Rows order by item code then item identifier. Source is `Inventory`; envelope `asOf` equals the report date.

#### Dead stock

- Parameters: `legalEntityId` required; `warehouseId`, `itemId`, `asOf`, `minDays` optional. `minDays` defaults to 90 and must be 0 to 36500; invalid values return 400 `PLATFORM_SETTING_VALUE_INVALID`.
- Reporting groups pre-cutoff entries by item, warehouse, storage location, lot, serial, and status, keeping positive quantity for statuses other than `in_transit` and `scrap`.
- `lastMovementAt` is the latest entry `posted_at` for the key before the day after `asOf`. `lastMovementDate` is its entity-local date; `daysSinceLastMovement` is the non-negative day difference to `asOf`.
- Rows are included when the latest movement is before the local start of `asOf + 1 - minDays`, equivalent to `daysSinceLastMovement` at least `minDays`.
- Rows carry item, category, warehouse, location, lot, serial, status, quantity, value, and movement age fields. Value sums ledger value; money uses entity base currency.
- Rows order by `daysSinceLastMovement` descending, then item code, warehouse, location, lot, serial, and status. Source is `Inventory`; response includes `minDays` and envelope `asOf` equals the report date.

#### Count variance

- Parameters: `legalEntityId`, `from`, `to` required; `warehouseId`, `itemId` optional.
- Reporting selects cycle counts with status `posted` and `counted_at` in the entity-local period, and lines with non-zero `difference_quantity`.
- Rows carry count identifier, count number, warehouse, location, counted and posted timestamps, item, lot, serial code, status, and `projectedQuantity`, `countedQuantity`, `differenceQuantity` in line unit, falling back to item base unit.
- Rows order by `counted_at`, count number, item code, and line identifier. Source is `Inventory`; `asOf` is `to`.

#### Stock aging and valuation

- Parameters: `legalEntityId` required; `warehouseId`, `itemId`, `asOf` optional.
- Reporting groups pre-cutoff entries by stock key and `stockStatus`, excluding `in_transit` and keeping positive quantity.
- Rows carry `itemCategoryId` and `stockStatus`, and order by item code, warehouse, location, lot, serial, status. Row value rounds; `scrap` value is zero; quantity rounds to six decimals.
- Inventory stock and movement reports read immutable stock ledger values, so legal-entity FIFO issue and receipt values, moving-average values, and standard-cost values including zero-quantity revaluation adjustments appear automatically without changing report contracts. The stock aging report remains receipt-date based and continues to reconcile row values with Accounting; layer-level age and remaining value are available through Inventory's cost layer query and reconciliation for FIFO entities, while standard-cost revaluation entries adjust current row values.
- `lastReceiptDate` uses positive receipt entries before cutoff for the same key and status; `daysSinceReceipt` is non-negative days to `asOf`, or zero.
- Buckets: `0_30` 0 to 30, `31_60` 31 to 60, `61_90` 61 to 90, `91_180` 91 to 180, `over_180` above 180.
- All five buckets return in order with count, quantity, and value; mixed units use `mixed` and empty buckets are zero.
- Reconciliation uses inventory-balances rules for the same entity and date, comparing row-value sum with control balance. Envelope source is `Inventory`; reconciliation source is `Accounting`.
- Unavailable Accounting returns 503 `REPORTING_SOURCE_UNAVAILABLE` with empty rows and buckets and zero reconciliation.
- No stock returns HTTP 200 with empty rows, five zero buckets, zero valuation, and reconciliation.

#### Lot genealogy

- Parameters: `legalEntityId` and `lotId` required; `asOf` optional. Missing or empty `lotId` returns 400 `PLATFORM_SETTING_VALUE_INVALID`.
- The lot lookup uses tenant and `lotId` only. Absent lots or lots created at or after cutoff return 404 `PLATFORM_RESOURCE_NOT_FOUND`.
- Report fields are `lot`, `parents`, `children`, `truncated`, and `maxDepthReached`; envelope source is `Inventory`.
- `lot` carries `lotId`, `code`, `itemId`, `itemCode`, `itemName`, `createdAt`, `expiresAt`, `quantity`, `stockStatus`, `sourceModule`, `sourceType`, and `sourceId`.
- Lot quantity sums pre-cutoff ledger quantity; `stockStatus` is latest entry status; source fields are earliest entry.
- Genealogy walks `inventory.lot_genealogy` before cutoff for the requested entity. Parents are backward links; children are forward links.
- Traversal stops at depth 20, prevents cycles, and keeps one link per lot at shortest depth.
- Links carry `direction` (`parent` or `child`), `depth`, `lotId`, `lotCode`, `itemId`, `itemCode`, `itemName`, `quantity`, `sourceModule`, `sourceType`, `sourceId`, optional `productionOrderId`, and `createdAt`.
- `maxDepthReached` is largest depth or zero; `truncated` is true at 20 or more. Links order by depth then lot code; `rowCount` is parents plus children.

### Procurement reports

#### Procurement spend

- Parameters: `legalEntityIds`, `from`, `to` required; `supplierId` optional.
- Ordered value sums `purchase_orders.ordered_total` for scope. Statuses are `approved`, `issued`, `partially_received`, `fully_received`, and `closed`.
- Effective order time is `COALESCE(issued_at, created_at)` within the entity-time-zone period.
- Received value uses posted receipt lines with accepted `quantity - rejected_quantity` above zero; business date is entity-local `COALESCE(posted_at, received_at)` within `from` and `to` inclusive.
- Received value is accepted quantity times line `unit_cost`; receipt currency is line currency when non-empty, else order currency.
- Draft and unposted receipts and fully rejected lines contribute zero.
- Rows group by supplier and uppercase currency, carry `orderedValue` and `receivedValue`, and order by supplier code then currency; source is `Procurement`.

#### Supplier performance

- Parameters: `legalEntityIds`, `from`, `to` required; `supplierId`, `kpi` optional. Default KPI is `supplier_on_time_delivery`.
- Reporting resolves the KPI before the source query. Unknown or missing definition returns 422 `REPORTING_KPI_UNDEFINED` with field `kpi` and no figures.
- Candidates are active suppliers and inactive suppliers with accepted posted receipts in period.
- Counts use posted receipt lines with `quantity` above `rejected_quantity` and entity-local business date in period; each line counts once.
- A line is on time when received date is on or before line `promised_date`; days late is positive difference or zero.
- Counts and late days sum per supplier across entities; `onTimePercentage` is `onTimeCount * 100 / receiptCount` rounded to two decimals.
- `averageDaysLate` is late days divided by `receiptCount`, rounded to two decimals; zero receipts gives nulls and `reason: no_receipts`.
- Rows order by supplier code. Response includes resolved `kpi`. Source is `Procurement`.

#### Open purchase orders

- Parameters: `legalEntityIds` required; `supplierId`, `asOf` optional; each entity uses local as-of date.
- Lines exist at cutoff when order status is `approved`, `issued`, `partially_received`, `fully_received`, `closed`, or `cancelled`; issue, else creation, precedes cutoff.
- Received quantity sums accepted posted receipt lines before cutoff, subtracts completed returns before cutoff, and floors at zero; accepted is `GREATEST(quantity - rejected_quantity, 0)`.
- Invoiced quantity sums `purchase_order_invoice_lines.quantity` with `effective_date` on or before entity as-of date; it does not reduce open quantity.
- Cancelled quantity applies when `cancelled_at` precedes cutoff; waived quantity applies when `waived_at` precedes cutoff.
- Open quantity is ordered minus received minus cancelled minus waived; lines need positive open quantity. `openValue` is `roundMoney(openQuantity * unitPrice)`.
- Line status is `cancelled` when received is zero and cancelled positive, `partially_received` when received positive, else `issued`.
- `deliveryState` is `overdue` before `promisedDate`, `due_today` when equal, and `open` later relative to entity as-of date; `daysOverdue` is the positive difference or zero.
- Line currency is order currency when non-empty, else entity base; rows order by document number then line; source is `Procurement`.

### Sales reports

#### Sales fulfillment

- Parameters: `legalEntityIds`, `from`, `to` required. Period selects sales orders with `order_date` from `from` to `to` inclusive.
- `ordered` is line ordered quantity; `status` is current sales order status.
- `reserved` reconstructs at end of `to` in entity time zone by summing unexpired pre-cutoff reservations. Each adds quantity minus pre-cutoff consumptions and releases, floored at zero.
- `delivered` sums confirmed delivery line delivered quantity with stock posting and `confirmed_at` before period end.
- `invoiced` sums posted invoice request lines linked to posted `accounting.customer_invoices` with `posted_at` before period end, via direct read-only SQL.
- `leadTimeDays` is null without confirmation or qualifying delivery; otherwise it is whole days from confirmation to earliest confirmed delivery, floored at zero.
- Rows order by sales order number then line number. Source is `Sales`; `asOf` is `to`.

#### Sales margin

- Parameters: `legalEntityIds`, `from`, `to` required. Period selects confirmed delivery requests with `confirmed_at` inside entity-time-zone range.
- Rows group delivery lines by delivery, item, and unit. Quantity sums delivered quantity; revenue sums posted customer invoice line `net_amount` net of proportional posted credit notes, converting transaction currency to entity base currency through the posted invoice/credit-note journal exchange rate; unit falls back to item base. Row money uses entity base currency.
- Cost sums negated Inventory ledger value per delivery and item for source module `Sales`, source type `delivery`, and matching identifier, excluding reversed ledger entries.
- `margin` is rounded revenue minus cost. `marginPercentage` is `margin * 100 / revenue` rounded to two decimals when revenue is positive, else null.
- `deliveryDate` is local date of `confirmed_at`. Rows order by delivery date, delivery number, then item code. Source is `Sales`.

#### Outstanding invoices

- Parameters: `legalEntityIds` required; `asOf` optional. Reporting calls `GetArOpenItems` per entity with entity date for as-of and invoice cutoff and entity base currency.
- Contract selects non-draft customer invoices with `invoice_date` on or before cutoff.
- It subtracts posted receipt allocations with `value_date` on or before as-of and posted credit notes with `credit_date` on or before as-of.
- Open amount is rounded gross minus rounded allocated and credited amounts; zero or negative open amounts are omitted.
- Status is `partially_paid` when settled amount is positive, else `posted`. `daysOverdue` is positive day difference to as-of date, or zero.
- Rows carry invoice, customer, document, dates, currency, status, gross, and open fields. Reporting fills customer code and name. Rows order by due date then document number.
- Source is `Accounting`. Contract failure follows the shared 503 rule.

### Manufacturing reports

#### Production output

- Parameters: `legalEntityIds`, `from`, `to` required; `kpi` optional. Default KPI is `production_yield`; Reporting also resolves `scrap_rate` as `scrapKpi`.
- Selected orders are created in period or have a production report in period, using entity time zone.
- Output lines use production report outputs in period, grouped by order, item, lot, serial, and unit, with positive quantity; planned percentage is group maximum.
- Input basis is order consumption sum when consumption has one distinct non-empty unit equal to output unit; else order planned quantity in order unit.
- Planned output is order planned quantity times percentage; zero percentage defaults to 100 for main output item, else 0, rounded to six decimals.
- One output unit makes all output quantity the basis. Mixed units use main-output-item lines in order unit, else output lines in order unit.
- Order yield is output basis divided by input basis times 100, rounded to two decimals, when both are positive; otherwise null.
- Orders without positive output skip when `closed` or `cancelled`; others increment `openOrders` and return zero actual quantity, null yield, and matching scrap.
- `yieldPercentage` repeats order yield per row; report `yieldPercent` divides total output basis by total input basis across yielded orders, rounded to two decimals.
- Scrap quantity sums `scrap_records` whose production report `reported_at` is in period for matching order, item, and base unit; reversed report records are excluded.
- Response includes `kpi` and `scrapKpi`; rows order by order number, item code, lot code, then serial code; source is `Manufacturing`.

#### Production variance

- Parameters: `legalEntityIds`, `from`, `to` required. Orders follow production output period rules.
- Material lines group `production_order_materials` by item and unit; planned sums required quantity; consumed sums consumed quantity.
- `materialVariance` is consumed minus planned rounded to six decimals. `materialUom` is order unit with no lines, single material unit, or `mixed`.
- `outputVariance` is reported output minus planned quantity, rounded to six decimals.
- An order is closed only when status is `closed` and stored `variance_value` is not null.
- Closed orders use stored material, labor, machine, overhead, WIP, and variance values. Output value is stored WIP minus variance.
- Open material cost sums material-issue movement values plus production report consumption values. Labor cost sums labor minutes / 60 times labor rate.
- Machine cost sums machine minutes / 60 times machine rate. Overhead cost sums each report's overhead percentage on its labor plus machine cost.
- Open output value sums production report movement values. Open WIP is rounded sum of four costs. Open variance value is null.
- Order currency is order currency when non-empty, else entity base currency. Rows order by order number.
- `residualWipTreatment` is `Residual WIP posts to the variance account on order close.` Source is `Manufacturing`.

#### Production scrap

- Parameters: `legalEntityIds`, `from`, `to` required; `kpi` optional. Default KPI is `scrap_rate`.
- Reporting groups `scrap_records` whose production report `reported_at` is in period by order, operation sequence, item, unit, kind, and reason code.
- Groups include `recordCount`, quantity rounded to six decimals, and `lastRecordedAt`. Unit falls back to item base unit.
- Rate percentage is quantity divided by order planned quantity times 100, rounded to two decimals. Zero planned quantity gives zero.
- Rows order by order number, operation sequence, reason code, then item code. Operations without records emit no row. Response includes resolved `kpi`. Source is `Manufacturing`.

### Quality metrics

- Parameters: `legalEntityIds`, `from`, `to` required; period uses entity time zone; rows aggregate by item and reporting unit across entities.
- Inspections use `opened_at` in period; `inspectionCount` counts them. `passedInspectionCount` counts `passed` with `completed_at` before period end; `failedInspectionCount` counts `failed` with `completed_at` before period end. Pass rate uses completed inspections only (passed plus failed).
- `openInspectionCount` counts inspections without completion or with completion at or after period end.
- Nonconformances use `detected_at` in period; voided nonconformances (`voided_at` set) are excluded. `nonconformanceCount` counts them; `openNonconformanceCount` counts reports without close or with close at or after period end.
- Nonconformance reporting unit is the item base unit when the nonconformance unit is blank, equals the base unit, or matches a `masterdata.item_uom_conversions.uom_code` for the item; matching quantities divide by the conversion factor. Without a conversion, quantities keep the trimmed original unit and form a separate row. Rows never sum across different reporting units.
- `affectedQuantity` sums normalized affected quantity. `remainingQuantity` reconstructs as of period end: records closed with `closed_at` before period end contribute zero; otherwise it is affected quantity minus dispositions decided before period end and not reversed by then, floored at zero, then normalized to the reporting unit.
- Corrective actions link to nonconformances and group by nonconformance item base unit; `correctiveActionCount` counts actions created in period.
- `openCorrectiveActionCount` counts actions created before period end and open at period end; `overdueCorrectiveActionCount` counts those with due date before `to`.
- Counts are distinct per action for an item; groups with zero counts are omitted. Inspection and corrective-action counts attach to the item base-unit row; other unit rows carry nonconformance figures only.
- `uom` is the row reporting unit; mixed units appear as separate rows rather than summed. `passRatePercentage` is passed times 100 divided by passed plus failed, rounded to two decimals, or null at zero completed.
- Rows order by item code, item identifier, then unit; source is `Quality`.

#### Quality reason Pareto

- Parameters: `legalEntityIds`, `from`, `to` required; nonconformances use `detected_at` in the entity-local period.
- Rows group nonconformances (not dispositions or reverse-release entries) by reason code and nonconformance reporting unit using the quality-metrics normalization and remaining-quantity reconstruction rules; voided nonconformances are excluded. Quality stores no severity field, so grouping is by reason code and unit.
- `description` comes from `quality.quality_reason_codes` for the tenant and code, or empty when absent.
- Rows carry `reasonCode`, `description`, `uom`, `nonconformanceCount`, `openNonconformanceCount`, `itemCount` (distinct item identifiers across entities), `affectedQuantity`, `remainingQuantity`, and `sharePercentage`.
- `sharePercentage` is row nonconformance count times 100 divided by all period nonconformance count, rounded to two decimals, or null when the total is zero.
- Rows order by `nonconformanceCount` descending, then reason code, then unit. Source is `Quality`; `asOf` is `to`.

#### Disposition outcomes

- Parameters: `legalEntityIds`, `from`, `to` required. Reporting selects non-reversed dispositions with `decided_at` in the entity-local period whose `reversed_at` is null and `reversal_of_disposition_id` is null; dispositions whose nonconformance is voided are excluded.
- Quantity uses the item from the linked nonconformance or inspection, normalized to item base unit with `masterdata.item_uom_conversions` when a conversion exists; otherwise it keeps the trimmed disposition unit.
- Rows group by `decision`, `targetStatus`, and reporting unit. Release decisions are included; reverse-release entries, reversed dispositions, and dispositions linked to voided nonconformances are excluded.
- Rows carry `decision`, `targetStatus`, `uom`, `dispositionCount`, `nonconformanceCount` (distinct non-empty nonconformance identifiers), and `quantity`.
- Rows order by decision, target status, then unit. Source is `Quality`; `asOf` is `to`.

#### CAPA aging and overdue detail

- Parameters: `legalEntityIds`, `from`, `to` required. Rows are corrective actions created before period end with `closed_at` null or at or after period end, so they are open as of period end.
- `ageDays` is period end date minus the entity-local creation date in days, floored at zero. `dueDate` is the action due date; `overdue` is true when due date is before period end and `daysOverdue` is the positive day difference to period end, else zero.
- Rows carry legal entity, corrective action identifier, action number, owner identifier, status, due date, creation timestamp, optional close timestamp, aging fields, linked nonconformance count, and comma-separated linked nonconformance numbers ordered by number. Voided nonconformances are excluded from linked counts and numbers; due dates use the entity time zone.
- Rows order by due date, action number, legal entity identifier, then action identifier. Source is `Quality`; envelope `asOf` and response `asOf` equal `to`.

#### Supplier quality

- Parameters: `legalEntityIds`, `from`, `to` required; `supplierId` optional. Nonconformances use `detected_at` in the entity-local period and exclude voided reports. Counts include only nonconformances with a supplier identifier.
- Supplier attribution uses the nonconformance's stored `supplierId`, `purchaseOrderId`, and captured supplier code/name and purchase order number snapshots; rows require `supplierId` and filter by `supplierId` when supplied. Attribution is never derived from the receipt at report time.
- Rows group by supplier, item, and reporting unit, order by supplier code, item code, then unit, and carry supplier code/name from the nonconformance snapshots, item code/name from Master Data, unit, total and open nonconformance counts, critical/major/minor counts, affected quantity, and remaining quantity.
- Report includes `from`, `to`, and `rows`; source is `Quality`.

### Financial reports

#### Financial statements and trial balance

- Parameters: `statement`, `legalEntityId`, `from`, `to` required; `presentationCurrency` optional. Statements: `trial-balance`, `income-statement`, `balance-sheet`, `cash-flow`.
- Reporting normalizes case and underscores; `profit-and-loss` maps to `income-statement`. Invalid statements, dates, or currency return 400 `PLATFORM_SETTING_VALUE_INVALID`.
- Presentation currency needs three uppercase ASCII letters; `basis` is `cumulative_to` for balance sheet and `period` otherwise.
- Reporting maps contract lines, sections, and totals without recalculation. Trial balance calls `GetTrialBalance`; others call `GetFinancialStatement`.
- Trial balance emits every tenant account line with debit, credit, balance, and signed amount. Zero lines use `excluded: true` and `zero_balance`; sections are empty and `netAmount` is null.
- Income statement emits revenue and expense lines; zero amounts use `excluded: true` and `zero_balance`. Sections are `revenue`, `expense`, `net_income`; `netAmount` is net income.
- Balance sheet emits asset, liability, and equity lines; zero amounts are excluded with `zero_balance`. It adds current earnings line `3999` when revenue minus expense is non-zero. Sections are `assets`, `liabilities`, `equity`, `liabilities_and_equity`; equity includes current earnings; `netAmount` is null.
- Cash flow uses `bank` control accounts and returns bank movement lines. Sections are `operating`, `investing`, `financing`, `net_change_cash`, `opening_cash`, `closing_cash`; `netAmount` is net change.
- Opening cash sums bank balances through the day before `from`; net change is operating plus investing plus financing; closing is opening plus net change. Without bank accounts, lines are empty and sections zero.
- Cash flow classifies each bank line by the counterpart with largest absolute debit-minus-credit difference. Operating covers counterpart control kinds `ar`, `ap`, `tax`, `tax_output`, `tax_input`, `inventory`, `wip`, `gr_ir`.
- Operating also covers revenue, expense, and counterpartless lines; investing covers other assets; financing covers liabilities and equity.
- The web Reports page statement selector offers `trial-balance`, `income-statement`, `balance-sheet`, and `cash-flow`; headings, scope text, and CSV file names use the selected statement label.
- Without `presentationCurrency`, amounts stay in base currency and both `presentationCurrency`, `exchangeRate` are null. Equal base echoes it with `exchangeRate` 1.
- Different presentation currency reads latest `IExchangeRateReader` rate effective on or before `to`; missing rate returns 422 `ACCOUNTING_CURRENCY_UNSUPPORTED`.
- Translation multiplies money amounts by the rate and rounds to four decimals; envelope `currency` becomes presentation currency and `exchangeRate` holds the rate.
- Source is `Accounting`. Failure returns 503 `REPORTING_SOURCE_UNAVAILABLE` with zero lines, sections, and totals; denied scope returns 403 with the same empty shape.

#### AP aging

- Parameters: `legalEntityIds` required; `asOf` optional. Reporting calls `GetApOpenItems` per entity with entity date for as-of and invoice cutoff and entity base currency.
- Contract uses non-draft supplier invoices with `invoice_date` on or before cutoff. It subtracts posted payment allocations with `payment_date` and adjusts posted supplier notes with `note_date`, both on or before as-of date.
- Supplier notes sum positive for `debit` and negative for `credit`. Open amount is `roundMoney(grossAmount - (allocations - notes))`; zero or negative amounts are omitted.
- Status is `partially_paid` when `allocations - notes` is positive, else `posted`; `daysOverdue` is positive day difference to as-of date, or zero.
- Rows carry invoice, supplier, document, dates, currency, status, gross, and open fields. Supplier code and name come from Master Data; rows order by due date then document number.
- Source is `Accounting`. Contract failure follows the shared 503 rule.

### Group reports

#### Group summary

- Parameters: `legalEntityIds` required. Source is `Reporting`; envelope `asOf` is first entity local current date.
- Rows return entity code, name, currency, `activeItemCount`, `openPurchaseOrderCount`, `openSalesOrderCount`, `productionOrdersInProgress`, and `inventoryValue`.
- `activeItemCount` counts active tenant items and repeats for each entity; `openPurchaseOrderCount` counts `approved`, `issued`, `partially_received`, `fully_received`.
- `openSalesOrderCount` counts `confirmed`, `partially_reserved`, `reserved`, `partially_delivered`, `delivered`, `partially_invoiced`, or `invoiced`.
- `productionOrdersInProgress` counts `released`, `in_progress`, or `on_hold`.
- `inventoryValue` sums current `inventory.stock_balances.value`, excluding `in_transit` and `scrap`; rows order by legal entity code. No totals or consolidation fields exist.

#### Workspace summary

- Parameters: `legalEntityIds` required. Source is `Reporting`; envelope `asOf` is first entity local current date.
- Rows return entity identifier, legal entity code, `stockBalanceCount`, `pendingInspectionsCount`, `salesOrdersByStatus`, `purchaseOrdersByStatus`, and `productionOrdersByStatus`.
- `stockBalanceCount` counts current `inventory.stock_balances` rows; `pendingInspectionsCount` counts `quality.inspections` with status `pending` or `in_progress`.
- Status dictionaries count `sales.sales_orders`, `procurement.purchase_orders`, and `manufacturing.production_orders` grouped by status; absent statuses are omitted and rows order by legal entity code.

#### Group financials

- Parameters: `legalEntityIds` required; `asOf`, `consolidate` optional. Invalid `consolidate` returns 400 `PLATFORM_SETTING_VALUE_INVALID`.
- `consolidate: true` returns 422 `REPORTING_CONSOLIDATION_UNSUPPORTED`. Every entity row converts its control balances, revenue, and money fields from its base currency to group currency (first permitted entity base currency) at the entity as-of date using `IExchangeRateReader`; a missing rate returns 422 `ACCOUNTING_CURRENCY_UNSUPPORTED` rather than zero.
- Each entity's as-of month needs a `closed` row in `accounting.fiscal_periods`, read directly; missing months return 503 `REPORTING_DATA_UNAVAILABLE` with fields `legalEntityIds`, `periodMonths`.
- Per entity, Reporting reads control balances for `inventory`, `wip`, `ar`, and `ap` at entity date and base currency.
- Reporting reads income statement from first day of entity as-of month through entity date; revenue is section `revenue`.
- Row fields `inventoryValue`, `workInProgress`, `accountsReceivable`, `accountsPayable`, `revenue` sum control kinds and section `revenue`; missing values give zero; rows order by legal entity code.
- Rows carry group currency. `total` sums converted lines in group currency and carries `currency` plus the five money fields. `periodStart` is first day of envelope as-of month; `consolidation` is false, `eliminations` is `none`, source `Accounting`.

#### Intercompany eliminations

- Parameters: `legalEntityIds` required; `asOf` optional. Reporting calls `GetIntercompanySummary` per entity at entity date and base currency.
- Contract uses non-draft customer and supplier invoices through as-of date; invoiced uses gross amounts and open uses Accounting open-item reconstruction.
- Contract maps partners to counterpart entities and excludes missing or self counterparts.
- Reporting keeps pairs for included counterparts, converts invoice and open amounts from their document currency to group currency (first permitted entity base currency) at the entity as-of date using `IExchangeRateReader`, and builds directed seller-to-buyer group-currency keys. A missing rate returns 422 `ACCOUNTING_CURRENCY_UNSUPPORTED`. `intercompanySales` and `openReceivable` come from seller books; `intercompanyPurchases` and `openPayable` come from buyer books.
- Linked order pairs also create seller-currency pairs when no amount exists; `linkedSalesOrderCount` counts seller orders with buyer counterpart and linked purchase order.
- `linkedPurchaseOrderCount` counts buyer orders with seller counterpart and linked sales order; rows with zero amounts and zero counts are omitted.
- Rows order by seller identifier, buyer identifier, then currency.
- `receivablePayableElimination` is lesser of `openReceivable` and `openPayable`; `unmatchedReceivable` is `openReceivable` minus elimination; `unmatchedPayable` is `openPayable` minus elimination. Both sides and the elimination use group currency.
- Report sets `consolidation: false`, `eliminations: intercompany_balances`, source `Accounting`; it never alters ledgers.

### KPI registry

- `reporting.kpi_definitions` uses `code` primary key; migration seeds three rows at `version` 1 and 300-second refresh.
- KPI operations: supplier performance defaults to `supplier_on_time_delivery`; production output defaults to `production_yield` and resolves `scrap_rate` as `scrapKpi`; production scrap defaults to `scrap_rate`.
- Requested `kpi` trims whitespace; blank or absent uses default. Unknown or missing definition returns 422 `REPORTING_KPI_UNDEFINED` with field `kpi` and no figures.
- Responses include resolved `code`, `formula`, `sourceModule`, `grain`, `refreshIntervalSeconds`, `version`, and `updatedAt`.
- Registry stores metadata only; calculations follow this file. No API operation writes definitions.

| Code | Formula | Source module | Grain | Refresh (seconds) |
|---|---|---|---|---|
| `supplier_on_time_delivery` | `on_time_receipts / posted_receipts * 100` | Procurement | `supplier-month` | 300 |
| `production_yield` | `total_output / total_actual_input * 100` | Manufacturing | `production-order` | 300 |
| `scrap_rate` | `scrap_quantity / planned_output_quantity * 100` | Manufacturing | `production-order-operation` | 300 |

### Server report exports

- Every `GET /api/v1/reports/...` route accepts optional query `format`; omitted returns the normal JSON report, `json` returns the report as a UTF-8 JSON attachment, and `csv` returns a UTF-8 CSV attachment. Any other `format` returns 400 `PLATFORM_SETTING_VALUE_INVALID` with `fields.format`.
- Exports preserve the report's authorization, scope, filter, range, source-failure, and problem response behavior. Error responses (400, 403, 422, 503) stay problem JSON and are never converted into CSV or a file attachment.
- CSV files start with UTF-8 BOM, quote every cell, double embedded quotes, and prefix a leading apostrophe when a cell starts with `=`, `+`, or `@`. File names are `<report-key>-<yyyyMMdd-HHmmss>.csv` or `.json`, where the report key comes from the path after `/api/v1/reports/` with each segment separated by `-` (for example `financial-statements-trial-balance` or `inventory-balances`).
- CSV begins with a `Field,Value` metadata block containing the report key, then the envelope fields flattened under `envelope.*` (`tenantId`, `legalEntityIds` semicolon-joined, `currency`, `asOf`, `source`, `rowCount`, `freshness`, `retainedFrom`), then scalar top-level report fields and nested value objects flattened with dotted camelCase paths. Non-empty array metadata values join with `; `.
- After a blank line, CSV emits the primary table. Primary collection selection is `rows`, else `lines`, else lot genealogy `parents` and `children` combined with `relation` and `collection` columns, else the first collection-valued property. Headers are flattened camelCase property names of the element type with dotted paths for value objects; cells use invariant scalar formatting. Empty collections with a known element type emit headers only.
- The web Reports page may still build client CSV from displayed results with its existing metadata, headers, BOM, and timestamp file-name conventions; the server routes are the export contract for API clients and integrations.

## Contracts

Reporting publishes no integration events, consumes none, and issues no outbound contract.

| Contract or event | Direction | Counterpart | Meaning |
|---|---|---|---|
| `IAccountingReporting.GetTrialBalance` | Inbound | Accounting | Trial balance lines and totals. |
| `IAccountingReporting.GetFinancialStatement` | Inbound | Accounting | Statement lines, sections, totals. |
| `IAccountingReporting.GetControlBalances` | Inbound | Accounting | Control-account balances by `controlKind`. |
| `IAccountingReporting.GetArOpenItems` | Inbound | Accounting | Open customer invoices. |
| `IAccountingReporting.GetApOpenItems` | Inbound | Accounting | Open supplier invoices. |
| `IAccountingReporting.GetIntercompanySummary` | Inbound | Accounting | Invoiced and open intercompany balances by counterpart and currency. |
| `ILegalEntityDirectory.Get` | Inbound | Platform | Legal entity, base currency, time zone. |
| `IPermissionEvaluator.EvaluateCovering` | Inbound | Platform | Covering `reporting.view` decision for entities. |
| `IExchangeRateReader.GetRateAsync` | Inbound | Master Data | Latest base-to-presentation rate on or before date. |
| Module schemas (direct SQL) | Inbound | Inventory, Procurement, Manufacturing, Sales, Quality, Accounting, Master Data, Platform | Read-only source and lookup tables queried live by report operations. |
