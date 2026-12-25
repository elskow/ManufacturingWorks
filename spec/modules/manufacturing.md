# Manufacturing

## Scope

Manufacturing owns the `Manufacturing` OpenAPI tag: definitions, work centers, calendars, rates, capacity, material planning, planned orders, production orders, execution, rework, scrap, loss, output, and cost facts. Process formulas and discrete BOM/routing definitions are separate records with a shared production-order boundary.

Manufacturing does not own stock, reservations, stock status, or valuation. Inventory posts all stock effects and lot genealogy. Accounting owns accounts and journals; Manufacturing posts WIP and variance through Accounting. Quality owns inspections and dispositions. Master Data owns items, settings, tracking, units, and conversions. Procurement owns requisitions and purchase orders. Sales owns sales demand.

Subcontracting and outsourced operations are explicitly out of scope for this release. They require a future owned subcontract-order model covering material issue, supplier operation confirmation, return, and settlement rather than an implicit purchase order.

## Domain model

### Aggregates

- `ProductionDefinition`: tenant, unique code, name, item, optional legal entity and facility, model `process` or `discrete`, status, active revision, version. Item, model, legal entity, and facility scope is unique.
- `ProductionDefinitionRevision`: definition, unique revision code, status, effective dates, version, activation and lock times, lines, operations.
- `BomLine`: line number, type `input` or `output`, item, base quantity per parent, unit, scrap factor, and issue policy `manual` or `backflush`. It stores planned yield percentage and output type `main`, `co_product`, or `by_product`. Output lines also store a nullable cost allocation percentage with six decimals.
- `RoutingOperation`: sequence `1` to `9999`, work center, setup minutes, run time per unit, instructions.
- `WorkCenter`: legal entity, facility, unique per-entity code, name, status `active` or `inactive`, version, rates. `WorkCenterRate`: labor and machine rates, overhead percentage, currency, effective dates. `WorkCenterCalendarDay`: weekday `1` to `7`, minutes. `WorkCenterCalendarException`: date, minutes, note.
- `MaterialPlan`: legal entity, unique run key, horizon, status, counts, suggestion status and failure, warning codes, times. `MaterialPlanLine`: item, bucket, demand, supply, net requirement, action `produce`, `purchase`, or `none`, pegs, source reference, need date, order links. `PlannedOrder`: item, quantity, unit, need date, pegged demand, action, status, model, definition, revision, facility, dates, order link, version.
- `ProductionOrder`: unique per-entity order number, legal entity, facility, optional department, output item, planned quantity and unit. It stores model, revision references, snapshot, status, planned dates, output, scrap, loss, and yield. It also stores parent order and lot, output lot, rework sequences, material plan, reasons, costs, variance, currency, posting reference, times, creator, and version.
- `ProductionOrderMaterial`: line number, BOM line, item, required, issued, consumed, over-consumed quantities, unit, scrap factor, issue policy, reservation identifier, and `RequiredDate`. Required dates start at the order planned start when material requirements materialize and shift by the reschedule delta.
- `ProductionOrderOperation`: sequence, work center, setup and run time, planned, started, completed, rejected quantities, status, `StartedAt`, `CompletedAt`, and `OperatorUserId`.
- `ProductionReport`: immutable append-only record with type `material_issue` or `production`, number, operation, work center, quantities, minutes, applied rates, movement and consumption values, currency, reporter, reported time. `ProductionReportConsumption`: material line, operation, item, lot, serial, warehouse, location, quantity, movement quantity, unit cost, planned and over-consumed quantities, override reason, movement reference. `ProductionReportOutput`: line, item, lot, serial, warehouse, location, quantity, unit cost, planned and yield percentages, quality status, movement reference. `ScrapRecord`: operation, item, quantity, unit, kind, reason code, note.
- `ProductionReportReversal`: append-only record with original report, production order, reason, reversal movement reference, creator, creation time, and version; one reversal per original report in a tenant.
- `MaterialReturn`: document with legal entity, production order, allocated return number via `material_return`, reason, inventory movement reference, creator, creation time, and version. `MaterialReturnLine`: material line, item, quantity, unit, base quantity, base unit, lot, serial, destination warehouse and location, and optional line reason.
- `IdempotencyKey`: tenant, operation, key, resource identifier, and request fingerprint for issue, report, reversal, material return, and close replays.

### States

- `ProductionDefinition`: created `active`; `active` or `inactive`. A definition needs an active revision for release. Deactivation is blocked while released or in-progress production orders reference the definition or its revisions; reactivation restores it for new orders.
- `ProductionDefinitionRevision`: created `draft`; activation stores `active` and sets other active revisions of the definition to `inactive`; an `inactive` revision can activate again. Only unlocked `draft` revisions with no referencing order outside `draft`, `planned`, or `cancelled` change.
- `WorkCenter`: created `active`; `active` or `inactive`. Deactivation is blocked while active orders have pending operations at the center; a work center referenced by routing operations, production operations, or reports cannot be deleted.
- `PlannedOrder`: `planned` → `confirmed` or `ignored`.
- `ProductionOrder`: `draft` → `planned` → `released` → `in_progress` → `completed` → `closed`. `released` or `in_progress` → `on_hold`; `on_hold` → `in_progress`. `draft`, `planned`, `released`, `in_progress`, or `on_hold` → `cancelled` only before any report, consumption, or output. `completed` and `closed` cannot cancel. Reversing an output report on a `completed` order returns it to `released` and clears completion time; closed orders reject report reversal. `plan`, `release`, `complete`, `close`, and `cancel` return HTTP 200 in their target state and publish no extra event. Transitions enforce `manufacturing.order.release` for release, `manufacturing.order.complete` for complete, `manufacturing.order.close` for close, and `manufacturing.order.cancel` for cancel; `manufacturing.order.approve` is not accepted as a substitute for release.
- `ProductionOrderOperation`: `pending` → `in_progress` → `completed`. Completed when completed plus rejected reaches planned quantity. Progress requires every lower-sequence operation completed. The first progress stores `StartedAt` and `OperatorUserId`; completion stores `CompletedAt`.

### Invariants

- Definitions apply only to `semi_finished` or `finished_good` items.
- Process definitions use output lines and total `100.0000` yield; discrete definitions use component lines only. Both require at least one operation with unique sequences.
- Definitions cannot consume their own item.
- One active revision exists per definition. Definition scope item, model, legal entity, and facility is unique.
- Selected revisions must be effective on the order planned start date or planning need date: `EffectiveFrom <= date` and `EffectiveTo` null or `>= date`.
- Release pins definition and discrete routing revisions, locks them, and stores a snapshot including output allocation percentages. Later revision changes do not alter the order.
- Quantities store six decimals; money and percentages four (cost allocation six); rates eight; minutes four; yield four; unit cost six, rounded half away from zero.
- Output cost allocation applies only to output lines. A revision with multiple outputs requires every output line allocation above zero and a total of `100` within `0.0001`; a single output defaults to `100.000000`. Legacy rows and snapshots with null allocation treat the main output as `100` and co-products and by-products as `0`.
- Manufacturing never writes stock quantity, status, or movement.
- Over-consumption requires permission and reason and stores separately from planned quantity.
- Scrap and loss require a quantity, reason, and operation reference.
- Production output posts `quality_hold` and auto-opens an inspection when an active `production_output` inspection plan exists for the item and legal entity; otherwise it posts `available`.
- Completion requires every routing operation `completed`, consumed quantity at least required, and accounted output at least expected. Quality-held or blocked stock on the order's own output lots blocks completion.
- Report rates are effective values for the report business date and never change.
- WIP equals material plus labor, machine, and overhead. Close posts conversion and residual variance through Accounting.

## Workflows

### Define a production revision

1. Production engineer → `POST /api/v1/production-definitions` → create active definition.
2. Production engineer → create revision → store `draft` revision.
3. Production engineer → `POST /api/v1/production-definitions/{productionDefinitionId}/activate-revision` → activate revision and deactivate others.

### Import BOM definitions and revisions

1. Production engineer previews `manufacturing.boms` CSV through the Platform bulk-import framework with definition, revision, line, and operation rows.
2. Handler groups rows by definition code and revision code, validates discrete BOM rules, active entity scope, production items, components, work centers, and revision uniqueness; preview reports row issues without writing definitions.
3. Commit creates new discrete definitions and revision lines and operations in one transaction, auto-activates a single revision when its definition has no active revision, audits and publishes the same outbox events as definition and revision endpoints, and returns the number of imported revisions.

### Configure work centers and capacity

1. Production engineer → `POST /api/v1/work-centers` → create active work center.
2. Production engineer → add rate or replace calendar → append rate or replace calendar.
3. Planner → calendar or capacity query → read available and planned minutes.

### Deactivate or reactivate engineering master data

