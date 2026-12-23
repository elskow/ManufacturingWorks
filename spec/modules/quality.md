# Quality

## Scope

Quality Management owns inspection plans, revisions, characteristics, inspections, results, certificates of analysis, nonconformances, the tenant quality reason code catalog, dispositions, corrective actions, measuring equipment, and calibration records. It provides `IInspectionGate` to Inventory for goods-receipt, production-output, and sales-return posting and `IQualityReferenceReader` for disposition verification. Quality requests stock-status changes only through Inventory `IStockStatusApplier.ApplyDisposition`. Quality must not own stock quantity, stock status, valuation, supplier scoring, cost posting, or customer claim settlement. OpenAPI tag: `Quality`.

## Domain model

### Aggregates

- **Inspection plan** (`InspectionPlan`): tenant, legal entity, item, source type (`goods_receipt`, `production_output`, `sales_return`), `planNumber`, status, `currentRevisionId`, revisions, `currentRevisionPinned`, version.
- **Plan revision** (`InspectionPlanRevision`): revision number, sampling rule (1–128 characters descriptive text), optional sample size (1–10000), ordered characteristics, activation timestamp, version.
- **Characteristic** (`InspectionCharacteristic`): line, uppercase code, type, unit, limits, precision.
- **Inspection** (`Inspection`): number, plan, pinned revision, source type, `sourceEventId`, source document, optional `reinspectionOfInspectionId`, lot, quantity, `sampleCount` (default 1, copied from the pinned revision at opening), `releasedQuantity`, status, inspector, timestamps, results, version.
- **Result** (`InspectionResult`): characteristic code, sample number (default 1), measured value, unit, observation (max 512 characters), pass flag, recorder, timestamp, optional measuring equipment.
- **Result amendment** (`InspectionResultAmendment`): tenant, inspection, result, reason (max 500 characters), previous measured value/observation/pass flag, new measured value/observation/pass flag, amending user, amended timestamp. Amendments are append-only.
- **Certificate of analysis** (`CertificateOfAnalysis`): tenant, legal entity, nullable COA number assigned on issue, inspection, lot, item, status (`draft`, `issued`, `voided`), issue timestamp/user, void timestamp/reason, JSON snapshot (refreshed on issue and not changed afterward), version, created timestamp. The snapshot carries legal entity name, item code/name, lot code, inspection number, each sample result with sample number, characteristic code/type/unit/limits/measured value/observation/pass flag, and measuring equipment codes.
- **Nonconformance** (`Nonconformance`): number, item, legal entity, inspection, characteristic, sample number (default 1), lot, `quantityAffected`, `remainingQuantity`, unit, reason code, severity (`minor`, `major`, `critical`), source type (`incoming`, `in_process`, `final`, `customer`, `audit`, `other`), optional supplier id, purchase order id, purchase order number snapshot, supplier code/name snapshots, optional owner, due date, containment (max 1024 characters), detected and closed timestamps, correction reason, successor, void reason (max 512 characters), voided timestamp, status, version.
- **Reason code** (`QualityReasonCode`): tenant code (max 48 characters), description (max 256 characters), active flag, version.
- **Disposition** (`Disposition`): nonconformance, inspection, decision, target status, quantity, unit, decider, timestamp, reversal timestamp, movement references, optional `reworkProductionOrderId` and `reworkProductionOrderNumber`.
- **Corrective action** (`CorrectiveAction`): number, legal entity, owner, due date, status, root cause, action taken, verification note, linked nonconformances, closed timestamp, version.
- **Measuring equipment** (`MeasurementEquipment`): tenant, legal entity, uppercase code unique per tenant and legal entity, name, optional serial number and location, status (`active`, `in_calibration`, `out_of_service`, `retired`), calibration interval days (1–36500), optional last-calibrated and next-calibration-due timestamps, version, created/updated timestamps.
- **Calibration record** (`CalibrationRecord`): tenant, equipment, performed timestamp, performing user, result (`passed`, `failed`, `adjusted`), optional certificate reference, optional notes, optional next-due timestamp, version, created timestamp. Records are append-only and never updated or deleted.

### States

- **Inspection plan**: `active` to `inactive`. A plan starts active. No reactivation operation exists; a new plan can cover the same scope.
- **Inspection**: `pending` to `in_progress` to `passed` or `failed`. A one-characteristic single-sample inspection completes on its first result; a sampled inspection completes only when every characteristic has a result for every sample. Completed inspections remain open to result amendment while unreleased. A re-inspection creates a new independent inspection linked to the original; the original stays unchanged.
- **Certificate of analysis**: `draft` to `issued` or `voided`; `issued` to `voided`; `voided` is terminal.
- **Nonconformance**: `open` to `closed`. Full disposition, correction, or void closes it. A voided nonconformance is closed with a void reason and voided timestamp. It is never deleted.
- **Corrective action**: `open` to `closed`. A closed action must not change or close again.
- **Decision targets**: `accept` targets `available`; `reject`, `rework`, and `return_to_supplier` target `blocked`; `scrap` targets `scrap`; `reverse_release` targets `quality_hold`.
- **Measuring equipment**: starts `active`, may move among `active`, `in_calibration`, `out_of_service`, and `retired` through versioned updates, a failed calibration moves it to `out_of_service` unless a quality manager supplies `returnToService`, and a passed or adjusted calibration returns `out_of_service` or `in_calibration` equipment to `active`. Retired equipment cannot be calibrated.

### Invariants

- Inspections must pin the current plan revision at opening and read characteristics from it.
- At most one active plan must exist per tenant, legal entity, item, and source type.
- At most one root inspection (`reinspectionOfInspectionId` null) must exist per tenant, source type, and `sourceEventId`. A re-inspection may reuse the source and stores the original inspection identifier.
- An inspection must have at most one result per characteristic and sample number, and automatic failure nonconformances are unique per inspection, characteristic, and sample.
- No inspection must complete without one result per required characteristic for every sample number from 1 through `sampleCount`.
- An inspection passes only when every characteristic result on every sample passes.
- Active release quantities must not exceed inspected quantity in base units. `releasedQuantity` equals their sum.
- Applied dispositions are immutable. Reversal marks the latest active release and adds a `reverse_release` disposition.
- Quality stores no stock quantity, stock status, or valuation. Direct stock write attempts must return `QUALITY_STOCK_WRITE_FORBIDDEN` and change zero records.
- Nonconformances are never deleted. Pinned and superseded plan revisions never change.
- A nonconformance supplier must be an active supplier partner of the tenant. When a purchase order is attached, it must belong to the same tenant and legal entity and its supplier must match the nonconformance supplier.
- Measuring equipment codes are unique per tenant and legal entity. Calibration records are append-only.
- Inspection results that reference measuring equipment must use equipment of the same tenant and legal entity in an active or in-calibration status with a completed calibration covering the observation timestamp, otherwise record with `QUALITY_EQUIPMENT_CALIBRATION_EXPIRED` (422).
- Certificate numbers are unique per tenant and legal entity when assigned. At most one non-voided certificate exists per tenant, inspection, and lot.
- A certificate can be issued only from draft while its inspection remains `passed` with every expected characteristic passed. Issue allocates a `COA` number and refreshes the snapshot.

## Workflows

### Define and revise an inspection plan

1. Quality engineer → `POST /api/v1/inspection-plans` with optional `sampleSize` → plan active with revision 1.
2. Quality engineer → `POST /api/v1/inspection-plans/{inspectionPlanId}/revisions` with `If-Match` and optional `sampleSize` → next revision current.
3. Quality engineer → `PUT /api/v1/inspection-plans/{inspectionPlanId}/revisions/{revisionId}` with `If-Match` → unpinned current revision replaced.
4. Quality engineer → `POST /api/v1/inspection-plans/{inspectionPlanId}/deactivate` with `If-Match` → plan inactive.

### Open an inspection for a held receipt, production output, or sales return

1. Quality inspector → `GET /api/v1/inspections/source-events` → quality-held source events with existing inspection references.
2. Quality inspector → `POST /api/v1/inspections` with event identifier → active plan resolved, current revision pinned, `sampleCount` copied from the revision (or 1 when null), inspection `pending`.
3. System → publishes `InspectionOpened`.
4. For a non-UUID legacy reference, the inspector supplies source document, owned lot, and positive quantity with unit.

### Gate and auto-open inspections for a production output

1. Inventory → production-output posting calls `RequiresInspection` for the item, legal entity, and `production_output`.
2. With an active `production_output` plan, the gate returns required; Inventory posts each output ledger entry as `quality_hold` and calls `OpenInspection` once per positive quality-held entry.
3. Quality → opens one `pending` inspection per held output ledger entry with the pinned plan revision and publishes `InspectionOpened`.
4. Without an active `production_output` plan, Inventory posts output as `available` and opens no inspection; the output source event reader lists only held entries, so no production-output event appears until a plan holds output.

### Record inspection results

1. Quality inspector → `POST /api/v1/inspections/{inspectionId}/results` with `If-Match` and optional `sampleNumber` (default 1) → result validated against the pinned characteristic and sample range.
2. System → stores result for the characteristic and sample. Status becomes `in_progress`, or `passed` or `failed` when every characteristic has a result for every sample.
3. Failed result → system creates one open nonconformance for the characteristic and sample with reason code `CHARACTERISTIC_FAILED` if none exists and publishes `NonconformanceRecorded`.
4. System → publishes `InspectionResultRecorded` while open, or `InspectionCompleted` on completion.

### Amend a completed inspection result and re-inspect

1. Quality inspector → `POST /api/v1/inspections/{inspectionId}/results/{resultId}/amend` with `If-Match` and `{ reason, measuredValue?, observation?, inspectedAt? }` → completed inspection allowed while no quantity remains released.
2. System → recomputes numeric pass from pinned limits, appends an amendment row, updates inspection pass/fail status, opens a missing nonconformance for a new failure, leaves any existing nonconformance open for a change to pass with an audit note, writes audit, and publishes `InspectionResultAmended`.
3. Quality inspector → `POST /api/v1/inspections/{inspectionId}/reinspect` on a completed inspection → new pending inspection for the same item, source, lot, and quantity using the active plan revision, linked to the original; publishes `InspectionOpened`.
4. UI → inspection detail and history show the amendment trail, re-inspect action, and links between original and re-inspection.

### Issue certificates of analysis

1. Quality manager -> `POST /api/v1/inspections/{inspectionId}/certificates` with an optional `lotId` -> draft certificate created from a passed, complete inspection when no active certificate exists for the inspection and lot.
2. System -> snapshots legal entity, item, lot, inspection, characteristic/result, and equipment details; status `draft`.
3. Quality manager -> `POST /api/v1/quality/certificates/{certificateId}/issue` with `If-Match` -> `COA` number allocated from the Quality `certificate_of_analysis` series, snapshot refreshed, status `issued`; `CertificateOfAnalysisIssued` published.
4. Quality manager -> `POST /api/v1/quality/certificates/{certificateId}/void` with `If-Match` and a reason -> status `voided`, reason and timestamp stored.
5. Quality user -> `GET /api/v1/quality/certificates/{certificateId}/document` -> printable HTML document built from the stored snapshot.

### Manage measuring equipment and calibrations

1. Quality manager or inspector → `POST /api/v1/quality/equipment` with code, name, legal entity, optional serial number and location, and calibration interval days → equipment starts `active` at version 1; `EquipmentStatusChanged` published.
2. Quality manager or inspector → `PUT /api/v1/quality/equipment/{equipmentId}` with `If-Match` → name, location, interval days, or status updated; `EquipmentStatusChanged` published when status changes.
3. Quality manager or inspector → `POST /api/v1/quality/equipment/{equipmentId}/calibrations` with `If-Match` and result → append a calibration record; succeeded calibration updates equipment last-calibrated and next-due timestamps; failed calibration moves equipment to `out_of_service` unless a quality manager supplies `returnToService`.
4. Quality auditor → `GET /api/v1/quality/equipment` and `GET /api/v1/quality/equipment/{equipmentId}/calibrations` → equipment and calibration history with paging.

### Record, correct, or void a nonconformance

1. Quality inspector → `POST /api/v1/nonconformances` → open nonconformance created; `NonconformanceRecorded` published.
2. System → resolves lot, validates ownership and reason code, stores `detectedAt` in UTC.
3. Quality inspector → `POST /api/v1/nonconformances/{nonconformanceId}/correct` with `If-Match` → original closed with correction reason and successor; `NonconformanceCorrected` published.
4. Quality inspector → `POST /api/v1/nonconformances/{nonconformanceId}/void` with `If-Match` and a reason → original closed with remaining quantity zero, void reason, and voided timestamp; `NonconformanceVoided` published. The row is retained.

### Decide a disposition

1. Quality manager → selects decision, quantity, target status, optional inspection, and optional `reworkProductionOrder` object with planned dates/facility → request validated.
2. System → verifies remaining quantity, lot, inspection link, and quality-held stock → allocates lines.
3. For a `rework` disposition with `reworkProductionOrder`, Quality validates dates and calls `IReworkProductionOrderCreator` in Manufacturing with the same derived idempotency key; the order is created for the nonconformance item and disposition quantity and linked to the nonconformance.
4. System → calls Inventory `ApplyDisposition` → Inventory applies valid transitions.
5. System → stores disposition (including rework order identifier/number when created), reduces remaining quantity, closes nonconformance at zero, and publishes `DispositionDecided`.

### Open and close a corrective action

1. Quality manager → `POST /api/v1/corrective-actions` → open action linked to nonconformances; `CorrectiveActionOpened` published.
2. Quality manager → `PUT /api/v1/corrective-actions/{correctiveActionId}` with `If-Match` → fields updated; `CorrectiveActionUpdated` published on change.
3. Quality manager → `POST` or `DELETE /api/v1/corrective-actions/{correctiveActionId}/nonconformances` with `If-Match` → open nonconformance links added or removed; `CorrectiveActionUpdated` published on change.
4. Quality manager → `POST /api/v1/corrective-actions/{correctiveActionId}/close` with `If-Match` → action closed; `CorrectiveActionClosed` published.

### Query and export inspection history

1. Auditor → `GET /api/v1/inspections/history` → authorized rows with revision, results, result amendments, nonconformances, dispositions, corrective actions, and re-inspection link.
2. Auditor → `GET /api/v1/inspections/history/export` → CSV with the same columns and filters.

### Release and reverse an inspection release

1. Quality manager → `POST /api/v1/inspections/{inspectionId}/release` with idempotency key → passed inspection releases held stock to `available`; `InspectionReleased` published.
2. Quality manager → `POST /api/v1/inspections/{inspectionId}/release/reverse` with idempotency key → latest active release returns to `quality_hold`; `InspectionReleaseReversed` published.

## Rules

### Inspection plans and revisions