1. Engineer → edit definition metadata or deactivate a definition → blocked while released or in-progress orders reference it.
2. Engineer → create and activate a new revision → activation replaces the current active revision atomically.
3. Engineer → maintain a work center's metadata, rates, and calendar → inactive work centers cannot start new releases.
4. Engineer → deactivate a work center → blocked while active orders have pending operations at it.

### Reschedule a production order

1. Planner → `POST /api/v1/production-orders/{productionOrderId}/reschedule` with new planned dates → only before operations or reports record movement.
2. System → shifts material requirement required dates by the planned start delta, bumps version, audits, and publishes `ProductionOrderRescheduled`.

### Run material planning

1. Planner → `POST /api/v1/material-plans` → collect demand and supply; explode and net buckets; store plan.
2. System → call Procurement for purchase suggestions → store `completed` or `failed`.
3. Planner → `/material-plans/{materialPlanId}/purchase-suggestions` → retry suggestions.

### Decide a planned order

1. Planner → confirm planned order → create one `draft` order; store `confirmed`.
2. Planner → ignore planned order → store `ignored`.

### Create, plan, and release a production order

1. Planner → `POST /api/v1/production-orders` → store `draft` order.
2. Planner → plan order → store `planned`.
3. Planner → release order → validate, reserve, lock, and store `released`.

### Issue material and report production

1. Supervisor → material issue → post through Inventory; store report.
2. System → update quantities; move order to `in_progress`.
3. Operator → report production → require completed predecessor operations; post consumption and output; store facts and operation timestamps.
4. System → update order, yield, and operation status.

### Reverse a production report and return material

1. Supervisor → `POST /api/v1/production-orders/{id}/reports/{reportId}/reverse` with `{ reason }` → validate the report and order, post opposite Inventory movements, update order quantities and status, and append the reversal record.
2. Supervisor → `POST /api/v1/production-orders/{id}/material-returns` with lines and reason → validate issued quantities, tracking, and destination, post an Inventory production return receipt, deduct issued quantities, and store the material return document.

### Complete and close a production order

1. Planner → complete order → validate every operation completed, materials, and output; store `completed`.
2. Cost accountant → close order → compute WIP; post absorption and variance; store `closed`.

### Create and release a rework order

1. Planner → create rework order → store `draft` child with parent lot.
2. Planner and operator → release and report child → reserve parent lot; materialize selected operations; record new lot.

### Query production history

1. Planner or auditor → `GET /api/v1/production-orders/{productionOrderId}/reports` → cursor page of stored reports with consumption, output, scrap lines, and reversal state.
2. Planner or auditor → `GET /api/v1/production-orders/{productionOrderId}/scrap` → cursor page of stored scrap and loss records.
3. Planner or auditor → `GET /api/v1/production-orders/{productionOrderId}/reports/reversals` → cursor page of report reversal records.
4. Planner or auditor → `GET /api/v1/production-orders/{productionOrderId}/material-returns` → cursor page of material return documents and lines.

### Hold, resume, or cancel a production order

1. Planner → hold order → store `on_hold`.
2. Planner → resume order → store `in_progress`; clear reason.
3. Planner → cancel order → require no consumption or output; release reservations; store `cancelled`.

## Rules

### Production definitions

- Creating a definition requires `manufacturing.bom.manage` for `discrete` or `manufacturing.formula.manage` for `process`; tenant-wide definitions need the session permission. Reads require `manufacturing.read`.
- `productionModel` must be `process` or `discrete`; other value rejects `PLATFORM_SETTING_VALUE_INVALID`.
- Code is required, uppercase, at most 32 characters, unique per tenant; duplicate rejects `MANUFACTURING_DEFINITION_CODE_DUPLICATE`. Name defaults to item code plus model; maximum 128 characters.
- Item must exist, be active, and be `semi_finished` or `finished_good`. Wrong type rejects `MANUFACTURING_TYPE_MISMATCH`; inactive item rejects `MANUFACTURING_ITEM_INACTIVE`.
- Active legal entity is required; inactive rejects `MANUFACTURING_LEGAL_ENTITY_INACTIVE`. Facility must be active and belong to the legal entity; failure rejects `PLATFORM_SETTING_VALUE_INVALID`.
- Duplicate item, model, legal entity, and facility scope rejects `MANUFACTURING_DEFINITION_DUPLICATE`.
- A revision requires code, effective start date, at least one line, and at least one operation. Code is uppercase, at most 32 characters, unique per definition; duplicate rejects `MANUFACTURING_REVISION_CODE_DUPLICATE`. End date cannot precede start (`PLATFORM_SETTING_VALUE_INVALID`).
- Line items must exist and be active. Input quantity must be positive, unit at most 16 characters, and convert to item base unit; missing conversion rejects `MANUFACTURING_UOM_CONVERSION_MISSING`.
- Input lines reject the definition item `MANUFACTURING_BOM_CYCLE_INVALID`. Scrap factor and percentages are `0` to `100` with four decimals. Issue policy defaults to `manual`.
- Discrete output lines reject `MANUFACTURING_TYPE_MISMATCH`. Process requires unique output items, one `main` output for the definition item, and total planned yield `100.0000`; violations reject `MANUFACTURING_YIELD_INVALID` or `MANUFACTURING_TYPE_MISMATCH`.
- Output yield percentage is `0.0001` to `100`; `outputType` defaults to `main`.
- Output lines accept `allocationPercentage`; input lines reject an allocation with `MANUFACTURING_ALLOCATION_INVALID` (422). A single output line defaults to and requires `100.000000`. With more than one output line every output line requires a positive allocation and the total must equal `100` within `0.0001`; violations reject `MANUFACTURING_ALLOCATION_INVALID` (422). Values round to six decimals.
- Revision, definition, and order snapshot line views expose `allocationPercentage`; order output lines carry the pinned effective allocation percentage.
- Operations require sequence `1` to `9999` unique per revision and setup minutes `0` or more. Run time must be non-negative with four decimals, and instructions can have up to 2000 characters. Duplicate sequence rejects `MANUFACTURING_ROUTING_SEQUENCE_DUPLICATE`.
- Work center must exist, be active, and belong to the definition legal entity when set; otherwise `MANUFACTURING_WORK_CENTER_SCOPE_INVALID`.
- Revision update requires `If-Match` version and `draft` status. Locked, non-draft, or order-pinned revisions reject `MANUFACTURING_DEFINITION_IMMUTABLE`; update replaces lines and operations and increments version.
- Activation requires `revisionId` (`PLATFORM_SETTING_VALUE_INVALID`). It rejects the active revision `MANUFACTURING_REVISION_ALREADY_ACTIVE` or concurrent activation `MANUFACTURING_REVISION_CONFLICT`. It deactivates other active revisions, sets `activeRevisionId`, increments versions, and publishes `ProductionDefinitionRevisionActivated`.
- Revision create and update publish `ProductionDefinitionRevisionCreated` and `ProductionDefinitionRevisionUpdated`.
- Definition list filters item, legal entity including tenant-wide, model, and status. All lists use cursor pagination with default 50 and limit 1 to 200. Invalid cursor rejects `PLATFORM_CURSOR_INVALID`; invalid limit rejects `PLATFORM_PAGE_SIZE_EXCEEDED`.
- `PUT`/`PATCH /api/v1/production-definitions/{productionDefinitionId}` update code or name metadata with `If-Match`, reject duplicates with `MANUFACTURING_DEFINITION_CODE_DUPLICATE`, increment version, audit, and publish `ProductionDefinitionUpdated`.
- `POST /api/v1/production-definitions/{productionDefinitionId}/deactivate` requires `If-Match` and rejects `MANUFACTURING_DEFINITION_IN_USE` (409) while released or in-progress production orders reference the definition or any of its revisions; it sets status `inactive` and publishes `ProductionDefinitionDeactivated`. `POST .../reactivate` sets status `active` and publishes `ProductionDefinitionReactivated`. Both are idempotent for their target state and return the definition view with `ETag`.
- An active definition can receive new draft revisions; revision activation atomically deactivates every other active revision and stores the new `activeRevisionId`.
- `If-Match` failures reject `PLATFORM_PRECONDITION_REQUIRED` when missing and `PLATFORM_CONCURRENCY_CONFLICT` when stale.
- `GET /api/v1/production-definitions/{productionDefinitionId}/revisions/{revisionId}/cost-rollup` computes a read-only pre-cost / standard cost estimate for a revision at optional `quantity` (default `1`, must be positive else `MANUFACTURING_QUANTITY_INVALID`), optional `asOf` business date (default today in the legal entity time zone for resolving effective work-center rates), and `legalEntityId` (required for tenant-wide definitions; mismatch on entity-scoped definitions answers 404). It requires `manufacturing.read` at the legal entity, reads component unit costs via `IItemUnitCostReader.GetMany`, computes per-material required quantity including scrap and extended cost (flagging `missingCost`), per-operation setup plus run minutes and labor, machine, and overhead cost from effective work-center rates (flagging `missingRate`), grand totals, and per-output allocated total and unit cost using planned yield and cost allocation percentage with the main output absorbing rounding residuals.

### Bulk import BOMs

- `manufacturing.boms` requires `manufacturing.bom.manage` and handles discrete BOM definitions only; columns `rowType,definitionCode,definitionName,legalEntityId,outputItemCode,revisionCode,effectiveFrom,effectiveTo,componentItemCode,quantity,uom,scrapFactor,issuePolicy,operationSequence,workCenterCode,setupMinutes,runTimeMinutesPerUnit,instructions`; required `rowType,definitionCode`.
- `rowType` is `definition`, `revision`, `line`, or `operation`. Every row requires `definitionCode`; rows other than `definition` require `revisionCode`, while `definition` rows require it blank.
- A definition group requires exactly one `definition` row and at least one revision group. The definition row requires an active legal entity in caller scope, an active `semi_finished` or `finished_good` output item, optional name up to 128 characters defaulting to item code plus `discrete`, and must match an existing discrete definition's legal entity and item when the code exists. A new code creates an active, facility-less discrete definition and rejects an existing item/entity/model scope with `MANUFACTURING_DEFINITION_DUPLICATE`.
- A revision group requires exactly one `revision` row, at least one `line` row, and at least one `operation` row. Revision rows require `revisionCode`, `effectiveFrom` as `yyyy-MM-dd`, and optional `effectiveTo` on or after `effectiveFrom`; duplicate revision codes in the file or for the definition reject `MANUFACTURING_REVISION_CODE_DUPLICATE`.
- Line rows require `componentItemCode` and positive `quantity`; optional `uom` defaults to the component base unit, optional `scrapFactor` defaults to `0` and must lie `0` to `100`, and optional `issuePolicy` defaults to `manual` or accepts `backflush`. Components must be active; input-only BOM cycle, quantity, unit, scrap, allocation, and UOM conversion failures reject using the same codes as revision create (`MANUFACTURING_BOM_CYCLE_INVALID`, `MANUFACTURING_QUANTITY_INVALID`, `MANUFACTURING_UOM_CONVERSION_MISSING`, `PLATFORM_SETTING_VALUE_INVALID`).
- Operation rows require `operationSequence` `1` to `9999`, `workCenterCode` naming an active work center in the definition legal entity, optional non-negative `setupMinutes`, non-negative `runTimeMinutesPerUnit`, and optional instructions up to 2000 characters; duplicate sequences reject `MANUFACTURING_ROUTING_SEQUENCE_DUPLICATE` and work-center failures reject `MANUFACTURING_WORK_CENTER_SCOPE_INVALID`. Operations validate through the shared revision builder.
- Validation is all-or-nothing per definition group: any row, definition, revision, line, or operation issue marks every row of that definition group invalid so preview counts show no valid rows for it, and commit fails when any issue exists.
- Commit creates definition, revisions, lines, and operations atomically. When a target definition has no active revision and the file supplies exactly one revision for it, that revision is activated automatically (version 2) and the definition stores `activeRevisionId` with incremented version; otherwise imported revisions are `draft` version 1.
- Commit publishes `ProductionDefinitionCreated` for new definitions, `ProductionDefinitionRevisionCreated` for each revision, and `ProductionDefinitionRevisionActivated` when auto-activation occurs, and appends `created`, `revision_created`, and `revision_activated` definition audits. Unique races surface as `MANUFACTURING_DEFINITION_CODE_DUPLICATE`, `MANUFACTURING_DEFINITION_DUPLICATE`, `MANUFACTURING_REVISION_CODE_DUPLICATE`, or `MANUFACTURING_REVISION_CONFLICT`. The handler returns the number of imported revisions.

### Work centers, rates, calendars, capacity

- Work-center create, update, delete, deactivate, reactivate, rate create/update/delete, and calendar maintenance require `manufacturing.routing.manage` at the legal entity; reads require `manufacturing.read`.
- Work center requires active legal entity and facility in that entity, and uppercase code at most 32 characters unique per legal entity. Name is required and at most 128 characters. Duplicate code rejects `MANUFACTURING_WORK_CENTER_CODE_DUPLICATE`; invalid values reject `PLATFORM_SETTING_VALUE_INVALID`. Work-center list filters legal entity, facility, and status.
- `PUT /api/v1/work-centers/{workCenterId}` updates code, name, or facility with `If-Match` version; duplicate codes reject `MANUFACTURING_WORK_CENTER_CODE_DUPLICATE` and a facility outside the entity or inactive rejects `PLATFORM_SETTING_VALUE_INVALID`.
- `POST /api/v1/work-centers/{workCenterId}/deactivate` and `/reactivate` require `If-Match` and return the work-center view with `ETag`. Deactivation is idempotent for an inactive center and blocked with `MANUFACTURING_WORK_CENTER_IN_USE` while `released`, `in_progress`, or `on_hold` orders have non-completed operations at the center.
- `DELETE /api/v1/work-centers/{workCenterId}` requires `If-Match` and rejects `MANUFACTURING_WORK_CENTER_IN_USE` while routing operations, production operations, or production reports reference the center. Otherwise calendar days, exceptions, and rates are removed with the center.
- Rate create requires `If-Match` version. Labor and machine rates are non-negative money with three-letter currency, rounded eight decimals; negative rejects `MANUFACTURING_RATE_INVALID`.
- `PUT /api/v1/work-centers/{workCenterId}/rates/{rateId}` updates an existing rate with the same validation; `DELETE` removes it. Both require `If-Match` on the work-center version and increment the work-center version.
- Labor and machine currency must match and equal the legal entity base currency; mismatch rejects `ACCOUNTING_CURRENCY_UNSUPPORTED`. Overhead is `0` to `100` with four decimals; end date cannot precede start.
- Overlapping rates reject `MANUFACTURING_RATE_PERIOD_CONFLICT`. Rate changes increment work-center version, audit, and publish outbox events.
- Calendar replace `PUT /api/v1/work-centers/{workCenterId}/calendar` requires `If-Match` and replaces weekly days and exceptions atomically. Weekly day `PUT/DELETE /calendar/days/{dayOfWeek}` and date exception `PUT/DELETE /calendar/exceptions/{date}` maintain one entry at a time with `If-Match`. All calendar writes increment the work-center version and return the calendar view with `ETag`. Weekdays `1` to `7` appear once with minutes `0` to `10080`; exception dates are unique; `0` closes the day; note is up to 128 characters. Invalid values reject `PLATFORM_SETTING_VALUE_INVALID`. Deleting a missing day or exception returns the current calendar without changing the version.
- Calendar query defaults to today through 30 days, maximum 366 days. Exceptions override weekly days; a missing weekday reports `0` with source `none`.
- Capacity query requires `legalEntityId`, defaults to 30 days, and allows 92 days. Planned minutes are setup plus run time times planned quantity for `released`, `in_progress`, and `on_hold` orders on planned start date.
- `GET /api/v1/work-centers/{workCenterId}/capacity?from&to` (also `GET /api/v1/manufacturing/work-centers/{workCenterId}/capacity`) returns per-day `capacities` with capacity minutes and source plus `loads` with load minutes, order count, and `overloaded`, and an overall `overloaded` flag. The range defaults to today in the legal entity time zone through 30 days and may span at most 366 days; invalid ranges reject `PLATFORM_SETTING_VALUE_INVALID`.
- Work-center capacity load includes every non-cancelled, non-closed production order in the legal entity whose operations at the work center are materialized or found in the pinned routing revision or snapshot. For each operation, remaining quantity is `max(0, planned minus completed minus rejected)` for materialized operations or `max(0, order planned minus output)` before materialization. Load minutes are `remaining × runTimeMinutesPerUnit`, plus `setupMinutes` when the operation has not started. Load is attributed to the order's `plannedStart` business date. `overloaded` is load above available capacity; missing calendar capacity is zero.
- Labor and machine minutes sum report values by report UTC date. Utilization is planned divided by available times 100, rounded two decimals, or zero when available is zero. `overloaded` is planned above available.
- Rows exist for every work center and date. Invalid range rejects `PLATFORM_SETTING_VALUE_INVALID`.

### Material planning