- Plan management requires `quality.plan.manage` at the legal entity.
- The system must reject source types outside `goods_receipt`, `production_output`, and `sales_return` with `QUALITY_PLAN_SOURCE_INVALID`.
- A plan must have a sampling rule of 1–128 characters descriptive text. A missing rule must return `QUALITY_PLAN_SAMPLING_REQUIRED`.
- `sampleSize` is optional. When supplied it must be between 1 and 10000; any other value returns `QUALITY_PLAN_SAMPLE_SIZE_INVALID` (422). Null preserves one-sample behavior.
- A plan must have at least one characteristic. Zero characteristics must return `QUALITY_PLAN_CHARACTERISTIC_REQUIRED`.
- Characteristic codes must be nonblank, at most 32 characters, uppercased, and unique per revision. Duplicates must return `QUALITY_PLAN_CHARACTERISTIC_REQUIRED`.
- Characteristic type defaults to `numeric`. Other values are `attribute` and `visual`. Invalid types must return `QUALITY_PLAN_CHARACTERISTIC_REQUIRED`.
- Numeric characteristics require a unit of 1–16 characters and numeric lower and upper limits with `lowerLimit <= upperLimit`. Missing values must return `QUALITY_PLAN_CHARACTERISTIC_REQUIRED`.
- Numeric precision must be 0–6. Invalid precision must return `QUALITY_MEASUREMENT_INVALID`. Limits round to 6 decimal places.
- `attribute` and `visual` characteristics reject numeric limits with `QUALITY_PLAN_CHARACTERISTIC_REQUIRED`. They allow an optional unit of at most 16 characters and store precision 0.
- Creating a plan with another active plan for the same item, source type, and legal entity must return `QUALITY_PLAN_CONFLICT`.
- Plan creation requires an active legal entity and item (`QUALITY_LEGAL_ENTITY_INACTIVE`, `QUALITY_ITEM_INACTIVE`).
- Item company settings in the legal entity are required for plans, inspections, and nonconformances. Missing settings must fail with `MASTERDATA_ITEM_SETTINGS_MISSING`.
- Plan creation must allocate a plan number, store revision 1 with `activatedAt`, and publish `InspectionPlanCreated`.
- Revision creation requires an active plan and `If-Match`. An inactive plan must return `QUALITY_PLAN_NOT_ACTIVE`.
- Revision creation on an active plan stores revision 2 while revision 1 stays readable. It allocates the next revision number, sets `currentRevisionId`, increments plan version, and publishes `InspectionPlanRevisionCreated`.
- Revision editing requires the active plan, `If-Match`, the current revision, and no inspection referencing it. A pinned or superseded revision must return `QUALITY_PLAN_REVISION_LOCKED`.
- Revision creation, revision editing, and deactivation require `If-Match`. A stale version must return `PLATFORM_CONCURRENCY_CONFLICT` with the current version; a missing header must return `PLATFORM_PRECONDITION_REQUIRED`.
- Revision editing replaces characteristics, increments revision and plan versions, and publishes `InspectionPlanRevisionUpdated`. New revisions never change earlier inspections or pinned revisions.
- Deactivation sets status `inactive`, increments version, and publishes `InspectionPlanDeactivated`. Deactivating an already inactive plan at its current version returns it unchanged.
- Deactivation while any pending or in-progress inspection references the plan returns `QUALITY_PLAN_IN_USE` (409).
- The plan view reports `status`, `currentRevisionId`, `revisions` with each revision's `sampleSize`, `currentRevisionPinned`, and `version`. `currentRevisionPinned` is true when any inspection references the current revision.
- Listing plans requires `quality.read` and accepts filters `legalEntityId`, `itemId`, and `sourceType`. Unknown source types return `QUALITY_PLAN_SOURCE_INVALID`.

### Inspection gate

- `IInspectionGate.RequiresInspection(itemId, sourceType, legalEntityId)` returns true with the matching plan identifier and current revision identifier when an active plan matches the item, source type, legal entity, and tenant.
- It returns false with null identifiers when no active plan matches. Inactive plans never satisfy the gate.
- The gate applies to `goods_receipt`, `production_output`, and `sales_return` sources. A true answer holds posted quantity as `quality_hold`.
- Inventory must use only this gate for goods-receipt, production-output, and sales-return receipt posting.
- Gate failure during posting must return `INVENTORY_QUALITY_GATE_UNAVAILABLE`.
- `IInspectionGate.OpenInspection` returns the existing inspection identifier for an existing source type and reference, returns a newly opened inspection identifier when the matching plan is active, and returns null without an active plan.
- Inventory calls `OpenInspection` during goods-receipt, production-output, and sales-return posting for each positive quality-held ledger entry.
- Production-output quality-held ledger entries use Inventory source module `Manufacturing` and source type `production_order`; the quality source-event reader lists these entries for `production_output` and resolves each event by ledger entry identifier.

### Inspection opening and source events

- Opening requires `quality.inspection.record` at the legal entity and an active legal entity and item.
- `sourceEventId` must be nonblank and at most 128 characters. A non-UUID value is a legacy or offline reference.
- `GET /api/v1/inspections/source-events` requires `quality.read` at the legal entity and legal entity, item, and source type parameters.
- The picker returns up to 200 positive quality-held ledger entries, newest first. Entries carry source document, document number, item, lot, lot code, base quantity, timestamp, and existing inspection reference.
- Source mapping is `goods_receipt` to Procurement `goods_receipt`, `production_output` to Manufacturing `production_order`, and `sales_return` to Sales `sales_return`.
- A UUID `sourceEventId` must resolve through `IQualitySourceEventReader.Find` to a quality-held event for the same legal entity, item, and source type. Missing events return `QUALITY_SOURCE_INVALID`.
- Supplied source document, lot, quantity, or unit differing from the resolved event must return `QUALITY_SOURCE_INVALID`. The event supplies these values and the stored reference becomes the event GUID.
- A legacy reference requires `sourceDocumentId` and `lotId`. Missing values return `QUALITY_SOURCE_INVALID`.
- A legacy lot must be owned by the item and legal entity. Otherwise return `QUALITY_SOURCE_INVALID`.
- Every inspection requires a positive quantity and unit of 1–16 characters. Missing, non-positive, or blank-unit values return `QUALITY_QUANTITY_INVALID`. Quantities round to 6 decimals and are at least 0.000001.
- Source event identity is unique per `(tenant, sourceType, sourceEventId)`. Replaying the same source event returns the existing inspection view with the current version and creates no second inspection.
- Reusing a source event identifier with a different item, legal entity, plan, source document, lot, quantity, or unit returns `QUALITY_DUPLICATE_INSPECTION` (409). The same reference under another source type is allowed.
- Opening processes the source event and inspection creation in one transaction. A concurrent unique violation returns the existing inspection for the source event when one is present.
- A supplied lot is checked through `ILotContextReader` for the item and legal entity and must hold at least the inspected quantity. Missing or insufficient lot stock returns `QUALITY_SOURCE_INVALID`.
- Plan resolution uses supplied `inspectionPlanId` or the active plan for the scope. A missing supplied plan returns 404; an inactive plan returns `QUALITY_PLAN_NOT_ACTIVE`; a scope mismatch returns `QUALITY_PLAN_CONFLICT`.
- Opening pins the current revision, requires at least one characteristic, copies `sampleCount` from the pinned revision (`sampleSize`, or 1 when null), stores status `pending`, and allocates an inspection number.

### Inspection results and pass/fail

- Recording requires `quality.inspection.record` at the inspection legal entity and `If-Match` with the inspection version. Each accepted result increments the inspection version.
- Results can be recorded only while the inspection is `pending` or `in_progress`. A completed inspection returns `QUALITY_INSPECTION_CLOSED` and is never reopened.
- `sampleNumber` defaults to 1 and must be between 1 and `sampleCount`. A sample outside that range returns `QUALITY_SAMPLE_NOT_FOUND` (404).
- Replaying the immediately preceding version with the identical characteristic, sample number, value, unit, observation, pass outcome, and equipment returns the stored result view with the current inspection version and writes nothing. A different payload for that version returns a concurrency conflict.
- The characteristic code must belong to the pinned revision. Unknown codes return `QUALITY_CHARACTERISTIC_NOT_FOUND`.
- A second result for the same `(inspection, characteristic, sample)` returns `QUALITY_RESULT_ALREADY_RECORDED` (409) and never overwrites the stored result.
- Observations are optional for numeric results and at most 512 characters. Longer text returns `PLATFORM_SETTING_VALUE_INVALID`.
- The unit defaults to the characteristic unit. A different unit returns `QUALITY_MEASUREMENT_INVALID`.
- Numeric results accept a measured value with optional observation, or an observation alone.
- A result with neither value nor observation returns `QUALITY_RESULT_VALUE_REQUIRED`.
- A measured value with more decimal places than precision returns `QUALITY_MEASUREMENT_INVALID`. Trailing zeros do not count.
- A measured value must parse as decimal and rounds to precision away from zero.
- A numeric result passes when the rounded value is within the lower and upper limits inclusive. Otherwise it fails.
- A request with `passed: false` fails the result even within limits.
- `attribute` and `visual` characteristics require an observation and reject a measured value with `QUALITY_MEASUREMENT_INVALID`.
- `attribute` and `visual` results fail when request `passed` is false.
- Results store characteristic code, value, unit, observation, pass flag, recorder, and timestamp.
- An optional `equipmentId` on a result must resolve in the tenant to same-legal-entity equipment in `active` or `in_calibration` status with at least one completed calibration and `NextCalibrationDueAt` either absent or not before the result timestamp. Any mismatch, unusable status, missing calibration, or overdue due date returns `QUALITY_EQUIPMENT_CALIBRATION_EXPIRED` (422). Result views include the equipment identifier and code.
- Status becomes `in_progress` after partial results, `passed` when every characteristic result on every sample passes, and `failed` when any fails. Completion requires one result for every `(characteristic, sampleNumber)` pair.
- A failed result opens one `open` nonconformance for the `(inspection, characteristic, sample)` when none exists, protected by the unique nonconformance guard. It links inspection, lot, failed characteristic, and sample number.
- That automatic nonconformance uses quantity affected equal to inspection quantity (or 1 when null), inspection unit, and reason code `CHARACTERISTIC_FAILED`.
- It starts `open` with remaining equal to affected quantity and publishes `NonconformanceRecorded`.
- Each failed characteristic on the same inspection and sample opens its own nonconformance when no nonconformance exists for that characteristic and sample.
- `InspectionCompleted` payload includes status, `failedCharacteristicCodes`, inspector, sample count, and completion timestamp.
- Inspection views expose `releasedQuantity` in base units, `sampleCount`, results with `sampleNumber`, and `samples` grouped by sample number with `expectedCount`, `completed`, `passed`, and per-sample results. `releasedAt` appears only when fully released.