- Run requires `manufacturing.planning.run` at the legal entity and active legal entity. `runKey` is required and unique per legal entity.
- Both horizon fields omitted: legal-entity business date through plus 89 days. One field fills the other side by 89 days. End before start rejects `PLATFORM_SETTING_VALUE_INVALID`.
- Same run key and horizon returns HTTP 200 with the original plan. Another horizon rejects `MANUFACTURING_PLANNING_RUN_CONFLICT`.
- Demand sources: request demand, `ISalesDemandReader.ReadDemand`, open production order material demand. Supply sources: open production order output, `IProcurementSupplyReader.ReadSupply`, request supply.
- Sales demand statuses: `confirmed`, `partially_reserved`, `reserved`, `partially_delivered`, `partially_invoiced`; quantity is ordered minus delivered minus cancelled. Procurement supply uses `Issued` and `PartiallyReceived`; quantity is ordered minus received minus cancelled minus waived. Zero or negative lines drop.
- Request lines clamp dates to horizon start and skip later dates. Items must exist and be active; failures use `PLATFORM_RESOURCE_NOT_FOUND` or `MANUFACTURING_ITEM_INACTIVE`.
- Open production orders are `planned`, `released`, `in_progress`, and `on_hold`. Material demand at planned start is remaining required minus issued, reduced by active reservation remaining base quantity. Output supply at planned finish is planned minus output quantity.
- Quantities convert to base unit and round six decimals. Weekly buckets start on the first Monday on or after horizon start and cover seven days through horizon end.
- Definition selection prefers active, legal-entity-specific, then oldest. Revision selection uses the active revision with latest effective start. A produce planned order requires that revision effective on the need date; otherwise the run adds `MANUFACTURING_REVISION_NOT_EFFECTIVE` and sets action `none`.
- Make items explode recursively through active input lines. A cycle adds `MANUFACTURING_BOM_CYCLE_INVALID` and avoids recursion.
- Item settings provide safety stock, minimum order quantity, and lot multiple. Stock availability carries between buckets and adds bucket supply.
- Buckets net `max(0, demand + safety stock - available)` with six-decimal rounding. Safety stock adds a `safety_stock` demand peg in the first bucket without demand. Lot size is `max(net, minimumOrderQuantity)` rounded up to `LotMultipleQuantity` when positive.
- Missing definition creates a `purchase` planned order. Active definition, revision, and facility create a `produce` planned order. Missing revision adds `MANUFACTURING_REVISION_NOT_ACTIVE`; inactive revision adds the same warning; an active revision not effective on the need date adds `MANUFACTURING_REVISION_NOT_EFFECTIVE`; missing facility adds `MANUFACTURING_FACILITY_MISSING`. Warnings or zero net set action `none`.
- Produce orders carry definition, revision, facility, model, and bucket dates. Component demand in the same bucket is planned quantity times quantity per parent times one plus scrap factor divided by 100.
- Purchase orders carry no definition, facility, or dates. Planned orders store item, base quantity, unit, earliest need date, sorted joined pegs in `peggedDemandDocument`, action, status `planned`, and version.
- A run creates no production order, purchase order, reservation, or stock movement. It stores plan status `completed`, lines with pegs, counts, and warnings, and publishes `MaterialPlanCompleted`.
- After save, the system calls `IPurchaseRequisitionSuggester.Suggest` for purchase orders with key `mrp:{materialPlanId:N}:{plannedOrderId:N}`. Procurement creates `draft` requisitions with the pegged demand reference and no approval instance. The system publishes `PurchaseRequisitionSuggested` per purchase order.
- Suggestion failure keeps plan data and stores `purchaseSuggestionStatus` `failed`, code up to 64 characters, and message up to 500 characters. Generic failure stores `PROCUREMENT_SUGGESTION_FAILED`.
- Retry requires `manufacturing.planning.run`, retries planned purchase orders idempotently, and sets `completed` when none remain.
- Plan list filters legal entity and status, omits lines, and uses cursor pagination.
- Scheduled runs use `Mrp:Enabled`, `Mrp:ServiceUserId`, and `Mrp:IntervalHours` (`1` or more, default 24). Each sweep covers tenants and entities in plans or orders with active service-user membership. It uses run key `scheduled-yyyyMMdd` from UTC date and logs failures.

### Planned order decisions

- Confirm and ignore require `manufacturing.planning.run` at the plan legal entity and `If-Match` version. Missing version rejects `PLATFORM_PRECONDITION_REQUIRED`; stale version rejects `PLATFORM_CONCURRENCY_CONFLICT`.
- Confirmed confirm returns the order. Confirming `ignored` rejects `MANUFACTURING_PLANNED_ORDER_STATE_INVALID`; non-`produce` action rejects `MANUFACTURING_PLANNED_ORDER_ACTION_INVALID`.
- Confirm requires active definition, revision, legal entity, and facility for the item and scope, production item type, and valid dates. The revision must be effective on planned start, defaulting to need date; failure rejects `MANUFACTURING_REVISION_NOT_EFFECTIVE` with `definitionRevisionId`. Failures use `MANUFACTURING_REVISION_NOT_ACTIVE`, `MANUFACTURING_TYPE_MISMATCH`, `PLATFORM_SETTING_VALUE_INVALID`, or `MANUFACTURING_RELEASE_VALIDATION_FAILED`.
- Confirm creates one `draft` order with plan entity, facility, item, base quantity, unit, model, revision, dates, and plan link; missing dates use need date. It links plan lines, increments version, stores `confirmed`, and publishes `ProductionOrderCreated`.
- Ignoring `ignored` returns it; ignoring `confirmed` rejects `MANUFACTURING_PLANNED_ORDER_STATE_INVALID`. Ignore increments version and creates no order.

### Production order creation, plan, and release

- Create requires `manufacturing.order.create` at the legal entity, active legal entity and facility in that entity, and active optional department (`MANUFACTURING_DEPARTMENT_INVALID`). It also requires active production item, positive quantity, and start on or before finish.
- `definitionRevisionIds` is required. Process uses `formulaRevisionId` only; discrete uses `bomRevisionId` and `routingRevisionId` from one definition. Wrong shape rejects `PLATFORM_SETTING_VALUE_INVALID`.
- Revision and definition must be active and match item, model, and scope; failure rejects `MANUFACTURING_REVISION_NOT_ACTIVE`. Planned quantity zero or less rejects `MANUFACTURING_PLANNED_QUANTITY_INVALID`.
- Create, plan, release, and rework enforce each pinned revision effective on the order's planned start date; failure rejects `MANUFACTURING_REVISION_NOT_EFFECTIVE` with `definitionRevisionIds.formulaRevisionId`, `definitionRevisionIds.bomRevisionId`, `definitionRevisionIds.routingRevisionId`, or `definitionRevisionId`, including the revision code and effective window. Create, plan, and rework run ineffective checks after active revision checks; release runs them after release validation checks.
- Create allocates an order number per legal entity, starts `draft` with zero quantities and costs, and publishes `ProductionOrderCreated`. Orders created from a quality rework disposition also store nullable `sourceNonconformanceId` and `sourceNonconformanceNumber`; order views expose both fields.
- Read and list require `manufacturing.read`. List filters status, legal entity, facility, and item and uses cursor pagination.
- Plan requires `manufacturing.order.manage`, `If-Match` version, and `draft` status. It also enforces pinned revisions effective on `plannedStart`; failure rejects `MANUFACTURING_REVISION_NOT_EFFECTIVE`. It increments version, stores `planned`, appends audit, and publishes `ProductionOrderPlanned`.
- Release requires `If-Match` version and `planned` status. `released`, `in_progress`, and `on_hold` return HTTP 200; other statuses reject `MANUFACTURING_ORDER_STATE_INVALID`.
- Release requires `manufacturing.order.release` before validation and collects every failed check, rejecting `MANUFACTURING_RELEASE_VALIDATION_FAILED` with keys `definition`, `revision`, `routingRevision`, `model`, `item`, `legalEntity`, `facility`, `dates`, `materials`, `operations`, `output.*`, `operations.{sequence}.workCenterId`, and `materials.{lineNumber}.*`. After those checks pass, release enforces active pinned revisions effective on `plannedStart`; failure rejects `MANUFACTURING_REVISION_NOT_EFFECTIVE`. Every input requirement must resolve to a reservation or be covered by an explicit material request (`materialRequest=true` query); otherwise release rejects with material shortage fields.
- Release requires active definition, revision, routing revision, and work centers in the order legal entity. It also requires at least one component line and operation, active stock-managed items, and serial-tracked quantities equal one.
- Requirements equal `plannedQuantity × quantityPerParent × (1 + scrapFactor / 100)`, rounded six decimals, one per input line. Rework reuses or creates one parent-lot requirement.
- Stock selection prefers a row available at least required, then earliest `LotExpiresAt` (FEFO, with non-expiring lots last), then highest available quantity, then warehouse, storage location, lot, and serial tie-breakers. It uses item default warehouse and location, else preferred stock row, else default legal-entity and facility warehouse. Missing warehouse or location rejects `MANUFACTURING_RELEASE_VALIDATION_FAILED`.
- Tracking resolves lot and serial rows. Missing tracking or reservation shortage rejects `MANUFACTURING_RELEASE_VALIDATION_FAILED` with `materials.{lineNumber}.shortage`. A negative reservation outcome releases every created reservation.
- Release reserves every material through `IStockReservations.ReserveMany` with expiry from `IInventorySettingsReader.Get` `ReservationExpiryDays`. Failure releases created reservations and leaves the order unchanged.
- Success locks revisions, stores the snapshot, creates operations for the pinned routing (rework selected sequences), increments version, stores `released`, and publishes `ProductionOrderReleased`.
- Later revision update rejects `MANUFACTURING_DEFINITION_IMMUTABLE`. Orders return `formulaRevisionId` for process or `bomRevisionId` and `routingRevisionId` for discrete.

### Material issue

- Issue requires `manufacturing.material.request`, a valid `Idempotency-Key`, and order status `released` or `in_progress`; other statuses reject `MANUFACTURING_ORDER_STATE_INVALID`.
- Body requires at least one line naming a material line or item. Unknown rejects `PLATFORM_RESOURCE_NOT_FOUND`; multiple item matches reject `MANUFACTURING_MATERIAL_LINE_AMBIGUOUS`.
- Duplicate lines, missing warehouse or location, or invalid quantity reject `PLATFORM_SETTING_VALUE_INVALID` or `MANUFACTURING_QUANTITY_INVALID`. Quantity must convert; material unit must equal item base unit, otherwise `MANUFACTURING_UOM_CONVERSION_MISSING`.
- Warehouse and location must exist, be active, match the legal entity, and match each other; rejections use `INVENTORY_LOCATION_INVALID`, `INVENTORY_WAREHOUSE_ENTITY_MISMATCH`, or `INVENTORY_LOCATION_WAREHOUSE_MISMATCH`.
- Over-consumption requires `manufacturing.consumption.override` and a non-empty reason. Missing permission rejects `MANUFACTURING_OVERRIDE_FORBIDDEN`; missing reason rejects `MANUFACTURING_CONSUMPTION_REASON_REQUIRED`. Over-consumption stores separately.
- Lot and serial identifiers or codes resolve through `ITrackingDirectory`. Mismatches reject `INVENTORY_LOT_MISMATCH` or `INVENTORY_SERIAL_MISMATCH`; unknown codes reject `INVENTORY_LOT_NOT_FOUND` or `INVENTORY_SERIAL_NOT_FOUND`.
- Active reservation supplies warehouse, location, and tracking. Reserved quantity consumes first; extra quantity posts without reservation. Without a reservation, the line location applies.
- The system calls `IStockMovementPostings.PostProductionIssue` and never writes stock. Inventory codes such as `INVENTORY_INSUFFICIENT_AVAILABLE`, `INVENTORY_RESERVATION_NOT_OPEN`, and `INVENTORY_RESERVATION_EXCEEDS_OPEN` propagate unchanged.
- Material issue requires `manufacturing.material.request` and `If-Match` on the current order version. It posts stock through `PostProductionIssue`, records a `material_issue` report, increases `IssuedQuantity` only, stores maximum over-consumption, moves `released` to `in_progress` after the start quality gate, increments version, sets ETag, and publishes `ProductionReportRecorded` and `MaterialConsumed`. Consumption is recorded separately by production reporting.
- Same idempotency key returns HTTP 200 with the original report; reuse for another order rejects `MANUFACTURING_IDEMPOTENCY_KEY_REUSED`.

### Production report

- Report requires `manufacturing.order.manage`, a valid `Idempotency-Key`, at least one progress, output, scrap, loss, or consumption fact, and status `released` or `in_progress`; `on_hold` rejects `MANUFACTURING_ORDER_STATE_INVALID`. A `released` order first passes the same start gate as material issue: an open inspection/hold, failed inspection, quality-held/blocked output stock, or open nonconformance rejects `MANUFACTURING_QUALITY_HOLD_OPEN` / quality gate failure.
- Progress requires `manufacturing.progress.record` in addition to `manufacturing.order.manage`; consumption, output, scrap, and loss require `manufacturing.consumption.record` in addition to `manufacturing.order.manage`. Both apply when both appear.
- The reported operation date (entity business date) must fall within `plannedStart` and `plannedFinish`; outside those bounds requires `reportedAtReason` (max 500) or rejects `MANUFACTURING_REPORT_DATE_OUT_OF_BOUNDS` with field `reportedAt`. Progress quantity must not decrease and must be positive; started must cover completed plus rejected. Progress beyond planned quantity requires `manufacturing.operation.override` and a non-empty `progressOverrideReason`, otherwise `MANUFACTURING_OVERRIDE_FORBIDDEN` or `MANUFACTURING_OPERATION_OVERRIDE_REASON_REQUIRED`. An operation cannot run before every earlier sequence is complete; overriding that sequence gate also requires `manufacturing.operation.override` and a reason, and the override is recorded in audit and outbox facts.
- The order requires a readable snapshot; missing rejects `MANUFACTURING_DEFINITION_SNAPSHOT_INVALID`.
- Progress requires an operation sequence on the order; unknown rejects `PLATFORM_RESOURCE_NOT_FOUND`. Quantities use order unit; other unit rejects `MANUFACTURING_UOM_CONVERSION_MISSING`; negative rejects `MANUFACTURING_QUANTITY_INVALID`.
- Progress requires every lower-sequence operation of the order to be `completed`; otherwise rejects `MANUFACTURING_OPERATION_SEQUENCE_INVALID` with `operationSequence` and `operations.{sequence}.status` fields naming the unfinished predecessors.
- Omitted quantities retain stored values. Started must cover completed plus rejected, must not exceed planned quantity, and quantities must not decrease; failure rejects `MANUFACTURING_OPERATION_QUANTITY_INVALID`.
- Rate lookup uses the report business date in the legal entity time zone; missing rate rejects `MANUFACTURING_RATE_MISSING`.
- Omitted minutes default to setup plus run time times completed delta on the first report; later reports use zero setup. Actual minutes are `0` to `100000` with at most four decimals and require progress; invalid rejects `PLATFORM_SETTING_VALUE_INVALID`.
- The report stores applied rates and overhead. Operation status becomes `completed` when completed plus rejected reaches planned quantity; otherwise `in_progress`. The first progress stores `StartedAt` and `OperatorUserId` from the reporter and reported time; completion stores `CompletedAt`. Production order views expose operation `StartedAt`, `CompletedAt`, and `OperatorUserId`.
- Output lines require item, positive quantity, warehouse, and location. Quality status comes from `IInspectionGate.RequiresInspection`: production output posts `quality_hold` and auto-opens an inspection when an active `production_output` inspection plan exists for the item and legal entity; otherwise it posts `available`.
- Discrete output must match order output item, and optional planned percentage must be `100.0000`; failure rejects `MANUFACTURING_TYPE_MISMATCH`.
- Process output must match a pinned output line; other item rejects `MANUFACTURING_TYPE_MISMATCH`. Planned percentage override requires `manufacturing.operation.override`; otherwise `MANUFACTURING_OVERRIDE_FORBIDDEN`. Percentage is `0.0001` to `100`. Duplicate output items reject `MANUFACTURING_OUTPUT_LINE_DUPLICATE`; duplicate output lots, lot codes, or serials reject `MANUFACTURING_OUTPUT_CONFLICT`.
- Output yield percentage is base quantity divided by planned quantity times 100, rounded four decimals. Cumulative cap is planned quantity for discrete or planned quantity times planned percentage divided by 100 for process; excess rejects `MANUFACTURING_OPERATION_QUANTITY_INVALID`.
- Output lot uses supplied lot, then order output lot. New lot or serial code through `ITrackingDirectory` creates a record. The order stores the first output lot for its output item as `outputLotId`.
- Scrap and loss require order operation sequence, item, positive quantity, and non-empty reason code up to 48 characters; note is up to 200 characters. Unknown operation rejects `PLATFORM_RESOURCE_NOT_FOUND`; invalid or missing fields reject `PLATFORM_SETTING_VALUE_INVALID`.
- Consumption lines require order operation sequence, material line or unique item, positive quantity, warehouse, and location. Duplicate material lines reject `PLATFORM_SETTING_VALUE_INVALID`. Override and tracking rules match material issue. Manual consumption can consume only the unissued gap (`IssuedQuantity - ConsumedQuantity`) and rejects `MANUFACTURING_CONSUMPTION_EXCEEDS_ISSUED` with field `quantity`; it records consumption without a stock movement. Over-consumption above `RequiredQuantity` requires `manufacturing.consumption.override` and a reason.
- Backflush runs when output is reported. Each `backflush` material consumes `requiredQuantity × cumulativeOrderOutput / plannedQuantity`, capped at required, minus consumed and explicit quantity. It consumes issued stock first and posts only the uncovered quantity through `PostProductionIssue`, using the report or first operation and default locations.
- Consumption posts through `PostProductionIssue` when stock is issued; output posts through `PostProductionOutput`. Accumulated WIP value includes prior material issue value, prior and current consumption value, and prior and current conversion value. Accumulated WIP is allocated across output items by their cost allocation percentage over cumulative output quantity for each item (prior non-reversed outputs plus current outputs): allocated value is accumulated WIP multiplied by allocation percentage divided by 100, and unit cost is allocated value divided by cumulative quantity rounded six decimals. The main output absorbs percentage and rounding residual so allocated values total accumulated WIP. Output items with zero cumulative quantity are skipped; multiple snapshot lines for the same item aggregate allocations. Every output line posts its explicit allocated unit cost, including co-products and by-products; legacy snapshots with null allocation give the main output 100 and co-products and by-products 0. Output passes consumed lot quantities as genealogy.
- Inventory prices manufacturing material issues under the legal entity's valuation method: moving average, FIFO layer consumption, or item standard cost. The WIP value Manufacturing accumulates uses the movement values returned by Inventory, so FIFO consumption values and standard-cost issue values flow into WIP and per-output allocations. Under FIFO, each production output line and co-product output creates its own cost layer at the explicit allocated unit cost, and a production return creates a cost layer at the recorded return unit cost; under moving average those receipts update the moving average; under standard cost, issues and receipts record the item standard cost and do not create cost layers, so the WIP close variance captures the difference between accumulated WIP and standard output value. Accounting receives the same Inventory movement values and WIP absorption and close variance rules remain unchanged.
- Accumulated WIP includes prior material values and consumption plus prior and current conversion. Positive rounded conversion posts `manufacturing.wip_absorption` with key `manufacturing:wip-absorption:{reportId}`; Accounting rejection fails the report.
- Success stores report, consumption, output, and scrap records. It updates output, scrap, and loss for output item and order unit, sets `in_progress`, increments version, and updates yield when output is positive.
- Success publishes `ProductionReportRecorded`, plus `MaterialConsumed`, `ProductionOutputRecorded`, and `ScrapRecorded` when present.
- Same idempotency key returns HTTP 200 with the original report; reuse for another order rejects `MANUFACTURING_IDEMPOTENCY_KEY_REUSED`.