### Result amendments and re-inspection

- `POST /api/v1/inspections/{inspectionId}/results/{resultId}/amend` requires `quality.inspection.record` at the legal entity, `If-Match` with the inspection version, and body `{ reason, measuredValue?, observation?, inspectedAt? }`.
- Only a completed inspection (`passed` or `failed`) can be amended; other statuses return `QUALITY_AMENDMENT_NOT_ALLOWED` (409).
- An inspection with `releasedQuantity > 0` cannot be amended until its release is reversed; otherwise return `QUALITY_AMENDMENT_NOT_ALLOWED` (409).
- `reason` is required (1–500 characters); missing text returns `QUALITY_AMENDMENT_REASON_REQUIRED` (422). `inspectedAt`, when supplied, must be a valid timestamp and replaces the result's recorded timestamp.
- Numeric characteristics recompute pass from the pinned revision lower/upper limits with the existing precision and rounding rules; invalid values use `QUALITY_MEASUREMENT_INVALID`, and observations remain optional up to 512 characters. Non-numeric characteristics require an observation and preserve their prior pass outcome when no outcome field is supplied.
- The result updates to the new measured value/observation/pass flag, the previous and new values are appended to `InspectionResultAmendment`, the inspection version increments, and the inspection status recomputes to `failed` if any result fails, otherwise `passed`.
- An amendment to a failed result opens the missing nonconformance for the `(inspection, characteristic, sample)` when none exists, with the same uniqueness guard and `NonconformanceRecorded` event as record-result. Changing a failed result to passed leaves an existing nonconformance open and appends an audit note; it is never auto-closed.
- Amendments append an audit entry, publish `InspectionResultAmended`, and appear in inspection views (`amendments`) and history/CSV export.
- `POST /api/v1/inspections/{inspectionId}/reinspect` requires `quality.inspection.record` at the legal entity and a completed original inspection; pending or in-progress originals, or an original with an already open re-inspection, return `QUALITY_REINSPECTION_NOT_ALLOWED` (409).
- A re-inspection copies the original legal entity, item, lot, source type, source event/document, and quantity; it uses the original pinned revision when that revision is still the plan's current revision, otherwise the plan's current revision. An inactive plan or an item/entity/source scope mismatch rejects with `QUALITY_PLAN_NOT_ACTIVE`, `QUALITY_REINSPECTION_SCOPE_INVALID` (422), or `QUALITY_PLAN_CHARACTERISTIC_REQUIRED`.
- The new inspection starts `pending`, stores `reinspectionOfInspectionId` pointing at the original, allocates a new inspection number, publishes `InspectionOpened`, and returns `201` with `ETag` and the inspection view. The original is never updated.
- Manufacturing and inventory quality gates treat the latest non-voided inspection in each re-inspection chain as the effective inspection, so a passed re-inspection satisfies the requirement while failed originals remain in history and open nonconformances still block close until dispositioned.
- Inspection views and history expose `reinspectionOfInspectionId` and the amendment trail; the UI shows re-inspect actions and links between related inspections.

### Nonconformances

- Recording requires `quality.nonconformance.record` at the legal entity and an active legal entity and item.
- At least one inspection or lot reference is required. Missing both returns `QUALITY_NONCONFORMANCE_SOURCE_REQUIRED`.
- A referenced inspection must match item and legal entity. Otherwise return `QUALITY_NONCONFORMANCE_SOURCE_REQUIRED`.
- An omitted `lotId` inherits the inspection lot. A different supplied lot returns `QUALITY_SOURCE_INVALID`.
- The effective lot must be owned by the item and legal entity. Otherwise return `QUALITY_SOURCE_INVALID`.
- `characteristicId` requires an inspection and must identify a characteristic of the inspection's pinned plan revision. Otherwise return `QUALITY_NONCONFORMANCE_SOURCE_REQUIRED` or `QUALITY_SOURCE_INVALID`.
- `quantityAffected` must be positive, rounded to 6 decimals, at least 0.000001, with a unit of 1–16 characters. Otherwise return `QUALITY_QUANTITY_INVALID`.
- Reason codes must be nonblank, at most 48 characters, and use only letters, digits, `_`, `-`, and `.`. `QUALITY_REASON_CODE_INVALID` applies to invalid or inactive codes. Codes store uppercase.
- `severity` defaults to `major` and accepts `minor`, `major`, or `critical`. Invalid values return `PLATFORM_SETTING_VALUE_INVALID`.
- `sourceType` defaults to `other` and accepts `incoming`, `in_process`, `final`, `customer`, `audit`, or `other`. Invalid values return `PLATFORM_SETTING_VALUE_INVALID`.
- `ownerId` is optional; an empty identifier stores null. `dueDate` is optional; a supplied default date stores null. `containment` is optional text of at most 1024 characters; blank text stores null.
- `detectedAt` must be present and non-default. Otherwise return `QUALITY_DETECTED_AT_INVALID`. Timestamps store unchanged in UTC.
- Creation allocates a number, stores `open` with remaining equal to affected quantity, severity, source type, optional owner, due date, and containment, and publishes `NonconformanceRecorded`.
- Automatic inspection-failure nonconformances use severity `major` and source type `other`.
- Creation accepts optional `supplierId` and `purchaseOrderId`. A supplier must exist and be an active supplier for the tenant; otherwise return 404 or `QUALITY_SUPPLIER_INVALID` (422). A purchase order resolves through `IPurchaseOrderReferenceReader`; a missing order returns 404 and an order in another legal entity returns `QUALITY_PURCHASE_ORDER_MISMATCH` (422). When `supplierId` is omitted and `purchaseOrderId` is supplied, the supplier is derived from the order. When both are supplied and do not match, return `QUALITY_SUPPLIER_MISMATCH` (422).
- When a linked inspection has source type `goods_receipt`, a creation with no supplier or purchase order resolves the purchase order from the inspection source document through `IPurchaseOrderReferenceReader`, captures the order supplier and number, and snapshots the partner code and name. Automatic failed-inspection nonconformances use the same attribution rule.
- Creation stores supplier code/name and purchase order number snapshots resolved at capture time. Later partner or purchase-order master data changes do not rewrite stored snapshots.
- A single fetch using `GET /api/v1/nonconformances/{nonconformanceId}` requires `quality.read` at the nonconformance legal entity and returns the nonconformance view with dispositions and version metadata.
- `PUT` and `PATCH /api/v1/nonconformances/{nonconformanceId}` accept `severity`, `ownerId`, `dueDate`, `containment`, and optional `supplierId` and `purchaseOrderId` for an open nonconformance, require `quality.nonconformance.record` at the legal entity and `If-Match`, and return the updated view with `ETag`. Null fields keep the stored value; an empty `ownerId`, default `dueDate`, blank `containment`, or empty supplier/purchase-order identifier clears that field. Omitting `supplierId` while supplying `purchaseOrderId` derives the order supplier; a purchase order cannot remain without its supplier. Supplier and purchase-order validation and mismatch rules apply. When supplier attribution is established or changed, code/name and order-number snapshots are refreshed; unchanged supplier attribution preserves the captured snapshot. Closed or voided nonconformances return `QUALITY_NONCONFORMANCE_CLOSED` (409). Unchanged updates return the current version; changed updates increment version and append an audit entry.
- Listing requires `quality.read`. Filters are `legalEntityId`, `itemId`, `lotId`, `status` (`open` or `closed`), `severity`, `sourceType`, `ownerId`, `supplierId`, `purchaseOrderId`, and dates on `detectedAt`.
- Invalid status, severity, or source type returns `PLATFORM_SETTING_VALUE_INVALID`. A from-date after to-date returns `QUALITY_HISTORY_RANGE_INVALID`.
- Correction requires `quality.nonconformance.record` at the legal entity and `If-Match`. Only an open, non-voided nonconformance can be corrected; closed or voided records return `QUALITY_NONCONFORMANCE_CLOSED` (409).
- Correction requires an active catalog reason code (`QUALITY_REASON_CODE_INVALID`) and an optional `successorNonconformanceId`. A self successor returns `QUALITY_NONCONFORMANCE_CORRECTION_INVALID`.
- A supplied successor must exist in the tenant and be open and not voided. Missing successors return 404; closed or voided successors return `QUALITY_NONCONFORMANCE_CORRECTION_INVALID`.
- Correction closes the original, sets remaining to 0, stores `correctionReasonCode`, `successorNonconformanceId` (or null), and `closedAt`, keeps the row, and publishes `NonconformanceCorrected`.
- Void requires `quality.nonconformance.record` at the legal entity and `If-Match`. Only an open, non-voided nonconformance can be voided; closed or voided records return `QUALITY_NONCONFORMANCE_CLOSED` (409).
- Void requires a nonblank reason of at most 512 characters; missing or blank text returns `QUALITY_NONCONFORMANCE_CORRECTION_INVALID` and over-length text returns `PLATFORM_SETTING_VALUE_INVALID`.
- Void closes the original, sets remaining to 0, stores `voidReason`, `voidedAt`, and `closedAt`, keeps the row without a successor, and publishes `NonconformanceVoided`.
- Nonconformance views expose severity, source type, supplier, supplier code/name snapshots, purchase order, purchase order number snapshot, owner, due date, containment, correction reason, successor, void reason, voided timestamp, `isVoided`, and `characteristicId`.
- Dispositions reduce remaining quantity. Reaching 0 closes the nonconformance. Nonconformances are never deleted.

### Reason code catalog

- The tenant catalog seeds eight active defaults on first use with a transaction lock: `CHARACTERISTIC_FAILED`, `CONTAMINATION`, `DAMAGED`, `DIMENSION_OUT`, `SHORT_WEIGHT`, `TEMPERATURE_DEVIATION`, `VISUAL_DEFECT`, and `WRONG_ITEM`.
- The catalog exposes list and create operations under `/api/v1/quality-reason-codes`. Listing and fetching require `quality.read` at tenant scope.
- Creation requires `quality.plan.manage` at tenant scope and a unique code per tenant. Duplicates return `PLATFORM_CODE_CONFLICT`.
- New codes start active at version 1 with an empty description when omitted.
- Updating uses `PUT /api/v1/quality-reason-codes/{reasonCodeId}` and requires `quality.plan.manage` and `If-Match` with the current version.
- The code never changes. Null description or active fields keep current values. Unchanged updates return the record without a version increment.
- Changed updates increment version. Stale `If-Match` returns `PLATFORM_CONCURRENCY_CONFLICT`.

### Dispositions

- Deciding requires `quality.disposition.decide` at the legal entity, `If-Match` with the nonconformance version, and `Idempotency-Key`.
- Decisions must be `accept`, `reject`, `rework`, `return_to_supplier`, or `scrap`. Other values return `QUALITY_DISPOSITION_INVALID`.
- Target status must be `available` for `accept`, `blocked` for `reject`, `rework`, or `return_to_supplier`, and `scrap` for `scrap`.
- Other targets return `QUALITY_DISPOSITION_INVALID`. Mismatched targets return `QUALITY_DISPOSITION_TRANSITION_INVALID`.
- Quantity must be positive, rounded to 6 decimals, have a unit of 1–16 characters, and convert to the item base unit. Otherwise return `QUALITY_QUANTITY_INVALID`.
- Quantity converts to base unit, then to nonconformance unit to reduce `remainingQuantity`.
- A quantity above remaining returns `QUALITY_DISPOSITION_EXCEEDS_QUANTITY` with no stock change or disposition.
- Only an open, non-voided nonconformance can receive a disposition. Closed or voided nonconformances return `QUALITY_DISPOSITION_REJECTED` (409).
- A disposition must carry at least one inspection or nonconformance reference. Quality rejects a missing reference with `QUALITY_DISPOSITION_REFERENCE_REQUIRED`; Inventory rejects one with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`.
- `inspectionId` defaults to the nonconformance inspection. A different supplied value returns `QUALITY_DISPOSITION_REJECTED`.
- A nonconformance-driven disposition can carry a null inspection reference. A linked inspection must exist, match item and legal entity, and match the nonconformance lot.
- Linked inspection mismatches return `QUALITY_DISPOSITION_REJECTED` or `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`.
- For lot-tracked items, the nonconformance must have a lot, and a linked inspection lot must equal it. Otherwise return `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`.
- Allocation uses quality-held availability for legal entity, item, and lot, ordered by warehouse, storage location, lot, and serial.
- Serial-tracked stock requires a whole-number quantity. Fractional values return `QUALITY_QUANTITY_INVALID`.
- Insufficient quality-held stock returns `QUALITY_DISPOSITION_REJECTED`.
- Apply calls `IStockStatusApplier.ApplyDisposition` with the nonconformance legal entity, nullable inspection identifier, nonconformance identifier, lines carrying ownership and owner party fields, and a deterministic idempotency key.
- Inventory validates references and the stock transition. A rejection must fail the request and must not store the disposition as applied.
- Success stores decision, target status, converted quantity with nonconformance unit, decider, timestamp, Inventory disposition identifier, and Inventory posting identifier.
- Success reduces remaining quantity, closes the nonconformance at 0 remaining, increments version, and publishes `DispositionDecided`.
- Replaying `Idempotency-Key` with the same request payload returns the stored disposition and current nonconformance version. Reuse with another nonconformance, inspection, decision, target, or quantity returns `QUALITY_DISPOSITION_REJECTED` (409).
- Applied dispositions are never deleted or change decision.
- A `rework` disposition accepts optional `reworkProductionOrder` with `plannedStart`, `plannedFinish`, optional `facilityId`, optional `outputItemId`, and optional `quantity`. Supplying it for another decision returns `QUALITY_DISPOSITION_INVALID` (422); a planned start after planned finish returns `PLATFORM_SETTING_VALUE_INVALID` (422). Supplied output item or base converted quantity differing from the nonconformance item/quantity returns `QUALITY_REWORK_ORDER_MISMATCH` (422).
- When supplied, Quality calls `IReworkProductionOrderCreator` during the disposition transaction with the nonconformance legal entity, item, quantity converted to base unit, dates, facility, nonconformance identifier/number, and derived idempotency key `{deterministic disposition key}:rework`. The resulting order identifier and number are stored on the disposition and exposed in the disposition view. Without the object, stock blocks to `blocked` as before.

### Disposition reference verification

- `IQualityReferenceReader.VerifyDisposition` returns false when both references are absent, legal entity or item is empty, quantity is not positive, or the item is missing.
- For lot-tracked items, the reference lot must be present and equal the entity lot. For non-lot-tracked items, the entity lot must be null or equal the reference lot.
- For an inspection-only reference, the inspection must be `passed` and match tenant, legal entity, item, and lot.
- For inspection-only release to `available`, the current stock status may be `quality_hold`, reworked `blocked`, or null. For reversal to `quality_hold`, the current stock status must be `available` or null.
- For inspection-only release, quantity must fit unreleased quantity. For reversal to `quality_hold`, quantity must fit released quantity.
- A nonconformance reference must be `open` and match scope and lot. Its target must not be `quality_hold`, its current status must not be `available`, and its remaining base quantity must cover the request.
- With both references, the inspection must exist with matching scope and lot, and nonconformance checks apply.
- Inventory verifies every reference through this contract and rejects failures with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`.
- A direct `POST /stock-dispositions` request without a valid verified reference must not release `quality_hold` stock and must return `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`.