### Production report reversal

- `POST /api/v1/production-orders/{productionOrderId}/reports/{reportId}/reverse` accepts `{ reason }`, requires `manufacturing.order.manage` at the order legal entity, `If-Match` current order version, and `Idempotency-Key`. Reports containing over-consumption additionally require `manufacturing.consumption.override`.
- Reason is required, 1 to 500 characters after trim; missing or malformed input rejects `PLATFORM_SETTING_VALUE_INVALID`.
- The report must belong to the order and tenant; unknown rejects `PLATFORM_RESOURCE_NOT_FOUND`. A report reversed once rejects `MANUFACTURING_REPORT_ALREADY_REVERSED` (409). A closed order rejects `MANUFACTURING_ORDER_STATE_INVALID` (409).
- Output lines post opposite stock through `IStockMovementPostings.PostGoodsIssue` using recorded item, quantity, unit, unit cost, warehouse, location, lot, and serial. Material consumption with a stock movement posts opposite receipt through `IStockMovementPostings.PostProductionReturn` using recorded item, movement quantity, unit cost, warehouse, location, lot, and serial. Both use the deterministic Inventory key `production-report-reverse:{reportId}`; Inventory shortages, closed or expired lots, and other rejections propagate without partial changes. Reversal uses recorded output unit costs and does not recompute WIP allocations. Under FIFO, reversing output consumes existing FIFO layers for the output item/stock key and reversing material consumption creates a receipt layer at the recorded consumption cost. Under standard cost, reversal issues and returns record the item standard cost.
- Reversal removes the report's output, scrap, and loss from order totals and reduces material issued and consumed quantities from its lines. Reversing any output of a `completed` order returns the status to `released` and clears completion time. Reversals update version, write `ProductionReportReversal`, audit `production_report_reversed`, set `ETag`, and publish `ProductionReportReversed` with report, reversal, movement references, and updated order state.
- Reversing a report that has no stock movement, such as manual consumption without backflush, appends the reversal and updates consumption without posting stock.
- Same `Idempotency-Key` and identical payload returns the original reversal with HTTP 200 and current order `ETag`; the same key with another payload or reason rejects `MANUFACTURING_IDEMPOTENCY_KEY_REUSED` (409).
- `GET /api/v1/production-orders/{productionOrderId}/reports/reversals` requires `manufacturing.read`, optional `legalEntityId` matching the order (mismatch answers 404), and cursor pagination with default 50, maximum 200, ordered by identifier.

### Material return

- `POST /api/v1/production-orders/{productionOrderId}/material-returns` accepts `{ lines: [{ materialLineId, quantity, uom, lotId?, serialId?, warehouseId?, storageLocationId?, reason? }], reason }`, requires `manufacturing.order.manage`, `If-Match` current order version, and `Idempotency-Key`.
- Order status must be `released`, `in_progress`, `on_hold`, or `completed`; `draft`, `planned`, `cancelled`, and `closed` reject `MANUFACTURING_ORDER_STATE_INVALID`.
- Return reason is required, 1 to 500 characters after trim. Each line requires a material line belonging to the order, a unique material line across lines, positive quantity, and a non-empty unit; unknown material line rejects `PLATFORM_RESOURCE_NOT_FOUND`, duplicates or malformed lines reject `PLATFORM_SETTING_VALUE_INVALID`.
- Quantity converts to item base unit. Cumulative returned quantity must not exceed the unreturned issued quantity of the material line; excess rejects `MANUFACTURING_RETURN_EXCEEDS_ISSUED` (422) with field `lines.{index}.quantity`. Returned material is unused issued material; consumption quantities are not changed by material return.
- Lot-tracked items require a lot that appears on non-reversed consumption records for the material line; missing rejects `INVENTORY_LOT_REQUIRED`, mismatch rejects `INVENTORY_LOT_MISMATCH`. Serial-tracked items require a serial appearing on those records with base quantity 1.000000; missing rejects `INVENTORY_SERIAL_REQUIRED`, mismatch rejects `INVENTORY_SERIAL_MISMATCH`, invalid quantity rejects `INVENTORY_SERIAL_QUANTITY_INVALID`. Supplying lot or serial for untracked items rejects `INVENTORY_LOT_NOT_APPLICABLE` or `INVENTORY_SERIAL_NOT_APPLICABLE`.
- Destination warehouse and location either come from the request, item company default, or entity default warehouse. Destination must belong to order legal entity and be active; failures propagate Inventory location and entity mismatch rejections. Item must be stock-managed for the entity, else `INVENTORY_ITEM_NOT_STOCK_MANAGED`.
- Inventory receipt posts through `IStockMovementPostings.PostProductionReturn` with a deterministic derived key, uses recorded consumption unit cost when available, allocates `material_return` document number, writes `MaterialReturn` and `MaterialReturnLine`, deducts `IssuedQuantity` and recalculates over-consumed quantity, audits `material_returned`, increments order version, sets `ETag`, and publishes `MaterialReturned`. Inventory expiry, closed lot, or other rejection rolls back all Manufacturing changes.
- Same `Idempotency-Key` and identical payload returns the original material return with HTTP 200; the same key with another payload rejects `MANUFACTURING_IDEMPOTENCY_KEY_REUSED` (409).
- `GET /api/v1/production-orders/{productionOrderId}/material-returns` requires `manufacturing.read`, optional `legalEntityId` matching the order (mismatch answers 404), and cursor pagination with default 50, maximum 200, ordered by identifier.

### Production report and scrap history

- `GET /api/v1/production-orders/{productionOrderId}/reports` requires `manufacturing.read` at the order legal entity and tenant isolation, accepts optional `legalEntityId` (mismatch answers 404), and returns cursor-paginated rows ordered by identifier with default limit 50 and limit 1 to 200. Each row carries report identifier, report number, type, operation sequence, work center, started, completed, and rejected quantities, labor and machine minutes, applied rates, movement and consumption values, computed labor, machine, and overhead values, reporter, reported time, creation time, consumption lines, output lines, scrap lines, and reversal state (`reversed`, `reversalId`, `reversalReason`, `reversedAt`, `reversalMovementReference`).
- `GET /api/v1/production-orders/{productionOrderId}/scrap` uses the same scope, optional `legalEntityId` filter, and paging, ordered by identifier, and returns scrap and loss records with record identifier, order identifier, report identifier, report number, report type, operation sequence, item, quantity, kind, reason code, note, reporter, reported time, and creation time. Order, definition, work-center, routing, and report list queries intersect requested legal entities with the caller's permitted entity scope; detail reads require the entity scope.
- Unknown orders, including orders of another tenant, reject `PLATFORM_RESOURCE_NOT_FOUND`. Invalid cursors reject `PLATFORM_CURSOR_INVALID`; invalid limits reject `PLATFORM_PAGE_SIZE_EXCEEDED`.