### Partial release and reversal

- Release requires `quality.disposition.decide` at the inspection legal entity and `Idempotency-Key`. It does not require `If-Match`.
- Only a `passed` inspection releases. Otherwise return `QUALITY_INSPECTION_NOT_PASSED`.
- The inspection must have every characteristic of its pinned revision recorded and passed for every sample; otherwise return `QUALITY_INSPECTION_NOT_PASSED` with expected and recorded result counts.
- Release accepts only decision `accept` (default) and target `available` (default). Other values return `QUALITY_DISPOSITION_INVALID` or `QUALITY_DISPOSITION_TRANSITION_INVALID`.
- Lot-tracked items require the inspection lot. Otherwise return `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`.
- The inspection must have a quantity convertible to item base unit. Missing quantity returns `QUALITY_QUANTITY_INVALID`.
- Remaining releasable quantity equals inspected base quantity minus `releasedQuantity`, rounded to 6 places. Zero or less returns `QUALITY_INSPECTION_ALREADY_RELEASED`.
- An omitted quantity releases all remaining stock. A supplied quantity must be positive and convertible to base units.
- A quantity above remaining returns `QUALITY_DISPOSITION_EXCEEDS_QUANTITY`.
- Release allocates quality-held stock in the disposition order. Insufficient stock returns `QUALITY_DISPOSITION_REJECTED`.
- Release calls `ApplyDisposition` from `quality_hold` to `available` for the inspection legal entity with ownership fields preserved on every line, stores an `accept` disposition with inspection reference and empty nonconformance identifier, and increases `releasedQuantity` by base quantity.
- Replaying a release key with the same payload returns the stored disposition and current inspection version; a changed payload returns `QUALITY_DISPOSITION_REJECTED` (409).
- Release increments inspection version and publishes `InspectionReleased` with quantity, base unit, released quantity, remaining quantity, and fully released flag.
- Full release occurs when `releasedQuantity` reaches inspected base quantity. `releasedAt` is set only then.
- Reversal requires `quality.disposition.decide`, `Idempotency-Key`, a `passed` inspection, and an active `accept` release. No active release or no remaining released quantity returns `QUALITY_INSPECTION_NOT_RELEASED` (409); a duplicate reversal after the active release is reversed fails the same way unless it replays the original key.
- Reversal targets only the latest active release by decision timestamp, then identifier. Earlier releases and the unreleased remainder stay unchanged.
- Lot-tracked items require the inspection lot. Otherwise return `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`.
- Reversal reverses only the remaining released quantity, bounded by the original release quantity, and allocates it from `available` stock. Insufficient availability returns `QUALITY_DISPOSITION_REJECTED` with no disposition written.
- Reversal calls `ApplyDisposition` from `available` to `quality_hold` for the inspection legal entity with ownership fields preserved, and appends a `reverse_release` disposition targeting `quality_hold` with `reversalOfDispositionId` set to the original release. Dispositions are append-only and the original release row is not mutated; the unique reversal guard allows at most one reversal per release.
- Reversal replay returns the stored reversal disposition and current inspection version; a changed payload returns `QUALITY_DISPOSITION_REJECTED` (409). Reversal increments inspection version, reduces `releasedQuantity` by reversed base quantity not below 0, and publishes `InspectionReleaseReversed`.
- Inspection views expose latest release identity and movements, or latest reversal timestamp and movements, plus base `releasedQuantity`.
- Release and reversal derive disposition identity and state from server fields.

### Corrective actions

- Create, update, and close require `quality.capa.manage` at the legal entity.
- Creation requires an active legal entity, owner, due date, and at least one nonconformance identifier.
- The owner must be an active tenant member. Missing or cross-tenant owners return 404.
- Missing owner or due date returns `QUALITY_CAPA_OWNER_REQUIRED`. Missing nonconformance identifiers return `PLATFORM_SETTING_VALUE_INVALID`.
- Linked nonconformances must exist in the tenant and same legal entity. Otherwise return 404 `PLATFORM_RESOURCE_NOT_FOUND`. Every linked nonconformance must be open and not voided; closed or voided links return `PLATFORM_SETTING_VALUE_INVALID`.
- Creation deduplicates links, allocates a number, starts `open`, and stores optional root cause and action taken up to 1024 characters. Empty text stores null.
- Adding or removing nonconformance links requires `quality.capa.manage` at the legal entity and `If-Match`. A closed action returns `QUALITY_CAPA_ALREADY_CLOSED`.
- Link changes accept `nonconformanceId` or `nonconformanceIds`, deduplicate identifiers, and return `PLATFORM_SETTING_VALUE_INVALID` when no identifier is supplied.
- Every referenced nonconformance must exist in the same legal entity and be `open`; missing or cross-entity identifiers return 404 and closed nonconformances return `PLATFORM_SETTING_VALUE_INVALID`.
- Adding an already linked nonconformance or removing an unlinked identifier returns the unchanged action and version without an event.
- A change adds or removes links, increments action version, publishes `CorrectiveActionUpdated` with the full linked identifier list, and appends an audit entry.
- Update requires `If-Match`. Null fields keep current values. Empty root cause, action taken, or verification note clears the field.
- Update with an explicit empty owner or default due date returns `QUALITY_CAPA_OWNER_REQUIRED`. A closed action returns `QUALITY_CAPA_ALREADY_CLOSED`.
- An updated owner must be an active tenant member; otherwise return 404.
- An unchanged update returns the action without version increment. A changed update increments version and publishes `CorrectiveActionUpdated`.
- Close requires `If-Match`, owner, due date, and a nonblank verification note of at most 1024 characters.
- Missing note returns `QUALITY_CAPA_VERIFICATION_REQUIRED`. A closed action returns `QUALITY_CAPA_ALREADY_CLOSED`.
- Closing requires an active tenant member owner, valid stored root cause and action fields, and at least one linked nonconformance. Every linked nonconformance must exist in the same legal entity and remain open and not voided; missing or cross-entity links return 404 and non-open links return `PLATFORM_SETTING_VALUE_INVALID`.
- Close sets status `closed`, stores the note, sets `closedAt`, increments version, and publishes `CorrectiveActionClosed`.
- List and fetch require `quality.read`. List filters are `legalEntityId`, `ownerId`, and `status` (`open` or `closed`). Invalid status returns `PLATFORM_SETTING_VALUE_INVALID`.
- An open action is Overdue in the UI when its due date is before today in the legal entity time zone. Reporting counts these in `overdueCorrectiveActionCount`.

### Inspection history and export