### Rescheduling

- `POST /api/v1/production-orders/{productionOrderId}/reschedule` body `{ plannedStart, plannedFinish }` requires `manufacturing.order.manage`, `If-Match` version, and status `draft`, `planned`, or `released`. Other statuses reject `MANUFACTURING_ORDER_STATE_INVALID` (409).
- Rescheduling is rejected with `MANUFACTURING_RESCHEDULE_NOT_ALLOWED` (409) once any production report exists or any order operation has started or recorded started, completed, or rejected quantity.
- Planned finish cannot precede planned start. Planned finish cannot precede today's business date in the legal entity time zone unless the caller holds `manufacturing.order.approve`. Date failures reject `MANUFACTURING_RESCHEDULE_DATE_INVALID` (422) with `plannedFinish`.
- Success updates planned dates, shifts each material requirement `requiredDate` by the planned start delta, increments version, audits `rescheduled`, publishes `ProductionOrderRescheduled` with old and new dates and due dates, and returns the order view with `ETag`.

### Work center and definition lifecycle

- Definition deactivation and reactivation require the definition's owning permission (`manufacturing.bom.manage` or `manufacturing.formula.manage`), scoped to the legal entity when set.
- Work-center and calendar/rate writes require `manufacturing.routing.manage` at the work center legal entity and publish `WorkCenterCreated`, `WorkCenterUpdated`, `WorkCenterDeleted`, `WorkCenterDeactivated`, `WorkCenterReactivated`, `WorkCenterCalendarUpdated`, `WorkCenterRateCreated`, `WorkCenterRateUpdated`, or `WorkCenterRateRemoved`.

### Completion

- Complete requires `manufacturing.order.complete`, `If-Match` version, and `in_progress`; `completed` returns HTTP 200; other statuses reject `MANUFACTURING_ORDER_STATE_INVALID`.
- Every routing operation must be `completed`; otherwise rejects `MANUFACTURING_OPERATIONS_INCOMPLETE` listing `operations.{sequence}` with the current status.
- Every material line requires consumed quantity at least required; otherwise `MANUFACTURING_COMPLETION_INCOMPLETE` lists `materials.{lineNumber}.quantity`.
- Expected output is planned quantity for discrete, or planned quantity times planned yield percentage divided by 100 per process line. Received plus scrap or loss must reach expected; otherwise `MANUFACTURING_COMPLETION_INCOMPLETE` lists `outputs.{lineNumber}`.
- Discrete equivalent consumption is planned quantity times consumed divided by required per line. Maximum equivalent consumption above accounted output rejects `MANUFACTURING_SCRAP_REASON_REQUIRED` with the unexplained quantity.
- Quality-held or blocked stock on the order's own output lots or serials rejects `MANUFACTURING_QUALITY_HOLD_OPEN`; other lots do not block.
- Complete stores yield as output quantity divided by planned quantity rounded four decimals, increments version, stores `completed` and completion time, and publishes `ProductionOrderCompleted`.

### Short-close

- `POST /api/v1/production-orders/{productionOrderId}/short-close` with `{ reason }` requires `manufacturing.order.complete`, `If-Match` version, and `in_progress` status; `completed` returns HTTP 200 with the order view and `ETag`; other statuses reject `MANUFACTURING_ORDER_STATE_INVALID`.
- Reason is required, 1 to 500 characters after trim; malformed input rejects `PLATFORM_SETTING_VALUE_INVALID`.
- Short-close requires executed production facts (consumption, output, or a production report); otherwise rejects `MANUFACTURING_ORDER_STATE_INVALID` directing the caller to cancel instead.
- Produced output lots or serials with quality-held or blocked stock reject `MANUFACTURING_QUALITY_HOLD_OPEN`.
- Success releases active reservations in creation-time order, completes non-completed routing operations with completion time, stores `completed` with completion time and yield rounded four decimals (zero when planned quantity is zero), increments version, audits `short_closed`, and publishes `ProductionOrderShortClosed` with reason, released reservation identifiers, quantities, unit, yield, and version.

### Close and costing

- Close requires `manufacturing.order.close`, `If-Match` version, `Idempotency-Key`, and `completed`; `closed` returns HTTP 200; other statuses reject `MANUFACTURING_ORDER_STATE_INVALID`. Before costing, close rejects unfinished operations with `MANUFACTURING_OPERATIONS_INCOMPLETE`, open quality holds or failed/open inspections or blocked/held output stock with `MANUFACTURING_QUALITY_HOLD_OPEN`, and open nonconformances linked to the order or its lots with `MANUFACTURING_OPEN_NONCONFORMANCE` (both 409). Replayed keys return the original order; reuse rejects `MANUFACTURING_IDEMPOTENCY_KEY_REUSED`.
- Material value is `material_issue` movement values plus production report consumption values, rounded four decimals. Labor is labor minutes divided by 60 times labor rate; machine is machine minutes divided by 60 times machine rate. Overhead is overhead percentage divided by 100 times labor plus machine.
- WIP is material plus labor plus machine plus overhead. Output value is production report movement values. Variance is WIP minus output value. Values round four decimals.
- Close posts each production report with positive conversion under `manufacturing.wip_absorption` with key `manufacturing:wip-absorption:{reportId}`. Positive variance posts `manufacturing.wip_variance_loss`; negative posts `manufacturing.wip_variance_gain` with key `manufacturing:ProductionOrder:{orderId}:{orderVersion}`. Under standard cost, output value reflects item standard cost while material issues also record standard cost, so close variance captures conversion and other WIP differences from accumulated WIP.
- Posting uses `IAccountingPosting.Post`. Rejection such as `ACCOUNTING_PERIOD_CLOSED` leaves the order `completed`, stores no posting reference, audits `close_posting_failed`, and rethrows.
- Success stores cost values, variance, and posting reference, increments version, stores `closed` and close time, records the idempotency key, and publishes `ProductionCostFactsReady` and `ProductionOrderClosed`.
- Closed orders expose material, labor, machine, overhead, and WIP cost facts plus per-output allocated values from non-reversed production report outputs. Production report output views expose each line's allocated value. `ProductionCostFactsReady` adds order version, output value, variance, currency, and posting reference. Residual WIP posts at close.

### Rework

- Rework create requires `manufacturing.order.create` at the parent legal entity. Parent must be `in_progress` or `completed`; other statuses reject `MANUFACTURING_ORDER_STATE_INVALID`.
- Parent lot is required and must be a parent output lot; otherwise `MANUFACTURING_REWORK_LOT_INVALID`. Rework quantity is required, positive, and converted to base unit.
- `operationSequences` omitted defaults to all parent sequences. Supplied values must be non-empty, unique parent sequences; otherwise `PLATFORM_SETTING_VALUE_INVALID`.
- `outputLotId` is optional and must differ from parent lot. `definitionRevisionId` defaults to parent; revision and definition must be active for parent output item and scope. Failures use `MANUFACTURING_REWORK_LOT_INVALID` or `MANUFACTURING_REVISION_NOT_ACTIVE`. The revision must be effective on the child planned start; failure rejects `MANUFACTURING_REVISION_NOT_EFFECTIVE` with `definitionRevisionId`.
- Dates default to parent dates; start after finish rejects `MANUFACTURING_RELEASE_VALIDATION_FAILED`. Child starts `draft` with parent model, facility, output item, sequences, and parent-lot requirement; publishes `ProductionOrderCreated`.
- Release materializes selected sequences only and reserves the parent lot; shortage rejects `MANUFACTURING_RELEASE_VALIDATION_FAILED`. Consumption must use parent lot or reject `MANUFACTURING_REWORK_LOT_INVALID`.
- Child output passes consumed parent-lot quantities into Inventory genealogy and records the first new output lot as `outputLotId`. The parent lot reduces only by consumed quantity.

### Nonconformance-driven rework orders

- Manufacturing provides `IReworkProductionOrderCreator.CreateAsync` to Quality. The request carries `legalEntityId`, `outputItemId`, `quantity`, `uom`, planned start and finish dates, optional facility identifier, optional nonconformance identifier, `nonconformanceNumber`, optional reason, and an idempotency key.
- Creation validates the legal entity, active item, positive quantity converted to the item base unit, dates with start on or before finish, and a non-empty idempotency key. The output item requires an active production definition revision effective on the planned start; otherwise the request rejects `MANUFACTURING_BOM_REQUIRED` (422).
- The facility is the supplied active facility of the legal entity, otherwise the selected definition's facility, otherwise the legal entity's first active facility; a missing or mismatched facility rejects `PLATFORM_SETTING_VALUE_INVALID` (422).
- Creation allocates a production order number, creates a `draft` production order for the output item and base quantity with a null material plan, stores `sourceNonconformanceId`/`sourceNonconformanceNumber` and optional cancellation reason text, records an idempotency key under operation `quality_rework_order`, writes audit, and publishes `ProductionOrderCreated` including source nonconformance fields.
- Replaying the same idempotency key with the same request returns the original order identifier and number without creating a duplicate; changed fields reject `MANUFACTURING_IDEMPOTENCY_KEY_REUSED` (409).

### Hold, resume, and cancel

- Hold and resume require `manufacturing.order.manage`, `If-Match` version, and matching status: hold from `released` or `in_progress`; resume from `on_hold`; otherwise `MANUFACTURING_ORDER_STATE_INVALID`.
- Hold stores optional reason up to 500 characters; resume clears it. Both increment version, append audit, and publish `ProductionOrderHeld` or `ProductionOrderResumed`.
- Reporting, material issue, and completion reject while `on_hold` with `MANUFACTURING_ORDER_STATE_INVALID`; cancel remains available without consumption or output.
- Cancel requires `manufacturing.order.cancel`, `If-Match` version, and a 1 to 500 character reason. `cancelled` returns HTTP 200; `completed` or `closed` reject `MANUFACTURING_ORDER_STATE_INVALID`.
- Any production report (including consumption or output) rejects cancel `MANUFACTURING_CANCELLATION_NOT_PERMITTED` (409) and requires the reversal path instead. Active reservations release in creation-time order through Inventory; failure rolls back cancellation.
- Cancel stores `cancelled` and reason, increments version, stores released reservation identifiers, and publishes `ProductionOrderCancelled`.

## Contracts

Published events also reach platform webhooks.

|Contract or event|Direction|Counterpart|Meaning|
|---|---|---|---|
|`ISalesDemandReader.ReadDemand`|Inbound|Sales|Open sales demand for planning.|
|`IProcurementSupplyReader.ReadSupply`|Inbound|Procurement|Open purchase supply for planning.|
|`IStockAvailabilityReader.GetMany`|Inbound|Inventory|Available stock with `LotExpiresAt` for planning, FEFO release selection, and output hold checks.|
|`IItemUnitCostReader.GetMany`|Inbound|Inventory|Effective component unit costs and cost source for revision cost rollup.|
|`IStockAvailabilityReader.Get`|Inbound|Inventory|Held and blocked quantities on output lots or serials.|
|`IStockReservations.ReserveMany`|Inbound|Inventory|Reserve materials at release.|
|`IStockReservations.GetActiveByDemand`|Inbound|Inventory|Active reservations for issue, cancel, planning.|
|`IStockReservations.Release`|Inbound|Inventory|Release reservations on failed release or cancel.|
|`IStockMovementPostings.PostProductionIssue`|Inbound|Inventory|Issue and consume materials.|
|`IStockMovementPostings.PostProductionOutput`|Inbound|Inventory|Receive output with explicit allocated unit cost and genealogy.|
|`IStockMovementPostings.PostGoodsIssue`|Inbound|Inventory|Reverse output stock on report reversal.|
|`IStockMovementPostings.PostProductionReturn`|Inbound|Inventory|Receive returned issued material and reversed production consumption.|
|`ITrackingDirectory.ResolveLot` / `ResolveSerial`|Inbound|Inventory|Resolve or create lots and serials.|
|`IWarehouseDirectory.Resolve` / `FindDefault`|Inbound|Platform|Resolve warehouse and default location.|
|`IInventorySettingsReader.Get`|Inbound|Inventory|Read reservation expiry days.|
|`IInspectionGate.RequiresInspection`|Inbound|Quality|Output quality check from the active inspection plan; production output requires inspection when an active `production_output` plan exists.|
|`IManufacturingQualityGate.FindOpenAsync`|Inbound|Quality|Open, pending, in-progress, or failed inspections and open nonconformances for the order/lots; blocks production start and order close.|
|`IAttachmentEntityValidator`|Inbound|Platform|Resolves `manufacturing.production_order` and `manufacturing.production_report` attachments to the owning legal entity.|
|`IAccountingPosting.Post`|Inbound|Accounting|Post WIP absorption and variance.|
|`IPurchaseRequisitionSuggester.Suggest`|Inbound|Procurement|Suggest requisitions for purchase planned orders.|
|`IItemCatalog`|Inbound|Master Data|Read items, tracking, stock management, settings.|
|`IUomConverter.Convert`|Inbound|Master Data|Convert quantities to base units.|
|`ILegalEntityDirectory` / `IFacilityDirectory` / `IDepartmentDirectory`|Inbound|Platform|Validate legal entities, facilities, departments.|
|`IDocumentNumbering.Allocate`|Inbound|Platform|Allocate production order and material return numbers.|
|`IScopeAuthorizer` / `IAuditTrail` / `IMembershipDirectory`|Inbound|Platform|Scope checks, audit, scheduled membership.|
|`IReserveDemandSource`|Outbound|Inventory|Released and in-progress orders as reservable demand.|
|`IReworkProductionOrderCreator.CreateAsync`|Outbound|Quality|Creates a draft rework production order for a nonconformance with planned dates, facility, source link, and idempotency key.|
|`IWipControlFactsReader.GetWipValue`|Outbound|Accounting|Open-order WIP value for period close.|
|`IOpenScopeTransactionReader.FindOpenAsync`|Outbound|Platform|Open orders and plans for scope checks.|
|`ProductionDefinitionCreated`|Published|Reporting|Definition with code, item, entity, model.|
|`ProductionDefinitionRevisionCreated`|Published|Reporting|Draft revision with line and operation counts.|
|`ProductionDefinitionRevisionUpdated`|Published|Reporting|Updated draft revision and version.|
|`ProductionDefinitionRevisionActivated`|Published|Reporting|Active revision, previous revision, definition version.|
|`ProductionDefinitionUpdated`|Published|Reporting|Updated code/name and version.|
|`ProductionDefinitionDeactivated`|Published|Reporting|Inactive definition status and version.|
|`ProductionDefinitionReactivated`|Published|Reporting|Active definition status and version.|
|`ProductionOrderRescheduled`|Published|Reporting|Old/new planned dates, version, material requirement due dates.|
|`WorkCenterCreated` / `WorkCenterUpdated` / `WorkCenterDeleted`|Published|Reporting|Work-center identity, scope, and version.|
|`WorkCenterDeactivated` / `WorkCenterReactivated`|Published|Reporting|Work-center status transition and version.|
|`WorkCenterCalendarUpdated`|Published|Reporting|Calendar change and work-center version.|
|`WorkCenterRateCreated` / `WorkCenterRateUpdated` / `WorkCenterRateRemoved`|Published|Reporting|Rate version values and work-center version.|
|`MaterialPlanCompleted`|Published|Reporting|Plan, planned orders, counts, warnings, pegs.|
|`PurchaseRequisitionSuggested`|Published|Reporting|Purchase order, plan, item, quantity, need date, source demand.|
|`ProductionOrderCreated`|Published|Reporting|Draft order with item, quantity, revisions, rework links, and optional source nonconformance identifier/number.|
|`ProductionOrderPlanned`|Published|Reporting|Planned order with revisions and version.|
|`ProductionOrderReleased`|Published|Reporting|Released order with revisions, requirements, reservations, operations.|
|`ProductionOrderCompleted`|Published|Reporting|Completed order with output, scrap, loss, yield.|
|`ProductionOrderShortClosed`|Published|Reporting|Short-closed order with reason, released reservations, quantities, unit, yield, version.|
|`ProductionOrderClosed`|Published|Reporting|Closed order with WIP, variance, posting reference.|
|`ProductionOrderCancelled`|Published|Reporting|Cancelled order with reason, released reservations.|
|`ProductionOrderHeld`|Published|Reporting|Held order with previous status, reason, version.|
|`ProductionOrderResumed`|Published|Reporting|Resumed order with previous status, version.|
|`ProductionReportRecorded`|Published|Reporting|Report with progress, applied rates, consumption, output, scrap.|
|`ProductionReportReversed`|Published|Reporting|Report, reversal, movement references, and updated order state.|
|`MaterialReturned`|Published|Reporting|Returned material lines, movement reference, value, and order version.|
|`MaterialConsumed`|Published|Reporting|Consumed lines with quantities, lots, over-consumption, valuation.|
|`ProductionOutputRecorded`|Published|Reporting|Output posting with items, lots, serials, quantities, statuses.|
|`ScrapRecorded`|Published|Reporting|Scrap and loss records with item, quantity, kind, reason, operation.|
|`ProductionCostFactsReady`|Published|Reporting|Cost facts, output value, variance, posting reference.|