- History query and CSV export require `quality.history.read` and return only authorized legal entities.
- An unauthorized requested `legalEntityId` returns an empty page. Without `legalEntityId`, the query returns the authorized subset.
- Filters are `legalEntityId`, `itemId`, `lotId`, `sourceDocumentId`, `fromDate`, and `toDate` on `openedAt`, inclusive in UTC. A from-date after to-date returns `QUALITY_HISTORY_RANGE_INVALID`.
- Rows carry inspection identity, legal entity, item, lot, source type, source event, source document, plan, and pinned revision identifier and number.
- Rows also carry sampling rule, `sampleCount`, per-sample pass state, status, inspector, timestamps, inspected quantity, released quantity, and results carrying `sampleNumber`.
- Rows also carry linked nonconformances, dispositions, and linked corrective actions.
- CSV export uses the same columns and filters, including `sampleCount` and per-sample states, with result cells carrying sample numbers, UTF-8 BOM, and quoted cells. Cells starting with `=`, `+`, `@`, tab, or carriage return are prefixed with `'`.
- History and export are read-only.

### Measuring equipment and calibrations

- Equipment list and fetch require `quality.read` at the legal-entity scope. List accepts `legalEntityId`, `status`, and `overdueOnly` filters. Without `legalEntityId`, only equipment in authorized legal entities is returned. Lists are cursor-paginated with a 200-row ceiling.
- `overdueOnly=true` returns non-retired equipment with a non-null `NextCalibrationDueAt` before UTC now. Equipment views report the computed `isOverdue` flag against UTC now.
- Equipment creation and update require `quality.equipment.manage` at the legal-entity scope. Creation requires an active legal entity, nonblank uppercase code of at most 64 characters, unique per tenant and legal entity, nonblank name of at most 256 characters, and `calibrationIntervalDays` from 1 to 36500. Duplicate code returns `PLATFORM_CODE_CONFLICT` (409).
- Optional `serialNumber` is at most 128 characters and `location` at most 256 characters. Blank values store null.
- Update requires `If-Match` with the current equipment version, accepts `name`, `location`, `calibrationIntervalDays`, and `status`; an omitted field keeps its value, an empty location clears it. Invalid values return `PLATFORM_SETTING_VALUE_INVALID` (400), stale versions return `PLATFORM_CONCURRENCY_CONFLICT` (409) with the current version, and unchanged updates return the current view without incrementing version.
- Recording a calibration requires `quality.equipment.manage` at the legal-entity scope, `If-Match` with the current equipment version, result `passed`, `failed`, or `adjusted`, optional `performedAt` (defaults to UTC now), optional certificate reference up to 128 characters, optional notes up to 1024 characters, optional `nextDueAt` after the performed timestamp, and optional `returnToService` flag.
- `returnToService=true` additionally requires `quality.plan.manage` at the legal-entity scope. A retired equipment or retired target status rejects calibration with `QUALITY_EQUIPMENT_RETIRED` (409).
- Passed and adjusted calibrations set `LastCalibratedAt` to the performed timestamp and `NextCalibrationDueAt` to the explicit `nextDueAt` or performed timestamp plus the equipment calibration interval days. Equipment in `out_of_service` or `in_calibration` returns to `active` after a passed or adjusted calibration; active stays active.
- Failed calibrations set equipment status to `out_of_service` unless a quality manager supplies `returnToService=true`, which sets status `active`. Failed calibrations do not update `LastCalibratedAt` or `NextCalibrationDueAt`; an explicit `nextDueAt` is stored on the calibration record only.
- Every calibration appends an immutable calibration record with version 1, increments the equipment version and updated timestamp, and publishes `CalibrationRecorded` with the record, equipment, result, certificate, notes, performed timestamp, and next-due values. A status change also publishes `EquipmentStatusChanged` with previous and new status and reason.
- Equipment list requires paging parameters and `GET /api/v1/quality/equipment/{equipmentId}/calibrations` lists calibration records for the equipment in stable cursor order with cursor pagination.
- Status and equipment updates are audit-logged. Equipment views include status, interval, calibration timestamps, computed overdue flag, and version.

### Certificates of analysis

- Creating a draft requires `quality.certificate.issue` at the inspection legal entity.
- The inspection must be `passed` with every characteristic and sample of its pinned revision recorded and passed. Otherwise return `QUALITY_INSPECTION_NOT_PASSED` (422).
- The effective lot is the supplied `lotId` or the inspection lot. A supplied lot that differs from an inspection lot returns `QUALITY_SOURCE_INVALID` (422), and a missing lot returns `QUALITY_SOURCE_INVALID` (422).
- The effective lot must be owned by the inspection item and legal entity through Inventory lot context and tracking data. A mismatch returns `QUALITY_SOURCE_INVALID` (422).
- An existing non-voided certificate for the same inspection and lot returns `QUALITY_CERTIFICATE_ACTIVE_EXISTS` (409) with the existing certificate identifier when known.
- A draft stores status `draft`, no number, version 1, and a snapshot containing legal entity name, item code/name, lot code, inspection number, each sample result with sample number, characteristic code/type/unit/limits/measured value/observation/pass flag, per-result equipment code, and distinct equipment codes.
- Creating a draft writes an audit entry and returns `201` with `ETag` and the certificate view including the parsed snapshot.
- Issuing requires `quality.certificate.issue` at the legal entity and `If-Match` with the current version. Only draft certificates can be issued; other states return `QUALITY_CERTIFICATE_NOT_DRAFT` (409).
- Issuing revalidates that the inspection is still `passed` with every characteristic and sample recorded and passed and that the lot remains owned by the item and legal entity. Failures return `QUALITY_INSPECTION_NOT_PASSED` or `QUALITY_SOURCE_INVALID` (422).
- Issuing allocates the next number from the `Quality` / `certificate_of_analysis` document series with prefix `COA`, refreshes the snapshot from the latest inspection results, sets `issuedAt` and the issuing user, increments version, writes an audit entry, publishes `CertificateOfAnalysisIssued`, and returns the view with `ETag`.
- Voiding requires `quality.certificate.issue` at the legal entity and `If-Match`. An already voided certificate returns `QUALITY_CERTIFICATE_ALREADY_VOIDED` (409).
- Voiding requires a nonblank reason of at most 512 characters; missing text returns `QUALITY_CERTIFICATE_REASON_REQUIRED` (422). Voiding sets status `voided`, stores `voidedAt` and the reason, keeps the number and snapshot, increments version, writes an audit entry, and returns the view with `ETag`.
- Listing requires `quality.read`, cursor pagination with a 200-row ceiling, and supports `legalEntityId`, `inspectionId`, `lotId`, and `status` (`draft`, `issued`, `voided`) filters. Unknown status returns `PLATFORM_SETTING_VALUE_INVALID` (400). Without `legalEntityId`, only certificates in authorized legal entities are returned; an explicit unauthorized entity is forbidden.
- Fetching a certificate requires `quality.read` at its legal entity and returns the view with `ETag`.
- The document endpoint requires `quality.read` at the certificate legal entity and returns `text/html; charset=utf-8`. It renders the stored snapshot as a self-contained printable HTML document with inline styles, no external resources, and escaped values for legal entity, item, lot, inspection, results, equipment, issuer, status, and void information.
- Certificate snapshots are stored as JSON and are never overwritten after issue except by issue's pre-issue re-snapshot. Number and active-certificate uniqueness are enforced by database partial unique indexes.
- `quality-inspector` can read certificates and documents through `quality.read` but cannot create, issue, or void them.

### Attachments

- Quality registers attachment entity validators for `quality.inspection_plan`, `quality.inspection`, `quality.nonconformance`, and `quality.corrective_action`. Each resolves an existing tenant entity and returns its legal-entity scope.
- Inventory, Procurement, and Accounting register attachment entity validators for `inventory.goods_receipt`, `inventory.goods_issue`, `inventory.stock_transfer`, `inventory.stock_adjustment`, `inventory.cycle_count`, `procurement.purchase_order`, `procurement.purchase_return`, `accounting.journal_entry`, `accounting.supplier_invoice`, and `accounting.customer_invoice` using the same contract.
- Attachment upload rejects unknown entity types or identifiers absent from the tenant. Attachment list and content access checks the resolved legal-entity scope for non-platform callers.

### Permissions

- `quality.read`: list and fetch plans, inspections, source events, certificates of analysis and documents, nonconformances, corrective actions, reason codes, measuring equipment, and calibration records.
- `quality.certificate.issue`: create draft certificates, issue certificates, and void certificates at legal-entity scope.
- `quality.equipment.manage`: create and update measuring equipment and record calibrations. `returnToService` on a failed calibration also requires `quality.plan.manage`.
- `quality.plan.manage`: manage plans and revisions at legal-entity scope; create and update reason codes at tenant scope.
- `quality.inspection.record`: open inspections, record results, amend completed results, and open re-inspections at the legal-entity scope.
- `quality.nonconformance.record`: record, update, correct, and void nonconformances.
- `quality.disposition.decide`: decide dispositions, release stock, and reverse releases.
- `quality.capa.manage`: create, update, close, and change nonconformance links on corrective actions at legal-entity scope.
- `quality.history.read`: query and export history within authorized legal-entity scope.
- A role with only `quality.plan.manage` cannot create or close a corrective action.
- `quality-inspector` does not grant `quality.disposition.decide`, so read-only or recording inspectors cannot decide dispositions, release stock, or reverse releases.

### Listing and filters

- `GET /api/v1/inspections` requires `quality.read`, supports `legalEntityId`, `itemId`, `lotId`, `sourceDocumentId`, `fromDate`, and `toDate` on `openedAt`, and rejects an inverted range with `QUALITY_HISTORY_RANGE_INVALID`.
- `GET /api/v1/quality/equipment` requires `quality.read`, supports `legalEntityId`, `status`, and `overdueOnly`, and returns paged equipment views. `GET /api/v1/quality/equipment/{equipmentId}/calibrations` returns paged calibration record views.
- `GET /api/v1/quality/certificates` requires `quality.read`, supports `legalEntityId`, `inspectionId`, `lotId`, and `status`, and returns cursor-paginated certificate views. `GET /api/v1/quality/certificates/{certificateId}` returns one certificate view and `GET /api/v1/quality/certificates/{certificateId}/document` returns printable HTML.
- Plan, inspection, certificate, nonconformance, and corrective action lists use cursor pagination with page metadata.
- List endpoints with a `legalEntityId` filter demand the permission at that legal entity. Without it, lists return only records in legal entities the caller is authorized to read for that permission; explicit entity filters outside the caller's scope are forbidden.
- Versioned endpoints return `ETag`; concurrency-controlled updates require `If-Match`.
- Inspection views include `sampleCount`, `samples` grouped by sample with per-sample progress and pass state, and `sampleNumber` on every result. They also expose `reinspectionOfInspectionId` and `amendments`; disposition views expose `reworkProductionOrderId` and `reworkProductionOrderNumber`.
- Inspection history rows and CSV export include sample count, per-sample pass state, sample numbers on results, reinspection link, and the amendment trail. Quality metrics and reason reports keep pass rate per inspection.

## Contracts

Direction is from Quality: outbound contracts and events are provided or sent by Quality; inbound contracts are consumed by Quality.

| Contract or event | Direction | Counterpart | Meaning |
|---|---|---|---|
| `IInspectionGate.RequiresInspection` | Outbound | Inventory | Inspection requirement, plan, and revision for goods receipt, production output, and sales return. |
| `IInspectionGate.OpenInspection` | Outbound | Inventory | Opens one inspection per quality-held receipt, production-output, or return ledger entry. |
| `IQualityReferenceReader.VerifyDisposition` | Outbound | Inventory | Verifies inspection or nonconformance references, scope, lot, and quantity. |
| `IQualitySourceEventReader.List` | Inbound | Inventory | Lists quality-held source events, newest first, up to 200. |
| `IQualitySourceEventReader.Find` | Inbound | Inventory | Resolves one quality-held source event by identifier. |
| `IStockAvailabilityReader.Get` | Inbound | Inventory | Reads lot ownership and quality-held or available stock. |
| `IPurchaseOrderReferenceReader.FindByPurchaseOrder` | Inbound | Procurement | Resolves a purchase order to its supplier, legal entity, and document number. |
| `IPurchaseOrderReferenceReader.FindByGoodsReceipt` | Inbound | Procurement | Resolves the purchase order behind a goods receipt with its supplier, legal entity, and document number. |
| `IStockStatusApplier.ApplyDisposition` | Outbound | Inventory | Requests stock status change with references, lines, and idempotency key. |
| `IReworkProductionOrderCreator.CreateAsync` | Outbound | Manufacturing | Creates a draft rework production order for the nonconformance item and quantity with source nonconformance link and derived idempotency key. |
| `InspectionPlanCreated` | Outbound | Outbox, webhooks | Plan created with revision 1. |
| `InspectionPlanRevisionCreated` | Outbound | Outbox, webhooks | New current revision created. |
| `InspectionPlanRevisionUpdated` | Outbound | Outbox, webhooks | Unpinned current revision updated. |
| `InspectionPlanDeactivated` | Outbound | Outbox, webhooks | Plan changed to inactive with `previousStatus` and `status`. |
| `InspectionOpened` | Outbound | Outbox, webhooks | Inspection opened with `inspectionId`, `sourceEventId`, `sourceType`, `itemId`, `legalEntityId`, `lotId`, `planRevisionId`, `sampleCount`, `status`, and optional `reinspectionOfInspectionId`. |
| `InspectionResultRecorded` | Outbound | Outbox, webhooks | One result recorded while open with characteristic, sample number, value, and pass flag. |
| `InspectionResultAmended` | Outbound | Outbox, webhooks | Completed inspection result amended with previous/new value, observation, pass flag, reason, status, and nonconformance context. |
| `InspectionCompleted` | Outbound | Outbox, webhooks | All results recorded with `inspectionId`, `planRevisionId`, `status`, `failedCharacteristicCodes`, `sampleCount`, `inspectorId`, and `completedAt`. |
| `NonconformanceRecorded` | Outbound | Outbox, webhooks | Nonconformance created manually or from failure with `nonconformanceId`, `itemId`, `legalEntityId`, `lotId`, `characteristicId`, `sampleNumber`, `quantityAffected`, `reasonCode`, `severity`, `sourceType`, supplier and purchase-order attribution, `ownerId`, `dueDate`, `containment`, and `detectedAt`. |
| `NonconformanceCorrected` | Outbound | Outbox, webhooks | Nonconformance closed with `priorStatus`, `status`, `correctionReasonCode`, `successorNonconformanceId`, and `correctedBy`. |
| `NonconformanceVoided` | Outbound | Outbox, webhooks | Nonconformance closed with `priorStatus`, `status`, `voidReason`, `voidedAt`, and `voidedBy`. |
| `DispositionDecided` | Outbound | Outbox, webhooks | Disposition applied with `nonconformanceId`, `dispositionType`, `quantity`, `targetStockStatus`, `decidedBy`, `decidedAt`, and `remainingQuantity`. |
| `InspectionReleased` | Outbound | Outbox, webhooks | Passed inspection released stock to available with quantity, `releasedQuantity`, and `fullyReleased`. |
| `InspectionReleaseReversed` | Outbound | Outbox, webhooks | Latest active release returned to quality hold with release and quantity. |
| `CorrectiveActionOpened` | Outbound | Outbox, webhooks | Corrective action opened with owner, due date, and links. |
| `CorrectiveActionUpdated` | Outbound | Outbox, webhooks | Open corrective action fields or linked nonconformance identifiers updated. |
| `CorrectiveActionClosed` | Outbound | Outbox, webhooks | Corrective action closed with `nonconformanceIds`, `ownerId`, `dueDate`, `verificationNoteRef`, and `closedAt`. |
| `CalibrationRecorded` | Outbound | Outbox, webhooks | Calibration record appended with equipment, result, performed timestamp/by, certificate, notes, next due, and equipment status. |
| `EquipmentStatusChanged` | Outbound | Outbox, webhooks | Equipment status changed with `equipmentId`, `equipmentCode`, `previousStatus`, `status`, `reason`, and optional `calibrationRecordId`. |
| `CertificateOfAnalysisIssued` | Outbound | Outbox, webhooks | Certificate issued with certificate identifier, COA number, status, legal entity, inspection number, lot code, item code, issue timestamp/user, and snapshot context. |
