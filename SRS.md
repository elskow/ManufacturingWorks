# ManufacturingWorks — Software Requirements Specification

**Document type:** Software Requirements Specification (SRS), ISO/IEC/IEEE 29148 structure  
**Version:** 0.2 — Requirements baseline  
**Date:** 2026-12-08  
**Status:** Proposed baseline. Part II is normative; Part I is the descriptive domain architecture it relies on  
**Structure:** Part I (§1–§23): domain model, ownership, integration, invariants. Part II (§24–§38): requirement conventions, system-wide, functional and non-functional requirements, verification, open issues, traceability

---

## 1. Purpose

This document defines the proposed domain model, bounded-context ownership, module dependencies, and cross-module integration approach for ManufacturingWorks.

It is intended to help the team:

- establish clear ownership of business concepts and data;
- prevent modules from directly modifying one another's data;
- model both process and discrete manufacturing without forcing them into one oversimplified structure;
- preserve company-level financial and operational boundaries;
- define reliable cross-module workflows; and
- establish an architectural baseline before designing physical database tables and API endpoints.

This is a logical domain model, not a final relational schema. Entity attributes, database constraints, API routes, and detailed algorithms should be specified during module-level design.

Part II of this document is normative: it states the system-wide, functional, and non-functional requirements together with their acceptance criteria. Part I explains the domain model that those requirements cite. Where a requirement and a statement in Part I disagree, Part II governs and the disagreement is a defect to be corrected in this document.

## 2. Product context and confirmed direction

ManufacturingWorks is intended to be an integrated ERP for manufacturing organizations. The agreed product direction is:

| Dimension | Current direction |
|---|---|
| Target industry | General manufacturing |
| Manufacturing models | Process and discrete manufacturing |
| Company structure | Multiple legal entities / subsidiaries |
| Product objective | Engineering portfolio project with potential commercial use |
| Architecture | Modular monolith |
| Accounting | Full accounting integration |
| Initial product domains | Platform, master data, inventory, procurement, manufacturing, sales, quality, accounting, reporting |

### 2.1 Important distinction: multi-company and multi-tenant

Multi-company support is part of the agreed business direction, and shared SaaS multi-tenancy is a confirmed MVP deployment decision (DEC-01).

The proposed logical hierarchy is:

```text
ERP Platform
└── Tenant
    └── Organization / Corporate Group
        ├── Legal Entity A
        │   ├── Facility / Plant A1
        │   │   ├── Warehouse A1
        │   │   └── Warehouse A2
        │   └── Facility A2
        └── Legal Entity B
            └── Facility B1
                └── Warehouse B1
```

ManufacturingWorks is delivered as shared SaaS: one deployment per environment, one relational database with module-owned schemas, and a logical tenant boundary enforced on every tenant-owned table (DEC-01). Per-tenant isolation tiers — a separate database or a separate deployment per tenant — are out of scope for the MVP.

### 2.2 Design principles

1. **Business ownership first.** A module owns its business rules and authoritative data.
2. **No cross-module table writes.** A module must not directly insert, update, or delete another module's tables.
3. **Explicit contracts.** Modules interact through public application contracts and integration events.
4. **Accounting is authoritative for financial books.** Operational modules provide source facts; Accounting owns journal entries and ledgers.
5. **Inventory is authoritative for stock.** Other modules request stock operations; they do not change stock balances directly.
6. **Posted records are corrected, not erased.** Financial and stock ledger records require controlled reversal or adjustment.
7. **Manufacturing models remain explicit.** Process formulas and discrete BOM/routing definitions are separate concepts, with shared production execution concepts where appropriate.
8. **Tenant and legal-entity scope are explicit.** Every business record must have a clear organizational ownership context.
9. **Audit important decisions.** Approval, posting, release, receipt, issue, and cancellation transitions are traceable.
10. **Start as a modular monolith.** Do not introduce distributed services until a measured business or operational requirement justifies them.

---

## 3. Bounded contexts and module ownership

A bounded context is a business boundary with its own model, terminology, rules, and data ownership. The following module boundaries are proposed.

| Module / context | Owns | Must not own |
|---|---|---|
| Platform & Administration | Tenant setup, organization structure, legal entities, users, memberships, roles, permissions, workflow configuration, document numbering, audit infrastructure | Product, supplier, stock, production, or ledger business rules |
| Master Data | Items, item categories, UOMs, customer and supplier profiles, addresses, shared reference data | Stock balances, purchase orders, sales orders, accounting balances |
| Inventory & Warehouse | Stock ledger, stock availability, reservations, lots/serials, warehouse locations, stock status, inventory valuation records | Purchase order commercial terms, production instructions, GL journal ownership |
| Procurement | Purchase requisitions, RFQs, supplier quotations, purchase orders, purchasing terms, purchase returns orchestration | On-hand stock ledger, AP control account, supplier payment ledger |
| Manufacturing | Manufacturing definitions, production plans/orders, execution records, material demand, actual consumption/output, production variances | Authoritative stock balances, quality disposition policy, GL journal ownership |
| Sales | Quotations, sales orders, pricing decisions, delivery requests, sales returns orchestration | Authoritative stock balances, AR ledger, GL journal ownership |
| Quality Management | Inspection plans, inspection results, nonconformance records, disposition decisions, corrective actions | Physical stock ledger and stock valuation |
| Accounting | Chart of accounts, journals, journal entries, GL, AP, AR, cash/bank, tax accounting, fiscal periods, financial statements | Operational purchase, production, and warehouse source documents |
| Reporting & Analytics | Read models, KPIs, report definitions, consolidated analytical projections | Authoritative operational or financial transaction records |

### 3.1 Platform vs Master Data

Keep Platform and Master Data separate:

- **Platform** answers: who is using the system, which organization/company/facility they can access, and which actions they may perform.
- **Master Data** answers: what items, units, customers, suppliers, and reference values the business uses.

This prevents the administration module from becoming a catch-all for business entities.

### 3.2 Ownership rule

A module is the sole authoritative owner of its core records. Other modules may store references, snapshots, or read projections, but those copies do not become alternate sources of truth.

For example, a Sales Order may store a snapshot of the product description and agreed selling price at the time of order. The canonical product definition remains owned by Master Data, and the Sales Order snapshot preserves historical commercial meaning.

---

## 4. Organizational and access domain

### 4.1 Core organizational concepts

| Concept | Meaning | Notes |
|---|---|---|
| Tenant | A customer boundary within the ERP platform | Enforced as a logical boundary on every tenant-owned table in a shared deployment (DEC-01) |
| Organization | A company group or customer organization | May contain one or more legal entities |
| Legal Entity | A registered company that owns transactions and financial books | Primary accounting boundary |
| Facility / Plant | A physical or operational site | Usually belongs to one legal entity |
| Warehouse | A location where stock is managed | Belongs to a legal entity; may be located at a facility |
| Storage Location | A bin, rack, zone, or other warehouse subdivision | Used for more detailed warehouse control |
| Department | An organizational unit | May be used for approvals and reporting |
| Cost Center | A financial responsibility dimension | Owned/configured within Accounting or Finance configuration |
| User | An authenticated human or service identity | May have access to multiple organizations or companies |
| Membership | A user's relationship with a tenant/organization | Separates identity from organizational access |
| Role Assignment | A role granted to a user within a defined scope | Scope may be tenant, organization, legal entity, facility, or warehouse |

### 4.2 Organizational rules

- Every business transaction must identify the legal entity responsible for it.
- A facility must belong to a legal entity.
- A warehouse must belong to a legal entity. A warehouse may optionally be associated with a facility.
- A warehouse associated with a facility must belong to the same legal entity as that facility; its storage locations inherit the same legal entity.
- A storage location must belong to one warehouse. Every warehouse has at least one storage location, created as its default.
- A transaction must not combine records belonging to incompatible tenants or legal entities unless an explicit intercompany process allows it.
- A user may have different roles in different legal entities.
- Access checks must be performed by the backend for every protected operation.

### 4.3 Proposed access model

Use scoped role assignments rather than a single global role field on the user.

```text
User
 └── Membership
     └── Role Assignment
         ├── Role
         │   └── Permissions
         └── Scope
             ├── Tenant
             ├── Organization
             ├── Legal Entity
             ├── Facility
             └── Warehouse
```

A permission should represent an action on a resource, for example:

- `purchase-order.read`
- `purchase-order.create`
- `purchase-order.submit`
- `purchase-order.approve`
- `goods-receipt.post`
- `production-order.release`
- `stock-adjustment.approve`
- `journal-entry.post`
- `financial-period.close`

The authorization layer must also evaluate the resource's organizational scope. A user with `purchase-order.approve` for Company A must not automatically receive that permission for Company B.

Scoped assignments inherit downward only: an assignment at organization or legal-entity scope covers that scope and all its descendants (facilities, warehouses), never a parent and never a sibling (DEC-03). Membership is per tenant, so a user who works across two tenants holds two memberships.

Permission names follow `<resource>.<action>` with a kebab-case resource and a lowercase verb, as in `goods-receipt.post` and `financial-period.close`. The permission catalog is fixed per release: tenants assign roles, they do not define new permission strings. The release catalog includes `procurement.match.override`, `procurement.requisition.approve`, `sales.credit.override`, and `sales.discount.override`. A user cannot suspend the membership bound to their own session: the request is rejected with `PLATFORM_MEMBERSHIP_PROTECTED` (HTTP 409) and the membership stays active.

---

## 5. Shared master-data domain

Master Data provides controlled definitions that operational modules reference.

### 5.1 Item and product concepts

Do not assume every item is a sellable finished product. Use a general Item concept with classifications and company-specific settings.

Proposed concepts:

- **Item** — a material, component, product, service, packaging item, or non-stock item.
- **Item Category** — classification used for grouping and configuration.
- **Item Type** — for example, raw material, packaging, component, semi-finished, finished good, consumable, service, or non-stock item.
- **SKU / Item Code** — an identifier meaningful within the agreed uniqueness scope.
- **Unit of Measure (UOM)** — a measurement unit such as kg, g, L, mL, piece, box, or carton.
- **UOM Conversion** — a controlled conversion between units, potentially item-specific.
- **Item Company Settings** — purchasing, sales, inventory, costing, and accounting settings specific to a legal entity.
- **Item Tracking Policy** — whether the item requires lot, batch, serial, expiry, or other tracking.

### 5.2 Business partner concepts

- **Business Partner** — a common identity for an external organization or person.
- **Customer Profile** — customer-specific commercial settings.
- **Supplier Profile** — supplier-specific purchasing settings.
- **Business Partner Address** — billing, shipping, and registered addresses.
- **Contact Person** — an individual associated with a business partner.
- **Payment Terms** — configured settlement terms.
- **Tax Registration** — jurisdiction-specific tax identity where applicable.

A business partner may act as both a customer and supplier. The model should not require duplicate partner identities merely because the organization has two commercial roles.

### 5.3 Shared vs company-specific data

Each master-data type must explicitly define its ownership scope:

| Data | Proposed scope |
|---|---|
| Tenant identity and tenant settings | Tenant |
| Organization profile | Organization |
| Legal entity details and tax identity | Legal entity |
| Item identity and common description | Tenant |
| Item purchasing/costing settings | Legal entity |
| Customer/supplier identity | Tenant |
| Customer credit limit and receivable settings | Legal entity |
| Supplier payment and purchasing settings | Legal entity |
| Warehouse and stock policy | Legal entity / warehouse |
| COA and fiscal periods | Legal entity |
| Currency catalog | Tenant |
| Legal-entity base currency | Legal entity |
| Exchange rate | Tenant (later release) |

Master-data identity is tenant-scoped (DEC-05). Item, business partner, unit-of-measure, and item-category codes are unique per tenant and compared case-insensitively after trimming surrounding whitespace. Identity is therefore stable across the organization's legal entities, while legal-entity-specific settings — purchasing, sales, inventory, costing, tax, and credit configuration — are separate rows per legal entity and never a per-record scope switch. A legal entity still describes an item in its own documents through document-level descriptions and its own settings rows; identity itself is not duplicated.

---

## 6. Inventory & Warehouse domain

Inventory owns the authoritative record of stock quantity, stock status, reservations, and inventory valuation layers or balances.

### 6.1 Core concepts

| Concept | Responsibility |
|---|---|
| Stock Ledger Entry | Records a posted increase, decrease, or transfer of stock |
| Inventory Balance | Current quantity projection by item, legal entity, warehouse, location, lot, and status |
| Stock Reservation | Allocates available stock to an order or requirement |
| Stock Transfer | Represents movement between warehouses or locations |
| Stock Adjustment | Records an approved correction to recorded stock |
| Goods Receipt Posting | Records accepted stock received from an external or internal source |
| Goods Issue Posting | Records stock leaving inventory for delivery, consumption, or another valid purpose |
| Lot / Batch | Identifies a traceable quantity produced or received together |
| Serial Number | Identifies an individually tracked unit |
| Stock Status | Describes availability: available, quality hold, blocked, in transit, or scrap. A reservation is a separate fact, never a status |
| Valuation Layer / Cost Record | Supports the selected inventory-costing method |

### 6.2 Logical stock identity

A stock balance is not simply `ItemId + Quantity`. At minimum, the logical balance key may include:

```text
Tenant
+ Legal Entity
+ Item
+ Warehouse
+ Storage Location (mandatory)
+ Lot / Batch (lot-tracked items only)
+ Serial Number (serial-tracked items only)
+ Stock Status
```

Storage location is mandatory in the balance key: every warehouse is created with a default storage location, and a posting that names no location is recorded against that default. The balance key also carries ownership: owned stock of the legal entity has no owner party, while consignment stock names the owning supplier party. Consignment quantities value separately per owner, post no journal (the stock is not the entity's asset), and are excluded from availability and from owned-stock dispositions; vendor-managed inventory beyond receipt-time ownership naming remains out of scope (DEC-11, OI-012).

Not every item requires every dimension. Lot and serial dimensions apply only where the item's tracking policy requires them, and the policy is enforced at posting time.

### 6.3 Stock quantity concepts

The product should distinguish at least:

- **On-hand:** physical quantity recorded in the warehouse.
- **Reserved:** quantity allocated to a demand.
- **Available:** quantity eligible for new allocation under the stock policy.
- **On-order:** expected quantity from open supply documents; not physically on hand.
- **In-transit:** quantity transferred but not yet received at the destination.
- **Quality-held / blocked:** quantity not eligible for normal issue.

The exact calculation of available stock must be centralized in Inventory, not reimplemented independently in Sales, Procurement, and Manufacturing.

Stock status is a dimension of its own, separate from quantity. The MVP status set and its permitted transitions are fixed (DEC-12); a reservation is a separate fact and is never a stock status.

```mermaid
stateDiagram-v2
    state "available" as Available
    state "quality hold" as QualityHold
    state "blocked" as Blocked
    state "in transit" as InTransit
    state "scrap" as Scrap

    [*] --> Available
    Available --> QualityHold
    Available --> Blocked
    Available --> Scrap
    Available --> InTransit
    QualityHold --> Available
    QualityHold --> Blocked
    QualityHold --> Scrap
    Blocked --> Available
    Blocked --> Scrap
    InTransit --> Available
    Scrap --> [*]
```

`scrap` is terminal. Every transition records actor, timestamp, reason, and source document, and Inventory is the only module that applies one.

### 6.4 Stock ledger rules

1. Posted stock ledger entries are immutable from ordinary business operations.
2. Corrections use reversal or adjustment entries with a reason and source reference.
3. A transfer has linked issue and receipt legs, with an in-transit state when the business process requires it.
4. A stock issue must validate stock status and allocation policy.
5. A stock issue must prevent over-allocation under concurrent requests.
6. Every material movement must retain a source-document reference and actor/time metadata.
7. Lot/serial traceability requirements must be enforced at posting time.
8. Inventory balances are projections and must be reconcilable to the ledger.

### 6.5 Inventory costing boundary

Inventory owns quantity movements and the inventory valuation subledger/projection required by the selected cost method. Accounting owns the General Ledger and financial statements.

The MVP method is moving weighted average cost per legal entity and item (DEC-09). The valuation is recalculated on every stock-affecting posting, and the resulting unit cost is stored with the movement so that historical balances remain reproducible. Stock balance and stock ledger views show the legal-entity unit cost derived from this valuation. A goods receipt line may carry a landed cost amount (freight, duties, and similar acquisition charges in the purchase order currency); at posting it is added to the line's goods value so the moving average capitalizes it, and the receipt journal credits the full capitalized amount to goods-received-not-invoiced, leaving the landed portion as a clearing balance until settled. FIFO and standard cost remain later-release options and are not implicit requirements of the first release.

---

## 7. Procurement domain

Procurement manages the commercial process of acquiring goods and services. Inventory manages the physical stock effect. Accounting manages the supplier liability and payments.

### 7.1 Core concepts

- **Purchase Requisition** — internal request to procure an item or service.
- **Request for Quotation (RFQ)** — request sent to suppliers for commercial terms.
- **Supplier Quotation** — supplier's offered price, quantity, and conditions.
- **Purchase Order (PO)** — approved commercial commitment to a supplier.
- **Purchase Order Line** — item/service, ordered quantity, unit price, tax, and delivery terms.
- **Receipt Request / Receiving Reference** — instruction/reference used to receive goods against a PO.
- **Purchase Return** — commercial return process for previously received goods.

### 7.2 Ownership boundary

Procurement owns the PO and purchasing lifecycle. Inventory owns the posted goods receipt and stock movement. Accounting owns supplier invoices, AP balances, and payment records.

A receiving workflow may be initiated from Procurement, but accepted quantities must be recorded by Inventory through an explicit receipt-posting contract.

### 7.3 Purchase order lifecycle (proposed)

```mermaid
stateDiagram-v2
    state "Pending Approval" as PendingApproval
    state "Issued to Supplier" as Issued
    state "Partially Received" as PartiallyReceived
    state "Fully Received" as FullyReceived

    [*] --> Draft
    Draft --> Submitted
    Draft --> Cancelled
    Submitted --> Draft
    Submitted --> PendingApproval
    Submitted --> Approved
    Submitted --> Cancelled
    PendingApproval --> Draft
    PendingApproval --> Approved
    PendingApproval --> Rejected
    Approved --> Issued
    Approved --> Cancelled
    Issued --> PartiallyReceived
    Issued --> FullyReceived
    Issued --> Cancelled
    PartiallyReceived --> FullyReceived
    PartiallyReceived --> Closed
    PartiallyReceived --> Cancelled
    FullyReceived --> Closed
    Rejected --> [*]
    Cancelled --> [*]
    Closed --> [*]
```

A PO preserves ordered quantity, received quantity, invoiced quantity, cancelled quantity, and remaining quantity as distinct concepts. Submitting moves a `Draft` order to `Submitted`; `Submitted` moves to `Approved` directly when the configured approval threshold does not apply, otherwise to `PendingApproval`. Rejection from `Submitted` or `PendingApproval` returns the order to `Draft`, stores the rejection reason, and clears the approval instance; resubmission clears the reason and creates a new approval instance. Cancelling an order with receipts requires `procurement.po.approve`, waives the remaining quantity on lines with a received quantity greater than zero, and cancels the remaining quantity on unreceived lines. An explicit waive applies only to `PartiallyReceived` or `FullyReceived` orders. `Rejected` remains a terminal workflow state while the document is retained for audit.

Purchase orders are created in `Draft`. Each line resolves item company settings and, unless the request supplies an explicit `unitPrice`, a purchase price through `IPriceResolver.ResolvePurchase`; an explicit price stores source `manual`, otherwise the source is `supplier` or `item_default`. The line stores `priceSource` and `priceReferenceId`, rejects missing settings with `PROCUREMENT_ITEM_SETTINGS_MISSING`, and rejects a missing price with `PROCUREMENT_PRICE_NOT_FOUND`. Submitting a `Draft` order evaluates the configured threshold through `IApprovalWorkflow`, opens a single approval instance with a persistent numeric instance number when required and stores `PendingApproval`, or stores `Approved` directly. An explicit approval action moves `PendingApproval` to `Approved`; issuing moves only `Approved` to `Issued`. Rejection returns the order to `Draft`, stores the reason, and clears the current approval instance reference while keeping the instance number; resubmission clears the reason and opens the next instance number. Amendments require `procurement.po.amend`; decreases and promised-date changes keep the current status without re-approval, while a unit-price or quantity increase increments the version, re-evaluates the threshold through `IApprovalWorkflow`, and opens a new approval instance in `PendingApproval` when approval is required. Requisition estimates use the same purchase-price resolver and never default to zero.

### 7.4 Three-way matching

The design should support matching among:

1. Purchase Order (commercially ordered quantity and price);
2. Goods Receipt (accepted physical quantity); and
3. Supplier Invoice (supplier's billed quantity and amount).

Tolerance rules are configured per legal entity in `ProcurementSettings` (`PriceTolerance` decimal(18,4), `QuantityTolerance` decimal(18,6), both defaulting to zero) through `/api/v1/procurement/settings`, scoped by legal entity and the `procurement.match.override` permission. Evaluating a supplier invoice persists one `SupplierInvoiceMatch` with per-line `SupplierInvoiceMatchLine` rows carrying ordered, received, and projected invoiced quantities, invoice unit price, order unit price, quantity variance, price variance, amount variance, status `passed` or `exception`, and override reason, actor, and UTC timestamp. The request carries the invoice `supplierId`; the referenced purchase order must belong to that supplier or evaluation rejects with `PROCUREMENT_SUPPLIER_ORDER_MISMATCH`. Invoice quantities and prices are resolved through `IItemCatalog` and `IUomConverter`: the invoice quantity is converted into the purchase order line unit of measure and the unit price is derived from the converted line total so quantity and price are normalized consistently before comparison and accumulation. `IProcurementMatching.Evaluate(SupplierInvoiceMatchRequest)` recomputes and stores the result from the invoice lines, the referenced purchase order (directly or through the receipt), the accepted purchase order received quantity, and prior invoiced quantities. The derived match status is `matched` when every line is exact within tolerance, `passed` when any within-tolerance non-zero variance exists and no open exception remains, and `exception` when any line is open. `POST /api/v1/supplier-invoices/{supplierInvoiceId}/match-result/clear` under `procurement.match.override` at the invoice legal entity clears selected exception lines with a required non-empty reason, sets those lines to `passed`, and stores `overrideReason`, `overrideActorUserId`, and `overriddenAt`. `GetMatchResult(supplierInvoiceId)` reads the stored result. Supplier invoice posting evaluates the persisted match before posting and rejects any open exception with `PROCUREMENT_MATCH_EXCEPTION_OPEN`; posting does not accept a posting-time override. The posted journal entry stores the match reference, and recording the invoice accumulates invoiced quantity and weighted unit price on the purchase order line in its unit of measure without clearing prior override evidence or exceeding the ordered quantity.

---

## 8. Manufacturing domain

Manufacturing must support a shared production lifecycle while preserving distinct production definitions for process and discrete manufacturing.

### 8.1 Shared manufacturing concepts

| Concept | Responsibility |
|---|---|
| Production Definition | Versioned instructions for producing an item |
| Production Order | Authorized instruction to produce a planned quantity |
| Production Schedule | Planned dates, facility, work center, and sequence |
| Material Requirement | Planned or actual input needed by a production order |
| Material Consumption | Actual quantity consumed by production |
| Production Output | Quantity of finished or semi-finished output produced |
| Production Operation | A step in an execution route, where applicable |
| Work Center | Resource or production area where work is performed |
| Production Report | Recorded progress, labor/time, output, loss, or scrap |
| Production Variance | Difference between expected and actual material, output, or cost |
| WIP Record | Work-in-progress quantity and/or cost state |

### 8.2 Process manufacturing model

Process manufacturing is based on formulas, recipes, batches, and expected yield.

Proposed concepts:

- **Formula / Recipe** — versioned definition of inputs and expected outputs.
- **Formula Line** — ingredient or input quantity, UOM, tolerance, and relevant attributes.
- **Expected Yield** — planned output quantity or percentage.
- **Batch Production Order** — production order using a formula revision and planned batch size.
- **Co-product / By-product** — additional output produced by a process, if supported by the product scope.
- **Process Loss / Scrap** — expected or actual loss during production.
- **Batch Record** — execution record linking input lots, process data, and output lots.

A formula revision used by a released production order must remain historically identifiable. Editing the current formula must not alter an already released order.

### 8.3 Discrete manufacturing model

Discrete manufacturing is based on component structures and operational routing.

Proposed concepts:

- **Bill of Materials (BOM)** — versioned component structure for an assembly or manufactured item.
- **BOM Line** — component, required quantity, UOM, scrap factor, and issue policy.
- **Routing** — ordered production operations.
- **Routing Operation** — work center, sequence, expected duration, and operation instructions.
- **Assembly Production Order** — production order using a BOM and, where applicable, routing revision.
- **Component Issue** — actual components issued to the order.
- **Operation Progress** — quantity started, completed, rejected, or scrapped at an operation.

A released order must preserve the BOM and routing revisions used to create it.

### 8.4 Shared production order model

The Production Order is a shared aggregate with a production-model-specific definition reference.

```text
Production Order
├── Legal Entity / Facility
├── Output Item
├── Planned Quantity and UOM
├── Production Model: Process | Discrete
├── Planned Start / Finish
├── Status
├── Production Definition Reference
│   ├── Formula Revision (Process)
│   └── BOM Revision + Routing Revision (Discrete)
├── Material Requirements
├── Actual Material Consumption
├── Production Outputs
├── Scrap / Loss
├── Quality Inspection References
└── Costing / Variance References
```

Do not create one generic `ManufacturingSpecification` table with many nullable formula/BOM/routing fields. Use distinct definitions with a shared reference/contract at the production-order boundary.

### 8.5 Production order lifecycle (proposed)

```mermaid
stateDiagram-v2
    state "In Progress" as InProgress
    state "On Hold" as OnHold

    [*] --> Draft
    Draft --> Planned
    Draft --> Cancelled
    Planned --> Released
    Planned --> Cancelled
    Released --> InProgress
    Released --> Cancelled
    Released --> OnHold
    InProgress --> OnHold
    InProgress --> Completed
    OnHold --> InProgress
    OnHold --> Cancelled
    Completed --> Closed
    Cancelled --> [*]
    Closed --> [*]
```

`Cancelled` is reachable only while no consumption and no output has been recorded. `Completed` requires all output to be received and all consumption recorded; closing posts the remaining WIP variance. An order in `Released` or `InProgress` may be placed `OnHold` with an optional hold reason; `OnHold` resumes to `InProgress`. Reporting, material issue, and completion reject while `OnHold`; cancellation remains permitted from `OnHold` before consumption or output.

Releasing an order should validate the production definition revision, facility, dates, material requirements, and applicable authorization rules. Creating a work center, production order, or production definition validates that the facility exists, is active, and belongs to the document's legal entity; failure is rejected with `PLATFORM_SETTING_VALUE_INVALID`.

### 8.6 Production execution and stock boundary

Manufacturing records the intent and actuals of production. Inventory posts the physical stock effects. Production reports may identify an output lot or serial by identifier or code; the system resolves `lotCode` and `serialCode` to stored records, creating the output lot or serial record when a new code is supplied, and the order's `outputLotId` is populated from its first reported output lot.

Typical interactions:

- Manufacturing requests/reserves input material from Inventory.
- Inventory issues materials to the production order.
- Manufacturing records actual consumption and production output.
- Quality evaluates required inspection points and returns a disposition.
- Inventory receives accepted finished goods and records the appropriate stock status.
- Accounting receives cost/posting facts through the controlled posting integration.

Manufacturing must not update the Inventory balance directly.

### 8.7 Production costing boundary

Manufacturing calculates or supplies production-cost facts, such as consumed material, labor, machine/work-center time, overhead allocation, output, scrap, and variance.

The MVP cost model is actual cost (DEC-20). Work-in-progress value equals material issued, valued at the inventory valuation of DEC-09, plus labor and machine time at the work-center rates recorded on production reports, plus an overhead percentage applied to labor and machine cost. Each production report posts its labor, machine, and overhead conversion cost to WIP under the posted `manufacturing.wip_absorption` event. Output is valued at the accumulated actual WIP of the order. WIP remaining at order close posts to the variance account configured for the legal entity. Production variance reports expose material, labor, machine, and overhead cost, WIP value, output value, variance value, and a `residualWipTreatment` statement that residual WIP posts to the variance account on order close. Standard cost, cost roll-up, and multi-level variance analysis are later-release capabilities.

---

## 9. Sales domain

Sales owns customer-facing commercial commitments and fulfillment orchestration. Inventory owns stock reservations and issues. Accounting owns receivables and financial posting.

### 9.1 Core concepts

- **Sales Quotation** — proposed price and terms offered to a customer.
- **Sales Order** — accepted customer demand and commercial commitment.
- **Sales Order Line** — item/service, quantity, price, discount, tax, and requested date.
- **Delivery Order / Fulfillment Request** — instruction to fulfill an order.
- **Shipment / Delivery Confirmation** — evidence that goods were dispatched or delivered according to policy.
- **Sales Return** — commercial return process.
- **Customer Invoice Request** — request/source facts for Accounting to issue an invoice.

### 9.2 Sales lifecycle (proposed)

```mermaid
stateDiagram-v2
    state "Partially Reserved" as PartiallyReserved
    state "Partially Delivered" as PartiallyDelivered
    state "Partially Invoiced" as PartiallyInvoiced

    [*] --> Draft
    Draft --> Confirmed
    Draft --> Cancelled
    Confirmed --> PartiallyReserved
    Confirmed --> Reserved
    Confirmed --> Rejected
    Confirmed --> Cancelled
    PartiallyReserved --> Reserved
    PartiallyReserved --> PartiallyDelivered
    Reserved --> PartiallyDelivered
    Reserved --> Delivered
    PartiallyDelivered --> Delivered
    PartiallyDelivered --> PartiallyInvoiced
    PartiallyDelivered --> Invoiced
    PartiallyDelivered --> Completed
    PartiallyDelivered --> Cancelled
    Delivered --> PartiallyInvoiced
    Delivered --> Invoiced
    Delivered --> Completed
    PartiallyInvoiced --> Invoiced
    PartiallyInvoiced --> Completed
    Invoiced --> Completed
    Rejected --> [*]
    Cancelled --> [*]
    Completed --> [*]
```

Order confirmation, stock reservation, delivery, and invoicing are separate events. Partial delivery and partial invoicing are supported, and an order whose reservation is short of the ordered quantity stays in a backorder condition that is reported on the order rather than stored as a lifecycle state. An order becomes `PartiallyInvoiced` once any quantity is invoiced while lines remain undelivered or uninvoiced, and reaches `Completed` only when every line has delivered and invoiced quantities equal to its ordered quantity with nothing cancelled. Sales confirmation never creates a production order; Manufacturing material planning reads confirmed, partially delivered, and partially invoiced sales demand through `ISalesDemandReader`. A confirmed order can be rejected (`POST /sales-orders/{id}/reject`), which releases its open reservations, stores the optional rejection reason and timestamp, and publishes `SalesOrderRejected`. The remaining quantity on a single line can be cancelled (`POST /sales-orders/{id}/lines/{lineId}/cancel`, optionally partial), which releases that line's reservations, adds the quantity to the line's cancelled quantity, recomputes backorder and the order lifecycle state, and publishes `SalesOrderLineCancelled`; cancelling every line of an undelivered order moves it to `Cancelled`.

A quotation-derived sales order carries no line discount of its own. When an order is created from an accepted quotation, each line takes the quotation's effective unit price — the line amount divided by the quoted quantity — regardless of any unit price supplied in the order request, every quotation line must be present, any order-line discount is rejected with `SALES_DISCOUNT_INVALID`, and the order total must equal the quotation total or creation is rejected with `SALES_QUOTATION_MISMATCH`. A manual sales order may supply an explicit unit price with source `manual` or resolve its price through `IPriceResolver.ResolveSales` when `unitPrice` is omitted; its line discounts follow REQ-SLS-003. Quotation and sales-order lines normalize quantity and unit price to the item's base unit of measure; a missing conversion is rejected with `MASTERDATA_CONVERSION_NOT_FOUND`, an invalid converted quantity with `SALES_QUANTITY_INVALID`, and a unit price in any currency other than the legal entity's base currency with `ACCOUNTING_CURRENCY_UNSUPPORTED`. Delivery request and sales return collections accept an optional `legalEntityId` filter.

Sales order lines, line reservations, delivery request lines, and sales return lines carry optional `lotId` and `serialId` tracking references. A serial-tracked item carries a quantity of exactly one on order, reservation, delivery, and return lines, and Inventory rejects a missing, non-applicable, item-mismatched, or lot-mismatched lot or serial with its existing `INVENTORY_LOT_*` and `INVENTORY_SERIAL_*` problem codes; Sales validates the same rules before calling Inventory. The Web order, reservation, delivery, and return forms load eligible lots and serial numbers from Inventory stock availability for the selected item, warehouse, and storage location, list lots in FEFO order (expiry ascending, then code), surface a clear no-eligible-lots or no-eligible-serials state, and preselect the active reservation lot and serial on deliveries. Delivery and return forms submit only the lines with positive quantities, omitting blank or zero lines while requiring at least one included line, and keep the reserved, remaining, delivered, returned, and returnable quantities visible; server reservation and returnable rules remain authoritative.

### 9.3 Credit control

Customer credit limits and credit holds should be configured per legal entity. Sales may request a credit check, but the applicable credit policy and receivable balance should be sourced from Accounting.

The MVP credit check is a synchronous Accounting contract, `GetCreditExposure(customerId, legalEntityId)`, evaluated at order confirmation against the configured limit (DEC-21). Exposure combines Accounting's open Accounts Receivable balance — posted customer invoices at their current `open_amount`, which already reflects posted receipts and customer credit notes, so credit notes are not subtracted a second time — with open confirmed sales-order commitments read through `ISalesOrderCommitmentReader`. A configured credit limit of 0 means a zero limit and blocks any positive exposure; it is not treated as unlimited. If Accounting cannot answer, confirmation is blocked with `SALES_CREDIT_CHECK_UNAVAILABLE` and Sales does not fall back to a locally cached exposure. The confirmation request accepts an optional `overrideReason` of at most 500 characters; confirming an order that exceeds the limit requires the `sales.credit.override` permission and a non-empty reason, and records the override actor and reason on the order. A blocked confirmation cannot fall back to an unlimited exposure.

### 9.4 Returns

A sales return must not directly add stock. It should create a return authorization/receipt workflow, with Inventory recording received quantity and Quality determining whether returned stock can be released, reworked, or scrapped.

---

## 10. Quality Management domain

Quality owns inspection criteria, inspection results, nonconformance records, and disposition decisions.

### 10.1 Core concepts

- **Inspection Plan** — tests and acceptance criteria for an item or process.
- **Inspection Requirement** — a required inspection point associated with receipt, production, or another event.
- **Inspection** — a specific execution of an inspection plan.
- **Inspection Result** — measured value, observation, pass/fail result, and evidence.
- **Nonconformance** — recorded deviation from a requirement.
- **Disposition** — decision such as accept, reject, rework, return to supplier, or scrap.
- **Corrective / Preventive Action** — action to address a quality issue and prevent recurrence.

### 10.2 Quality and Inventory relationship

Quality decides the quality disposition. Inventory owns and enforces the physical stock status.

For example:

1. Inventory receives a lot with status `Quality Hold`.
2. Quality creates and performs the incoming inspection.
3. Quality records the disposition `Accepted` or `Rejected`.
4. Inventory applies the corresponding stock-status transition through an authorized contract.
5. Only eligible stock becomes available for reservation or issue.

This prevents Quality from becoming a second inventory ledger.

The gate is normative policy (DEC-13). Quality exposes `RequiresInspection(itemId, sourceType, legalEntityId)`, which Inventory calls during goods-receipt and sales-return receipt posting; a true answer carries the matching active plan and its current revision identifier and records the received quantity as `quality_hold`. Production-output posting is not gated automatically: the contract returns false for production output and production-output inspections are opened on demand. A deactivated inspection plan is not considered by the gate. Stock becomes releasable only through `ApplyDisposition`, which carries at least one of an inspection or nonconformance reference and the target status; the inspection reference is nullable when the disposition is driven by a nonconformance. Inventory verifies every referenced inspection or nonconformance through Quality's `IQualityReferenceReader.VerifyDisposition`, scoped to tenant, legal entity, item, and lot; a direct `POST /stock-dispositions` that releases `quality_hold` stock without a real verified reference is rejected with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`. Inspection views include partial accept and `reverse_release` dispositions, expose `releasedQuantity` in base units, the latest release state, and `releasedAt` only when fully released, and derive release identity and disposition state from server fields. Quality never writes a stock quantity or a stock status directly.

---

## 11. Accounting domain

Accounting is the system of record for financial books and subledgers. Operational modules must not write directly to Accounting's tables.

### 11.1 Core concepts

| Subdomain | Core concepts |
|---|---|
| General Ledger | Chart of Accounts, Journal, Journal Entry, Journal Line, Fiscal Period, Trial Balance |
| Accounts Payable | Supplier Invoice, AP Balance, Payment Proposal, Supplier Payment, Debit Note |
| Accounts Receivable | Customer Invoice, AR Balance, Receipt, Credit Note, Settlement |
| Cash & Bank | Cash Account, Bank Account, Bank Transaction, Bank Reconciliation |
| Tax | Tax Code, Tax Determination, Tax Transaction, Tax Return Data |
| Cost Accounting | Cost Center, Cost Object, Cost Allocation, WIP Accounting, Production Variance |
| Fixed Assets (later release) | Asset Register, Depreciation Schedule, Disposal |
| Financial Reporting | Balance Sheet, Profit & Loss, Cash Flow, Trial Balance |

The chart of accounts is tenant-scoped: one account code exists once per tenant and records the legal entity that created it. Posting rules and fiscal periods are per legal entity, because the ledger is kept per legal entity. Creating a legal entity provisions its accounting foundation in the same request: the shared chart, the default posting rules for inventory and manufacturing events, and an open fiscal period for the current month in that entity's time zone. It also provisions the default document series for the entity's current year, so a second legal entity can raise documents without a separate administration step. A legal entity that bypassed provisioning cannot post, so provisioning is part of entity creation rather than a separate administration step.

### 11.2 Journal entry model

A Journal Entry contains one or more debit/credit lines, is associated with a legal entity and fiscal period, and references its source transaction where applicable.

Required invariants:

- Total debit equals total credit for each posted journal entry, in the applicable accounting currency.
- Customer invoice entries store `source_delivery_id` so the entry is reachable from the delivery, and cost of goods sold is recognized at goods issue rather than posted again on the invoice.
- Every posted tax-bearing document line writes one tax transaction keyed by journal entry, tax code, and source line with the applied account, routing to the tax code's configured account when set and to the legal entity's `tax_output` or `tax_input` control account only when null; the period tax report reads posted tax transactions only.
- A posted entry cannot be silently edited or deleted.
- Corrections use a reversal or an adjustment entry.
- Posting is rejected when the fiscal period is closed or the user lacks authority.
- The source document and posting rule/version are traceable.
- Duplicate source events must not create duplicate journal entries.

### 11.3 Subledger and GL reconciliation

AP and AR subledger control balances must reconcile to their corresponding General Ledger control accounts. Inventory valuation and WIP accounting must also reconcile to their configured GL accounts.

Reconciliation should be reportable by legal entity and fiscal period.

### 11.4 Accounting posting integration

Introduce a controlled posting interface rather than allowing modules to construct and insert journal lines directly.

An originating module supplies a business event or posting request with:

- source module and source document identifier;
- legal entity;
- event type and effective date;
- relevant amounts, currency, tax, and dimensions;
- stable idempotency key; and
- reference data required by the configured posting rule.

Accounting validates the request, determines accounts using configured posting rules, creates subledger/GL records, and returns a posting result.

The MVP posting contract is synchronous and in-process (DEC-15), but the transaction boundary differs per module according to what the caller can afford to lose.

- Sales, Procurement, Manufacturing, Quality, and Platform call Accounting inside their own database transaction. When Accounting rejects the request the source operation fails and no source document is posted.
- A goods receipt acquires the fiscal period lock before the purchase order row lock, and supplier invoice posting acquires the same two locks in that same order, so the two paths cannot deadlock each other.
- Inventory posts the stock effect first. The stock posting, its ledger entries, and its outbox message commit together with `accounting_status = pending`; Accounting is then called in a follow-up transaction with the posting's stored idempotency key. A successful call flips the status to `posted` and records the journal entry reference. A failure marks the posting `failed` and the caller receives `409 INVENTORY_ACCOUNTING_PENDING` carrying the accounting code, because the stock movement is already durable.
- Scrap follows the same follow-up accounting pattern. A disposition whose target status is `scrap` debits the source balance and ledger by the issued cost computed from the legal-entity valuation, credits the scrap target with the quantity at `0.0000` value and unit cost, reduces the legal-entity valuation by the same issued cost, and stores a stock posting with event type `inventory.scrap`, status `pending`, and idempotency key `inventory:scrap:<dispositionId>` before committing the stock effect. The ledger net value then equals the valuation and the Accounting control amount; reporting and stock-balance reads treat scrap-target stock as zero value. Accounting is then called in a follow-up transaction; failure leaves the scrap durable, returns `409 INVENTORY_ACCOUNTING_PENDING`, and both an idempotency replay and the sweeper retry the same key so retries never duplicate stock or GL effects.
- A background sweeper (`Inventory:AccountingRetryMinutes`, default 2) retries every `pending` or `failed` posting in posting order using the stored event type, document reference, amount, and idempotency key, so a repeated attempt can never create a second journal entry. Failures are logged and retried on the next sweep.
- The idempotency key is derived from the source document and stored on the posting; a repeated key returns the original result without creating a second entry.

Retry and reconciliation stay mandatory for the outbox-driven reporting path, and every rejected posting is retained with its typed error code.

### 11.5 Intercompany accounting

A business partner may represent a legal entity of the same tenant (`legalEntityId` on the partner). A sales order whose customer represents another legal entity, or a purchase order whose supplier represents another legal entity, may record that counterpart legal entity and the mirror order's identifier; link endpoints set the pair after both orders exist under `If-Match`. Each side is recorded in the books of its own legal entity through its own documents; no module writes another module's documents. The intercompany report (§34, REQ-RPT-011) proposes receivable/payable eliminations per legal-entity pair from Accounting open items; group consolidation remains a reporting presentation and never replaces an entity's statutory ledger (DEC-44).

---

## 12. Reporting & Analytics domain

Reporting consumes published data from operational and financial modules and provides read-optimized projections.

### 12.1 Initial reporting areas

- Inventory balances, movements, stock aging, and valuation.
- Procurement spending, open PO, supplier delivery performance.
- Sales performance, order fulfillment, and outstanding invoices.
- Production output, material consumption, yield, scrap, and variances.
- Financial trial balance, P&L, balance sheet, cash flow, AP, and AR.
- Group-level summaries where the user has permission to view multiple legal entities.

### 12.2 Reporting rules

- Reports must identify their data source, legal entity scope, currency, and as-of date.
- Financial statements must use Accounting's authoritative data.
- Operational dashboards may use read models and can have a documented refresh delay.
- Group reporting must distinguish between simple aggregation and formal consolidation with intercompany eliminations.
- Reporting must not become an alternate write path for operational transactions.
- Reporting owns the `reporting` schema for derived projections. For the current core scope, operational reports execute live read queries against posted source records and label their source; financial figures, control balances, and AR open items are obtained through Accounting read contracts at request time, and Reporting never executes direct SQL against Accounting tables. A projection that has not been built yet answers `503 REPORTING_DATA_UNAVAILABLE` with the read model and scope named in the problem fields.
- Every report request, including a single-entity or group request, is authorized through Platform `IPermissionEvaluator` against every requested legal entity, and one assignment must cover them all. A denied scope answers `403 REPORTING_SCOPE_FORBIDDEN` with an empty report payload whose envelope has `rowCount: 0` and whose row and line collections are empty; an unknown or cross-tenant entity answers `404` from the legal-entity directory before authorization. Scope authorization precedes all other request validation, and every report envelope carries `retainedFrom` naming the first retained date.
- A report that reads Accounting at request time maps a contract timeout, unavailable answer, or contract failure to `503 REPORTING_SOURCE_UNAVAILABLE` with the same zero-line report payload rather than HTTP 500.

---

## 13. Module dependency map

### 13.1 Dependency interpretation

In the diagram below, solid arrows show dependency: `A --> B` means **A consumes a public contract or published data from B**. Dashed arrows show published facts: the tail publishes and the head consumes. Neither means A can access B's internal classes or tables.

```mermaid
flowchart TD
    Platform[Platform & Administration]
    Master[Master Data]
    Inventory[Inventory & Warehouse]
    Procurement[Procurement]
    Manufacturing[Manufacturing]
    Sales[Sales]
    Quality[Quality Management]
    Accounting[Accounting]
    Reporting[Reporting & Analytics]

    Master --> Platform
    Inventory --> Platform
    Inventory --> Master
    Procurement --> Platform
    Procurement --> Master
    Procurement --> Inventory
    Manufacturing --> Platform
    Manufacturing --> Master
    Manufacturing --> Inventory
    Sales --> Platform
    Sales --> Master
    Sales --> Inventory
    Quality --> Platform
    Quality --> Master
    Quality --> Inventory
    Accounting --> Platform
    Accounting --> Master

    Procurement -. posting events .-> Accounting
    Manufacturing -. posting events .-> Accounting
    Sales -. posting events .-> Accounting
    Inventory -. posting events .-> Accounting

    Inventory -. published events and read models .-> Reporting
    Procurement -. published events and read models .-> Reporting
    Manufacturing -. published events and read models .-> Reporting
    Sales -. published events and read models .-> Reporting
    Quality -. published events and read models .-> Reporting
    Accounting -. published events and read models .-> Reporting

    Quality -. inspection facts .-> Procurement
    Quality -. inspection facts .-> Manufacturing
    Manufacturing -. requisition suggestions .-> Procurement
```

The diagram shows logical usage, not necessarily compile-time references. Some interactions should be event-driven to avoid tight coupling.

### 13.2 Allowed dependency rules

1. Platform may provide identity, tenant, organization, authorization, and configuration contracts. It must not depend on operational modules.
2. Master Data may depend on Platform for scope and authorization. It must not depend on Inventory, Sales, Procurement, or Manufacturing.
3. Inventory may depend on Platform and Master Data contracts. It owns all stock posting and balance rules.
4. Procurement may request receipt and return operations from Inventory through a public contract. It does not own stock balances.
5. Manufacturing may request reservations, material issues, and finished-goods receipts from Inventory through public contracts.
6. Sales may request availability, reservations, delivery issues, and return receipts from Inventory through public contracts.
7. Quality may request stock holds/releases from Inventory after a disposition decision. Inventory validates and records the stock-status change.
8. Accounting consumes operational posting facts and owns the accounting result. Operational modules do not call internal Accounting repositories.
9. Reporting consumes published read models/events. Operational modules must not query Reporting to make transactional decisions.
10. No module may reference another module's Infrastructure or persistence implementation project.
11. Manufacturing owns material planning and publishes requisition suggestions; Procurement consumes them and does not plan material itself.
12. Quality may consume Procurement and Manufacturing facts in order to create inspection requirements. It must not write stock quantities or stock status.

### 13.3 Dependency constraints to enforce with architecture tests

- No circular module references.
- No direct cross-schema repository access from another module.
- No reference from Domain projects to Infrastructure projects.
- No dependency from Platform to any business module.
- No dependency from Master Data to downstream transaction modules.
- Cross-module contracts must be placed in a clearly defined public-contract boundary.

---

## 14. Cross-module integration patterns

A modular monolith does not require every interaction to be asynchronous. Choose the interaction style based on business consistency requirements.

### 14.1 Synchronous application contracts

Use a synchronous contract when the requesting operation needs an immediate decision or result.

Examples:

- Sales requests a stock reservation.
- Manufacturing requests material availability or a material issue.
- Procurement requests posting of an accepted goods receipt.
- Quality requests a stock hold or release.

The owning module performs its own validation and transaction. The caller receives a result through the public contract.

### 14.2 Domain events vs integration events

- **Domain event:** an internal fact within one module, such as `PurchaseOrderApproved`.
- **Integration event:** a fact published for other modules, such as `GoodsReceiptPosted` or `ProductionOrderCompleted`.

Do not publish every internal event as an integration event. Publish only facts other modules legitimately need.

### 14.3 Transactional outbox and inbox

For important integration events:

1. Save the module's business change and its outbox message in the same database transaction.
2. A background dispatcher publishes or handles the event.
3. A consumer records an inbox/deduplication key before applying the effect.
4. Consumers handle retries safely.
5. Failures are observable and can be replayed or reconciled under controlled operations.

The implemented integration architecture is: synchronous application contracts (§14.1) are canonical for cross-module decisions; Reporting reads posted source records live at request time and owns no projection (§34); the transactional outbox carries facts to external webhook subscribers through the Platform dispatcher and to in-process inbox consumers only where a module clause declares one (the Sales goods-issue inbox of §31 and the Platform provisioning consumer). No general event-log replay exists (§34, REQ-RPT-008): a figure is reproducible because it is recomputed live from immutable source records, not because a projection is rebuilt. Accounting posting is the synchronous in-process contract of §11.4 and DEC-15.

### 14.4 Idempotency

Every externally retriable command or event that can create a business effect should have a stable idempotency key or source-event identity.

Examples include:

- goods receipt posting;
- stock issue;
- supplier invoice posting;
- customer invoice posting;
- payment recording;
- journal generation from an operational event.

The same event being delivered more than once must not create duplicate stock movements, invoices, payments, or journal entries.

### 14.5 Cross-module transaction policy

Do not assume that a single database transaction should cover an entire business workflow. Define the consistency boundary explicitly.

A recommended starting policy:

- Keep each module's aggregate update atomic within its own persistence boundary.
- Use synchronous contracts for decisions that must be known before a local operation completes.
- Use an outbox for reliable downstream notification.
- Represent pending downstream work explicitly, such as `Pending Quality Inspection` or a reporting projection awaiting refresh.
- Provide reconciliation jobs and operational dashboards for stuck or failed integrations.

The Accounting posting contract is synchronous and in-process inside the source transaction (DEC-15). A rejection fails the source posting, and the outbox never substitutes for the Accounting result; Reporting recomputes its figures live from posted source records (§34).

---

## 15. Key end-to-end workflows and ownership

### 15.1 Procure-to-Pay

```mermaid
flowchart TD
    A[Purchase Requisition] --> B[Approval]
    B --> C[Purchase Order]
    C --> D[Goods Receipt Request]
    D --> E[Inventory Receipt Posting]
    E --> F[Quality Inspection, if required]
    F --> G[Stock Accepted / Held / Rejected]
    C --> H[Supplier Invoice]
    E --> I[Receipt evidence]
    H --> J[PO / Receipt / Invoice Matching]
    I --> J
    J --> K[AP Posting]
    K --> L[Supplier Payment]
    L --> M[Bank Reconciliation]
```

Ownership summary:

- Procurement: requisition, RFQ, quotation, PO, purchasing terms.
- Inventory: received stock, lot/location, stock ledger.
- Quality: inspection and disposition.
- Accounting: supplier invoice, AP, payment, GL.

### 15.2 Plan-to-Produce

```mermaid
flowchart TD
    A[Demand or Replenishment Need] --> B["Material Planning (Manufacturing)"]
    B --> C[Planned Production Order]
    C --> D[Validate Definition Revision and Material Availability]
    D --> E[Release Production Order]
    E --> F[Reserve / Issue Materials]
    F --> G[Production Execution]
    G --> H[Record Actual Consumption and Output]
    H --> I[Quality Inspection, if required]
    I --> J[Inventory Receipt of Finished Goods]
    J --> K[Production Cost and Variance Posting]
```

Ownership summary:

- Manufacturing: production order, execution, consumption/output facts, production variances.
- Inventory: material reservations/issues and finished-goods receipts.
- Quality: inspection and disposition.
- Accounting: WIP, finished-goods valuation, and production variance accounting.

### 15.3 Order-to-Cash

```mermaid
flowchart TD
    A[Sales Quotation, optional] --> B[Sales Order]
    B --> C[Credit and Availability Check]
    C --> D[Stock Reservation]
    D --> E[Pick / Pack / Delivery]
    E --> F[Inventory Goods Issue]
    F --> G[Customer Invoice Request]
    G --> H[AR and Revenue Posting]
    H --> I[Customer Payment]
    I --> J[Bank Reconciliation]
```

Ownership summary:

- Sales: quotation, order, customer commercial terms, fulfillment request.
- Inventory: reservation, picking/issue stock effect, return receipt.
- Accounting: invoice, AR, receipts, and revenue/tax posting; COGS is recognized at goods issue.
- Quality: disposition of returned goods where required.

### 15.4 Record-to-Report

```mermaid
flowchart TD
    A[Operational Source Transactions] --> B[Posting Requests / Integration Events]
    B --> C[Accounting Validation and Posting Rules]
    C --> D[Subledgers and General Ledger]
    D --> E[Trial Balance]
    E --> F[Reconciliation and Period Close]
    F --> G[Financial Statements]
    G --> H[Group Reporting / Consolidation, later release]
```

### 15.5 Product traceability

```mermaid
flowchart LR
    A[Supplier Lot] --> B[Goods Receipt]
    B --> C[Raw Material Stock Lot]
    C --> D[Production Consumption]
    D --> E[Production Batch / Order]
    E --> F[Finished Goods Lot]
    F --> G[Delivery]
    G --> H[Customer / Destination]
```

The traceability model must support both directions: from a finished-goods lot back to input lots, and from an input lot forward to all affected production outputs and deliveries.

The link is an explicit genealogy record — input lot, output lot, production order, and quantity — written by Inventory at production receipt and at sales-return receipt from facts supplied by Manufacturing. Traceability queries read those records; they are not reconstructed from movement timestamps.

---

## 16. Core business invariants

These invariants should be treated as cross-module acceptance criteria and automated tests.

### 16.1 Organizational invariants

- **IV-ORG-01** — Every transaction belongs to exactly one tenant and one legal entity.
- **IV-ORG-02** — Referenced facilities, warehouses, departments, and accounts must be valid for the transaction's legal entity, unless a specific cross-entity process authorizes otherwise.
- **IV-ORG-03** — A user must be authorized for the target organizational scope and action.
- **IV-ORG-04** — Tenant identity must be derived from a trusted authenticated context, not accepted blindly from arbitrary client input.

### 16.2 Inventory invariants

- **IV-INV-01** — Stock ledger quantity changes must be traceable to a posted source transaction.
- **IV-INV-02** — A stock issue cannot consume unavailable or restricted stock.
- **IV-INV-03** — A reservation cannot exceed eligible available quantity.
- **IV-INV-04** — Concurrent allocations must not cause over-reservation or negative stock.
- **IV-INV-05** — A lot-tracked item cannot be posted without the required lot information.
- **IV-INV-06** — Inventory projections must reconcile to stock ledger entries.

### 16.3 Manufacturing invariants

- **IV-MFG-01** — A released production order references immutable versions of the formula, BOM, and routing used.
- **IV-MFG-02** — Actual consumption and output must be recorded with the correct UOM and precision.
- **IV-MFG-03** — Output cannot be released to available stock before required quality disposition.
- **IV-MFG-04** — Scrap, loss, and yield are explicit records, not unexplained quantity differences.
- **IV-MFG-05** — A completed order must satisfy the configured completion rules before closure.

### 16.4 Accounting invariants

- **IV-ACC-01** — Every posted journal entry balances.
- **IV-ACC-02** — Posted financial records cannot be silently edited or deleted.
- **IV-ACC-03** — Closed fiscal periods reject unauthorized postings.
- **IV-ACC-04** — AP and AR control accounts reconcile to their subledgers.
- **IV-ACC-05** — Inventory valuation and WIP balances reconcile to configured GL control accounts.
- **IV-ACC-06** — Posting requests are idempotent.
- **IV-ACC-07** — Every generated journal entry retains a source-document reference and posting rule trace.

### 16.5 Workflow invariants

- **IV-WF-01** — A document can only transition through explicitly permitted state changes.
- **IV-WF-02** — Approval must be performed by an authorized actor.
- **IV-WF-03** — A user must not approve their own transaction when segregation-of-duties policy prohibits it.
- **IV-WF-04** — Cancellation must respect downstream effects such as receipts, deliveries, invoices, payments, and postings.
- **IV-WF-05** — Reversal records must reference the original transaction.

---

## 17. Suggested logical entity inventory

This is a high-level entity catalogue. It is not yet a final ERD or table list.

| Module | Aggregate root / principal entity | Supporting entities / value objects |
|---|---|---|
| Platform | Tenant, Organization, Legal Entity, User Membership | Facility, Warehouse Reference, Department, Role, Permission, Role Assignment, Fiscal Calendar Reference, Document Series, Audit Record, Attachment / Evidence, Approval Instance |
| Master Data | Item, Business Partner | Item Category, UOM, UOM Conversion, Item Company Settings, Tracking Policy, Customer Profile, Supplier Profile, Address, Contact, Payment Terms, Tax Registration, Currency, Exchange Rate |
| Inventory | Stock Ledger, Stock Reservation, Stock Transfer, Goods Receipt Posting, Goods Issue Posting | Inventory Balance, Lot, Serial, Stock Status, Storage Location, Valuation Layer, Movement Reason, Lot Genealogy |
| Procurement | Purchase Requisition, Purchase Order, Purchase Return | Requisition Line, RFQ, Supplier Quotation, PO Line, Delivery Schedule, Approval Reference, Receipt Reference |
| Manufacturing | Production Order, Production Definition | Formula, Formula Revision, Formula Line, BOM, BOM Revision, BOM Line, Routing, Routing Revision, Routing Operation, Work Center, Material Requirement, Consumption Record, Output Record, Scrap Record, Production Variance, Planned Order |
| Sales | Sales Quotation, Sales Order, Delivery Order / Fulfillment Request, Sales Return | Quotation Line, Sales Order Line, Pricing Rule Reference, Reservation Reference, Delivery Line, Invoice Request Reference, Price List, Price List Line |
| Quality | Inspection Plan, Inspection, Nonconformance, Quality Disposition | Inspection Characteristic, Sampling Rule, Inspection Result, Corrective Action, Evidence Reference |
| Accounting | Journal Entry, Supplier Invoice, Customer Invoice, Payment, Fiscal Period | Journal Line, COA Account, Tax Transaction, Settlement, Bank Transaction, Reconciliation, Cost Center, Cost Allocation, Posting Rule, Posting Batch |
| Reporting | Report Definition / Read Model | KPI Definition, Projection, Refresh Metadata, Report Access Scope |

### 17.1 Aggregate guidance

An aggregate is a consistency boundary for business rules. Do not make every row its own aggregate, and do not create one huge aggregate for an entire module.

Potential initial aggregate boundaries:

- Purchase Order: owns PO lines, approval state, and ordered/received commercial quantities.
- Sales Order: owns order lines, commercial status, and fulfillment state references.
- Production Order: owns execution state, selected definition revision, material requirements, and production reports.
- Stock Reservation: owns reservation quantity, demand reference, and lifecycle.
- Stock Ledger Posting: owns one immutable posting batch and its movement lines.
- Journal Entry: owns its journal lines and posting state.
- Supplier Invoice / Customer Invoice: own invoice lines, tax details, settlements, and posting state according to Accounting's model.
- Inspection: owns the inspection plan revision, results, and disposition outcome.

The final aggregate design should be validated against concurrency patterns and transaction volume.

---

## 18. Proposed repository / solution organization

A possible .NET solution structure is:

```text
ManufacturingWorks.sln
├── src/
│   ├── Host/
│   │   └── ManufacturingWorks.Api/
│   ├── BuildingBlocks/
│   │   ├── SharedKernel/
│   │   ├── Messaging/
│   │   ├── Observability/
│   │   └── Security.Abstractions/
│   └── Modules/
│       ├── Platform/
│       │   ├── Platform.Domain/
│       │   ├── Platform.Application/
│       │   ├── Platform.Infrastructure/
│       │   └── Platform.Contracts/
│       ├── MasterData/
│       ├── Inventory/
│       ├── Procurement/
│       ├── Manufacturing/
│       ├── Sales/
│       ├── Quality/
│       ├── Accounting/
│       └── Reporting/
├── tests/
│   ├── UnitTests/
│   ├── IntegrationTests/
│   ├── ArchitectureTests/
│   └── EndToEndTests/
├── docs/
│   ├── requirements/
│   ├── domain-model/
│   ├── architecture/
│   ├── decisions/
│   └── workflows/
└── infrastructure/
    ├── containers/
    └── deployment/
```

Each module may use its own internal layers, but avoid creating projects that have no meaningful boundary. For example, a small module does not necessarily need a separate Presentation project if its endpoints are registered by the API host through a module registration contract.

### 18.1 Database organization

For the initial modular monolith, a single relational database with module-owned schemas is a reasonable starting point.

Example schema ownership:

```text
platform.*
master_data.*
inventory.*
procurement.*
manufacturing.*
sales.*
quality.*
accounting.*
reporting.*
```

Rules:

- Each module owns its schema and migrations.
- Cross-module access occurs through application contracts or published read models, not ad hoc SQL joins across internal tables.
- Cross-module identifiers are stored as references, not as permission to mutate another module's data.
- Database foreign keys across module schemas may be considered selectively, but they should not be used to bypass module contracts or create tight lifecycle coupling.
- Use separate DbContext/persistence boundaries per module where appropriate.

A single database is a deployment choice, not a reason to abandon logical module isolation.

---

## 19. Testing strategy derived from the domain model

### 19.1 Unit tests

Test module-owned business rules in isolation:

- PO approval and receipt quantity rules;
- sales order reservation eligibility;
- stock availability calculations;
- lot/serial validation;
- formula/BOM revision selection;
- production yield and scrap calculations;
- quality disposition rules;
- journal balancing and fiscal-period validation;
- role and organizational-scope authorization.

### 19.2 Integration tests

Test module contracts and persistence behavior:

- Procurement requests an Inventory goods receipt;
- Sales reserves stock through Inventory;
- Manufacturing issues material and receives finished goods through Inventory;
- Quality holds and releases stock through Inventory;
- operational posting requests create Accounting entries exactly once;
- outbox messages are recoverable after process failure;
- tenant/company scoping is enforced in database queries and application services.

### 19.3 End-to-end tests

At least these vertical slices should pass:

1. Procure raw material → receive → inspect → release to stock → post supplier invoice → pay supplier.
2. Create formula/BOM → create production order → issue material → record output → inspect → receive finished goods → post production cost.
3. Create sales order → reserve finished goods → deliver → invoice → receive customer payment.
4. View financial statements and trace a reported balance to source transactions.
5. Switch between two authorized legal entities and verify that inaccessible company data remains inaccessible.
6. Trace a finished-goods lot backward to its raw material lots and forward to deliveries.

### 19.4 Architecture tests

Automate checks for:

- no circular module references;
- no Domain-to-Infrastructure dependency;
- no direct repository or DbContext reference across modules;
- no Platform dependency on business modules;
- allowed public-contract dependencies only;
- tenant scope is required for tenant-owned queries and commands.

---

## 20. Decisions required before detailed schema design

The following decisions should be recorded as Architecture Decision Records (ADRs). The proposed defaults are starting points, not final commitments.

| ID | Decision | Proposed starting point | Status |
|---|---|---|---|
| ADR-001 | Tenant deployment isolation | Shared SaaS: one deployment, one database, module-owned schemas, logical tenant boundary on every tenant-owned table | Decided (DEC-01) |
| ADR-002 | Organization hierarchy | Tenant → Organization → Legal Entity → Facility → Warehouse → Location | Proposed |
| ADR-003 | Master-data sharing | Tenant-scoped identity for items and business partners; legal-entity settings as separate rows | Decided (DEC-05) |
| ADR-004 | Inventory valuation | Moving weighted average cost per legal entity and item | Decided (DEC-09) |
| ADR-005 | Inventory posting timing | Stock posts at confirmed receipt, issue, transfer, or production receipt; posted movements are the quantity authority | Decided (DEC-14, DEC-15) |
| ADR-006 | Negative stock | Prohibited, with no configuration flag in the MVP | Decided (DEC-10) |
| ADR-007 | Lot and expiry tracking | Per-item tracking policy; lot, serial, and expiry enforced at posting on the stock-key dimensions | Decided (DEC-11, DEC-12) |
| ADR-008 | Manufacturing definition versioning | Released orders pin immutable formula, BOM, and routing revisions | Decided (DEC-18) |
| ADR-009 | Production costing | Actual cost: material at valuation plus labor, machine, and overhead, with WIP variance at close | Decided (DEC-20) |
| ADR-010 | Accounting posting consistency | Synchronous in-process posting contract inside the source transaction, with a typed rejection and an idempotency key | Decided (DEC-15) |
| ADR-011 | Financial currency model | One base currency per legal entity; transaction currency stored on the journal entry with the rate applied; conversion at the effective-dated tenant rate | Decided (DEC-07) |
| ADR-012 | Tax localization | Separate country-specific tax/localization package from core accounting | Proposed |
| ADR-013 | Intercompany | Separate entity-level documents and ledgers; full automation after the MVP | Decided (later release) |
| ADR-014 | Database | PostgreSQL or SQL Server; choose before detailed persistence design | TBD |
| ADR-015 | API style | REST/OpenAPI 3.1 for the external API; in-process contracts between modules | Decided (DEC-26) |
| ADR-016 | Tenant isolation enforcement | Tenant from the session claim only; cross-tenant access answers 404 | Decided (DEC-01, DEC-02) |
| ADR-017 | Master-data identity | Tenant-scoped codes, case-insensitive and trimmed, with per-entity settings rows | Decided (DEC-05) |
| ADR-018 | Document numbering | Per-tenant, per-module, per-document-type series; gapless for financial documents | Decided (DEC-16) |
| ADR-019 | Approval model | Amount-matrix bands with ordered multi-step chains per document type, falling back to one configurable step with an optional threshold; approver differs from creator and from earlier-step approvers | Decided (DEC-17) |
| ADR-020 | Tax model | Per-entity tax codes with rate, inclusivity, accounts, and recoverability; one jurisdiction for the MVP | Decided (DEC-22) |
| ADR-021 | Material planning ownership | Manufacturing owns MRP and publishes requisition suggestions for Procurement | Decided (DEC-19) |
| ADR-022 | Landed cost | Excluded from MVP valuation; revisit before valuation schema freeze | Proposed (OI-003) |
| ADR-023 | User interface | Blazor Web App with interactive server rendering plus Tailwind CSS, consuming the REST API; the client renders a SAP Fiori (Horizon) shell and component vocabulary from design tokens in a layered stylesheet, with Ant Design CSS scoped to its own cascade layer beneath the app layer, and ships light and dark themes plus a compact density; sales, purchasing, and production lifecycles run on a Fiori kanban flow board operated by drag-and-drop, where every drop executes a lifecycle transition the REST contract defines and every drag has an equivalent keyboard-operable card action; stock balances move between storage locations by drag on a location board, sales orders are composed from an item shelf, production orders are run and completed from prefilled sheets, and inspections are worked on a quality-gate board, with the legal-entity scope remembered for the session; the client realizes the Part II requirements and adds no business rule of its own | Decided (DEC-31, DEC-34, DEC-35, DEC-36, DEC-37) |

### 20.1 Questions for the product owners

1. ~~Single-tenant or shared SaaS for the first release?~~ Resolved by DEC-01.
2. ~~Share master data across legal entities, or separate records per entity?~~ Resolved by DEC-05.
3. Which legal-entity currency and accounting localization does the first working scenario use? Tracked as **OI-001**.
4. ~~Is negative stock ever permitted?~~ Resolved by DEC-10: prohibited.
5. ~~Which inventory costing method is required?~~ Resolved by DEC-09: moving weighted average.
6. ~~How are WIP, labor, machine cost, overhead, scrap, and production variances treated?~~ Resolved by DEC-20.
7. ~~Is customer invoicing triggered by delivery, milestone, or a billing schedule?~~ Resolved by DEC-21: goods issue triggers invoicing.
8. ~~Which approval workflows and segregation-of-duties constraints are mandatory?~~ Resolved by DEC-17.
9. ~~Which items require lot tracking, expiry dates, or serial tracking?~~ Resolved by the per-item tracking policy of §27 and DEC-11.
10. Is group financial consolidation required, or is cross-company aggregation sufficient? Tracked as **OI-002**.

---

## 21. Recommended implementation sequence

The sequence below minimizes the risk of building dependent modules on unstable foundations.

### Stage 1 — Architecture and platform foundation

- Establish solution structure and module registration.
- Implement tenant, organization, legal entity, facility, warehouse, and user access scopes.
- Implement scoped authorization and audit infrastructure.
- Establish Master Data ownership and item/UOM/business-partner contracts.
- Add architecture tests and module migration conventions.

### Stage 2 — Inventory and procurement vertical slice

- Implement warehouse/location and stock status.
- Implement stock ledger, balance projection, and reservations.
- Implement purchase requisition and purchase order lifecycle.
- Implement goods receipt posting and optional quality hold.
- Prove idempotency, concurrency, and ledger reconciliation.

### Stage 3 — Manufacturing vertical slice

- Implement versioned process formula and discrete BOM/routing definitions.
- Implement shared production order lifecycle.
- Implement material reservation/issue through Inventory.
- Implement actual consumption, output, scrap, and lot genealogy.
- Implement basic production costing facts.
- Define the production-cost fact contract of DEC-20 before Stage 3 exit.

### Stage 4 — Sales and fulfillment

- Implement customer quotation/order lifecycle.
- Implement stock reservation and delivery fulfillment through Inventory.
- Implement partial delivery and sales return flows.
- Establish customer invoice request handoff to Accounting.

### Stage 5 — Accounting integration

- Implement COA, fiscal periods, journals, GL, AP, AR, cash/bank, and posting rules.
- Integrate procurement, inventory, manufacturing, and sales source events.
- Implement reversals, reconciliation, and financial reporting.
- Validate each legal entity's independent books.

### Stage 6 — Enterprise expansion

- Intercompany transactions.
- Group reporting and consolidation.
- Multi-currency and advanced tax localization.
- Fixed assets.
- Advanced MRP, capacity planning, and WMS.
- External integrations and commercial deployment hardening.

Accounting design must begin during Stage 1/2 even if the complete Accounting module is implemented later. In particular, define the COA dimensions, valuation policy, source-document references, and posting contracts before enabling financially significant operational transactions.

---

## 22. Glossary

| Term | Definition |
|---|---|
| Aggregate | A consistency boundary that protects domain invariants |
| AP | Accounts Payable; amounts owed to suppliers |
| AR | Accounts Receivable; amounts owed by customers |
| BOM | Bill of Materials; component structure required to manufacture an item |
| Bounded Context | A domain boundary with its own model and language |
| COA | Chart of Accounts; structured list of ledger accounts |
| GL | General Ledger; authoritative accounting record |
| Integration Event | A published business fact intended for other modules |
| Legal Entity | A registered company with its own financial books |
| Lot / Batch | A traceable group of units or material quantity |
| MRP | Material Requirements Planning |
| Modular Monolith | One deployable application composed of separately owned modules |
| Outbox | A persistence pattern that atomically stores business changes and messages to publish |
| Tenant | A customer boundary in a multi-tenant application |
| UOM | Unit of Measure |
| WIP | Work in Progress; partially completed production and its associated cost |
| Weighted Average Cost | Valuation method that recomputes the unit cost of an item from the value and quantity on hand after each receipt |
| Valuation Area | The scope in which one valuation applies: legal entity plus item |
| Landed Cost | Freight, duty, and handling added to the purchase price of received goods; excluded from MVP valuation |
| Quality Hold | Stock status for received or produced quantity that awaits a quality disposition |
| Planned Order | Material-planning output proposing a production or purchase quantity with pegged demand, dates, and quantities |
| Revision Pin | The immutable definition revision identifiers a released production order keeps for its whole life |
| Idempotency Key | Stable source identity that makes a retried command return the original result instead of repeating the effect |
| Read Model | A projection built from published events and used for reporting, never for transactional decisions |
| Requirement ID | The stable identifier of one normative requirement block, `REQ-<module>-<number>` or `NFR-<category>-<number>` |
| Open Issue | A question carried in §37 with an owner role, a proposed default, and its blocking status |
| Tenant Isolation | The property that no request can read or write another tenant's data, enforced from the session claim |

---

## 23. Summary of architectural recommendations

1. Deliver the product as shared SaaS: one deployment, one database, module-owned schemas, and a tenant boundary enforced on every tenant-owned table (DEC-01).
2. Separate Platform, Master Data, Inventory, Procurement, Manufacturing, Sales, Quality, Accounting, and Reporting ownership.
3. Make Legal Entity the principal boundary for accounting books and operational responsibility.
4. Make Inventory the only authority for stock quantity and movement.
5. Make Accounting the only authority for GL, AP, AR, and financial posting.
6. Keep process formulas and discrete BOM/routing definitions distinct; share the production-order lifecycle where it makes business sense.
7. Use explicit module contracts, integration events, outbox/inbox, and idempotency for reliable cross-module behavior.
8. Keep the first release a modular monolith with a single relational database and module-owned schemas.
9. Define accounting, costing, and inventory invariants before implementing cross-module posting.
10. Validate the architecture through vertical end-to-end workflows, not isolated CRUD screens.
11. Treat the requirements of Part II as normative and trace every one of them through the matrix in §38.

**Document status:** This version is a proposed logical architecture baseline. It should be reviewed with the product partner and updated through versioned decisions before physical schema and API contracts are finalized.

---

# Part II — Requirements

## 24. Requirement conventions

#### 24.1 Purpose and authority

Part I describes the domain model, the module boundaries, and the integration rules. Part II is normative. It states what the product shall do, who performs each action, under which preconditions, with which observable outcome, and how compliance is verified.

Every clause in Part II cites Part I rather than restating it. Where Part II and Part I disagree, Part II governs (§1). Part II contains no unresolved placeholder: questions that remain genuinely open are carried in §37 with an owner role, a proposed default, and a blocking status, and the requirements that depend on them are written against the proposed default.

#### 24.2 Decision register

The decisions below are normative for the whole product. Every requirement conforms to them; a requirement that contradicts one is a defect. A decision is changed by editing its row here and the architecture decision record it corresponds to in §20, in the same change.

| ID | Decision |
|---|---|
| DEC-01 | Shared SaaS: one deployment per environment, one relational database, one schema per module; every tenant-owned table carries a non-null `tenant_id`. Database engine remains ADR-014. |
| DEC-02 | Tenant context comes only from the authenticated session claim. Client-supplied tenant identifiers are ignored. Cross-tenant reads and writes return `PLATFORM_RESOURCE_NOT_FOUND` (404) to prevent enumeration. |
| DEC-03 | Membership is per tenant. Role assignments are scoped to organization, legal entity, facility, or warehouse. A scoped assignment applies to that scope and all descendants, never upward. Permissions are `<resource>.<action>` with a kebab-case resource. |
| DEC-04 | Tenant provisioning is sales-led by a platform operator; there is no self-service signup in the MVP. Provisioning creates tenant, organization, first legal entity, default warehouse plus default storage location, COA template, monthly fiscal calendar, and default document series. |
| DEC-05 | Master-data identity (Item, Business Partner, UOM, Item Category) is tenant-scoped; codes are unique per tenant, case-insensitive, and trimmed. Legal-entity-specific settings are separate rows. There is no per-record scope switch. Resolves ADR-003. |
| DEC-06 | Monetary amounts are `decimal(19,4)` plus an ISO 4217 currency code stored with every amount; quantities are `decimal(18,6)`; rates are `decimal(18,8)`. Rounding is half-up to the currency's minor units at posting; tax is computed per line. |
| DEC-07 | One base currency per legal entity; the general ledger stores base-currency amounts. A posting may carry a transaction currency different from the base when an exchange rate for the pair is effective on the posting date: amounts convert at that rate, and the entry records the transaction currency and rate. Without a rate the posting is rejected with `ACCOUNTING_CURRENCY_UNSUPPORTED`. Purchase orders may be denominated in a transaction currency; goods receipts convert line values at the receipt-date rate. AP/AR documents may be denominated in a transaction currency: their journals convert at the document-date rate, allocations must match the invoice currency, and a payment whose rate moved since the invoice books the settlement difference to the FX_GAIN_LOSS account. Open foreign-currency AP/AR balances revalue at period end against the same account, carrying amounts tracked per document. Financial statements translate into a presentation currency at the rate effective on the statement date. Resolves ADR-011. |
| DEC-08 | All timestamps are UTC. Each legal entity has an IANA timezone that defines business dates, document dates, and fiscal-period boundaries. |
| DEC-09 | Inventory valuation is moving weighted average per (legal entity, item). Valuation updates on every stock-affecting posting. Landed cost carried on a goods receipt line is capitalized into the receipt value at posting. |
| DEC-10 | Negative stock is prohibited and over-issue is rejected. There is no configuration flag in the MVP. |
| DEC-11 | Stock balance key: tenant, legal entity, item, warehouse, storage location (mandatory; a default location is auto-created per warehouse), lot (lot-tracked items only), serial (serial-tracked items only), stock status, ownership (owned, or consignment with the owning party). Consignment stock values separately, posts no journal, and is excluded from availability. |
| DEC-12 | Stock status transitions: `available` → `quality_hold`, `blocked`, or `scrap`; `quality_hold` → `available`, `blocked`, or `scrap`; `blocked` → `available` or `scrap`; `in_transit` → `available` on destination receipt; `scrap` is terminal. A reservation is a separate fact, never a status. |
| DEC-13 | Quality gate: Quality exposes `RequiresInspection(itemId, sourceType, legalEntityId)`. Inventory calls it during goods-receipt and sales-return receipt posting and records `quality_hold` when the answer is true; the answer includes the active plan identifier and its current revision identifier and becomes false when the plan is inactive. Production-output posting does not automatically require inspection: the contract returns false for production output and production-output inspections are on demand. Release happens only through `ApplyDisposition`. |
| DEC-14 | Quantity authority: posted Inventory movements are authoritative. Procurement, Sales, and Manufacturing store event-driven quantity projections. Commercial documents never mutate stock. A daily reconciliation job reports projection drift. |
| DEC-15 | Posting consistency: the Accounting posting request is a synchronous in-process contract inside the source database transaction, and the source posting fails when Accounting rejects. The outbox carries facts to Reporting only. Idempotency key is `<module>:<docType>:<docId>:<version>`. Resolves ADR-010. |
| DEC-16 | Document numbering: `DocumentSeries(tenant, module, docType, legalEntity)`; format `{PREFIX}-{YYYY}-{NNNNNN}`. Financial documents are gapless and allocated under row lock inside the posting transaction; non-financial documents tolerate gaps. |
| DEC-17 | Approval: per document type and legal entity, an amount matrix of bands (greatest minimum not exceeding the amount wins) defines an ordered chain of one to five approver roles; without a matching band the single-step configuration with its amount threshold applies. Steps decide in order, the requestor cannot decide any step, and the same user cannot decide two steps (`WORKFLOW_SELF_APPROVAL_FORBIDDEN`). |
| DEC-18 | Definition revisions: a released production order pins its formula, BOM, and routing revision IDs. A referenced revision is immutable. There is at most one active revision per item and definition type, and revision selection is explicit. Resolves ADR-008. |
| DEC-19 | MRP is owned by Manufacturing: time-phased netting over a configured horizon from confirmed and partially delivered sales demand, open production demand, open purchase orders, and stock. Outputs are planned orders with action `produce` or `purchase` that require explicit planner confirmation; buy-item shortages are submitted synchronously to Procurement through `IPurchaseRequisitionSuggester` to create `Draft` requisitions with pegged demand and zero approval instances,     while `PurchaseRequisitionSuggested` remains published for reporting and webhooks. Item company settings carry safety stock (projected stock floor in netting), minimum order quantity, and lot multiple (planned quantities round up to the multiple) for lot-sizing. Capacity planning is load-versus-available only: work-center calendars (weekly minutes per weekday with dated exceptions such as holidays) against planned operation load (setup plus run time times planned quantity, attributed to the planned start date) and recorded labor/machine actuals; overloaded days are flagged, but no finite scheduling or rescheduling is performed. |
| DEC-20 | Production costing: actual-cost WIP is material issued at valuation plus labor and machine time at work-center rates plus an overhead percentage applied to labor and machine cost. Output is valued at accumulated actual WIP. WIP remaining at order close posts to the variance account. There is no standard cost in the MVP. Resolves ADR-009. |
| DEC-21 | Customer invoicing is triggered by goods issue; partial delivery produces a partial invoice. The credit check happens at order confirmation against Accounting AR exposure. |
| DEC-22 | Tax: per-legal-entity tax codes with rate, inclusive or exclusive flag, input account, output account, and a recoverable flag. One tax jurisdiction per legal entity in the MVP. |
| DEC-23 | Fiscal periods are monthly with at most one open posting period per legal entity. Closing is blocked while unposted posting requests or draft journals exist. Reopening requires `accounting.period.reopen` and writes an audit record. |
| DEC-24 | Reporting: financial statements read Accounting at request time; operational read models refresh within 5 minutes. Every report states tenant, legal-entity scope, currency, and as-of time. Reporting has no write path. |
| DEC-25 | Audit: append-only audit log for approvals, postings, reversals, status transitions, role and permission changes, and configuration changes. Retention is 7 years. No passwords and no full PII payloads. |
| DEC-26 | API: REST/OpenAPI 3.1 under `/api/v1`; errors use RFC 9457 `application/problem+json`. `Idempotency-Key` is required on POSTs that create financial or stock effects. Optimistic concurrency uses `version` with `If-Match`. Cursor pagination with page size at most 200. |
| DEC-27 | Localization: en-US only, i18n-ready with all strings externalized, and no right-to-left requirement in the MVP. |
| DEC-28 | Posted and financial records are never deleted. Master data is deactivated, not deleted. Ledger tables carry no soft-delete column. |
| DEC-29 | Concurrency: aggregates carry a `version` column with optimistic concurrency. Stock availability is checked and applied under row lock inside the posting transaction; a conflicting reservation is retried once, then fails with `INVENTORY_CONCURRENCY_CONFLICT`. |
| DEC-30 | Observability: structured JSON logs with correlation ID and tenant ID and no PII; outbox lag alert threshold 60 s; every integration event is replayable by event ID. |
| DEC-31 | User interface: a Blazor Web App with interactive server rendering and Tailwind CSS in a declared cascade layer order (`theme, base, antd, app, components, utilities`), rendering a SAP Fiori (Horizon) shell, overview page, list report, and object page vocabulary from design tokens in `Styles/theme.css`; every component style is a Tailwind utility class written on the markup, and only three stylesheets remain besides the token sheet — `Styles/base.css` (element defaults, focus, scrollbars, reduced motion), `Styles/components/antd.css` (Ant Design overrides in the component layer), and `Styles/app.css` (layer order and imports) — with no component-specific stylesheet; Ant Design styles are admitted only inside the `antd` layer so app and utility layers always win; light and dark themes plus a compact row density are user-selectable and persisted in browser storage; the sales-order, purchase-order, and production-order lifecycles run on a Fiori kanban flow board whose drops execute only lifecycle transitions that the REST contract defines, and every drop has an equivalent keyboard-operable card action; in its own project, consuming the REST contract of DEC-26. The client realizes the functional requirements of §26–§34 and adds no business rule of its own; its keyboard and accessibility conformance is verified against `NFR-USAB-001`, `NFR-USAB-002`, and `NFR-USAB-004`, and its direct-manipulation and workspace-scope conformance against `REQ-SYS-015` to `REQ-SYS-020`, in the release that accepts the client. |
| DEC-32 | Platform scope and sign-in selection: a platform operator holds a role assignment whose scope is the platform, needs no membership, and answers `platform.*` permissions against the platform itself; every other identity signs in against exactly one membership. Sign-in binds the tenant when the identity holds one active membership, accepts an explicit tenant code when it holds several, and otherwise rejects with `PLATFORM_MEMBERSHIP_SELECTION_REQUIRED`. |
| DEC-33 | Outbound integration hub: tenant-scoped webhook subscriptions are fed by published events that each business module pushes from its transactional outbox to the Platform delivery queue; the hub never reads a module outbox table. A subscription carries a name, an HTTPS endpoint with no userinfo or fragment (HTTP loopback and private addresses are accepted for development testing), a non-empty set of event types from the published catalog or exactly `*`, a signing secret, an active flag, and a version; a tenant holds at most 20. Deliveries are signed HMAC-SHA256 over the exact body bytes, retried up to eight attempts at 1m, 5m, 15m, 1h, 6h, 12h, and 24h, and recorded in a delivery log with status, attempt count, response status, and last error; a failed delivery is manually retryable. The permission is `platform.integration.manage`. |
| DEC-34 | Direct manipulation: the console's Flow board groups sales orders, purchase orders, and production orders into lifecycle lanes and lets an operator drag a document to a lane that represents a legal next status. A drop issues exactly the lifecycle request that the owning module's REST contract defines, with the current `version` in `If-Match`; the card takes the status and version the API returns. The client never derives, predicts, caches, or persists a business status itself; a drop to a lane that is not a legal next status sends no request, and a rejected transition leaves the card in its lane with the problem detail shown and the board reloaded on a version conflict. Every drop is mirrored by a keyboard-operable action on the same card. A drop whose transition needs data the card does not carry — a delivery's warehouse and ship date, or a receipt's warehouse, storage location, and tracking codes — opens a prefilled action sheet, and nothing is sent until the operator posts that sheet. The Flow board is a view over existing module contracts, not a new write path, and the launchpad order and pinned apps are browser-local presentation preferences only. |
| DEC-35 | Direct stock movement: the console's stock moves board groups stock by storage location and moves balances by direct manipulation. A drop between locations issues exactly one `POST /stock-transfers`; the stock stays `in_transit` until the destination receives it through the Transfers surface, whose receipt action is the only second leg, so no second transfer is ever created. A drop of a stock card onto another status permitted by DEC-12 issues one `POST /stock-dispositions` with the target status and a reference, and the server derives the source status from the affected balance and accepts only a permitted DEC-12 transition; releasing `quality_hold` requires a real Quality inspection or nonconformance reference verified through `IQualityReferenceReader.VerifyDisposition`, and absent or unknown references are rejected with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`. `in_transit` and `scrap` are terminal for this board, and every other offered status move is a permitted transition the endpoint accepts. The client never edits a stock balance, and every drag is mirrored by a keyboard-operable command. |
| DEC-36 | Drag-to-compose: the console composes a sales order on a canvas where the operator drags customer and item cards from a shelf into an order tray. The tray exists only in client memory; no request is sent until the operator presses Create order, which posts the same `POST /sales-orders` payload as the list-report form with an explicit quantity and unit price per line and the warehouse's default storage location. Dropping an item already in the tray raises that line's quantity instead of adding a second line. A rejected create leaves the tray intact and shows the problem. Every drag is mirrored by a click action on the same card. |
| DEC-37 | Workspace scope: the console remembers the legal entity selected in any module for the life of the interactive session and uses it as the default scope when another module opens without an explicit entity argument. An explicit query argument still wins. The remembered scope is presentation state only: it is never sent as a tenant, legal-entity, or permission field, the API continues to resolve tenant and access from the session, and a remembered entity that is inactive or invisible falls back to the first active legal entity. A new session starts from the first active legal entity. |
| DEC-38 | Production execution: dropping a released production order on the in-progress lane opens a run sheet that books the remaining material issue, reports every open operation to its planned quantity, and reports the remaining output in the order's base UoM; nothing posts until the operator presses Post run. Dropping an in-progress order on the completed lane calls the completion rule with `If-Match`. The client never invents consumption or output quantities, a rejected step leaves the sheet open, and a retry reuses the run's idempotency keys and skips the steps already posted. Completion remains a separate explicit step so held output can be inspected first. |
| DEC-39 | Quality gates: inspections are grouped in pending, in-progress, passed, failed, released, and disposed lanes. Dropping a pending or in-progress inspection on the passed or failed lane opens a result sheet that records the remaining characteristics against the pinned plan revision; the resulting status is the one the API computes from the measured values, not the lane the operator aimed at. Dropping a passed inspection on the released lane posts the release disposition; dropping a failed inspection on the disposed lane records dispositions for its open nonconformances. The released lane is derived from the inspection read model's active release state returned by the API, the disposed lane is derived from the inspection's closed nonconformances, and a released inspection offers an explicit reverse-release action that returns the quantity to quality hold; the stock and the inspection status remain owned by the API. |
| DEC-40 | Lifecycle chains: each Flow board card offers the one action that settles its document, runs the remaining transitions in documented order behind a single confirmation that lists them, reports each step as done, skipped, failed, or waiting, stops at the first API rejection while keeping what already posted, names the rejection and the page that resolves it, and never passes a quality hold. Approval stays with someone other than the raiser. |
| DEC-41 | Demonstration workspace: in Development, with the `Demo:Enabled` switch on, the API seeds one tenant with two legal entities in different base currencies, an operator and a second approver, master data, and documents spread across every lifecycle stage; the seed converges, so a rerun issues reads only, and no other environment seeds. |
| DEC-42 | Directed warehouse work: storage locations carry a zone, an optional capacity, and putaway/pick priorities (lower preferred). Putaway suggestions rank active locations by preferred location, putaway priority, then occupancy, excluding locations without capacity. Pick tasks allocate available owned stock by pick priority then lot expiry and post their goods issue on completion; allocations are advisory until completion posts. |
| DEC-43 | Fixed assets live in Accounting: a register records cost, salvage, useful life in months, and the asset, accumulated depreciation, and depreciation expense accounts per asset. Straight-line depreciation runs through a date post one journal per run; registration posts nothing (acquisition is booked through payables or a manual journal). Disposal catches up depreciation through the disposal month, then posts proceeds, accumulated depreciation, and the gain or loss against net book value. |
| DEC-44 | Intercompany trading links by reference: a partner may represent a legal entity of the tenant, and a sales or purchase order may record the counterpart legal entity plus the mirror order identifier at creation or through its link endpoint under `If-Match`. The intercompany report proposes receivable/payable eliminations (the lesser open balance per pair and currency) with unmatched remainders; revenue and purchase eliminations beyond open balances, profit-in-inventory elimination, and group currency translation remain out of scope. Group summaries keep arithmetic aggregation (REQ-RPT-005); the separate intercompany report carries `consolidation: false`. |
| DEC-45 | Jurisdiction tax-report mapping: every tax code carries a two-letter jurisdiction (defaulting to its legal entity's country) and a report code naming the tax-return line or box it reports under (defaulting to the code itself). Posted tax transactions snapshot both fields, so remapping a code never rewrites history; the tax report groups by jurisdiction and report code and states the period net payable (output tax minus recoverable input tax). Legacy transactions without a snapshot report under the legal entity jurisdiction and their own code. |

#### 24.3 Identifier scheme

| Identifier | Shape | Where defined | Where used |
|---|---|---|---|
| Requirement | `REQ-<MOD>-<NNN>` | Once, as a `####` heading in §25–§34 | Cited by use cases, by other requirements, and in the §38 matrix |
| Non-functional requirement | `NFR-<CAT>-<NNN>` | Once, as a `####` heading in §35 | Cited in §36 gates and in the §38 matrix |
| Use case | `UC-<MOD>-<NN>` | Once, as a `####` heading in §26–§34 | Cited by `Source.` fields and in the §38 matrix |
| Business invariant | `IV-<TOKEN>-<NN>` | Once, in §16 | Cited by `Source.` fields and in the §38 matrix |
| Decision | `DEC-<NN>` | Once, in §24.2 | Cited by requirements, by §20 records, and by §37 |
| Open issue | `OI-<NNN>` | Once, in §37 | Cited by the requirements that adopt its default |

Numbers are assigned in document order within a prefix. A number is never reused or renumbered after this baseline; a withdrawn requirement keeps its identifier and is marked withdrawn in §38.

#### 24.4 Module tokens

The module token of a requirement and of its use cases is fixed by clause. The error-code prefix is not always identical to the module token, because Platform and the system-wide requirements share one code namespace and some codes are reusable across modules.

| Clause | Scope | Use-case prefix | Requirement prefix | Error-code prefix | Relevant invariants |
|---|---|---|---|---|---|
| 25 | System-wide | — | `REQ-SYS` | `PLATFORM` | `IV-ORG`, `IV-WF` |
| 26 | Platform & Administration | `UC-PLT` | `REQ-PLT` | `PLATFORM` | `IV-ORG`, `IV-WF` |
| 27 | Master Data | `UC-MDM` | `REQ-MDM` | `MASTERDATA` | — |
| 28 | Inventory & Warehouse | `UC-INV` | `REQ-INV` | `INVENTORY` | `IV-INV` |
| 29 | Procurement | `UC-PRC` | `REQ-PRC` | `PROCUREMENT` | `IV-WF` |
| 30 | Manufacturing | `UC-MFD` | `REQ-MFD` | `MANUFACTURING` | `IV-MFG` |
| 31 | Sales | `UC-SLS` | `REQ-SLS` | `SALES` | `IV-WF` |
| 32 | Quality Management | `UC-QLT` | `REQ-QLT` | `QUALITY` | — |
| 33 | Accounting | `UC-ACC` | `REQ-ACC` | `ACCOUNTING` | `IV-ACC` |
| 34 | Reporting & Analytics | `UC-RPT` | `REQ-RPT` | `REPORTING` | — |
| 35 | Non-functional | — | `NFR` | — | — |

Approval and segregation-of-duties codes use the `WORKFLOW` prefix in every module. A validation code that several modules need is defined once in §25 and cited by identifier from the module clauses.

#### 24.5 Requirement block template

Every functional and non-functional requirement is one block with exactly this shape, in this order, and with these labels.

```markdown
#### REQ-<MOD>-<NNN> — <short name of the requirement>

**Requirement.** The system shall <one normative behaviour>.

**Priority.** MVP
**Verification.** <Test | Demonstration | Analysis | Inspection>
**Acceptance.**
- Given <state>, <observable outcome> with <quantity, status name, stored value, or error code>.
- <Further observable outcome, at most three more>.
**Source.** §<clause>; DEC-<NN>; IV-<TOKEN>-<NN>
```

Field rules:

- `Requirement.` holds exactly one `shall` sentence, active voice, naming the actor only when the actor is not the system.
- `Priority.` is exactly `MVP` or `Later`, as defined in §24.7.
- `Verification.` is exactly one of `Test`, `Demonstration`, `Analysis`, `Inspection`, as defined in §24.8.
- `Acceptance.` holds one to four bullets. Each bullet states an observable outcome with a concrete quantity, status, error code, or stored value. A bullet that only repeats the requirement is a defect.
- `Source.` cites at least one of: a Part I clause (`§6.4`), a decision (`DEC-14`), a business invariant (`IV-INV-03`), or a use case of the same clause (`UC-INV-02`). Citations resolve to headings and identifiers that exist; a filled block appears in §25.1.
- Blocks are separated by one blank line and are never nested inside a list.

The heading text after the dash is a short name in sentence case with no trailing period. It is stable: the matrix in §38 keys on the identifier.

#### 24.6 Use-case block template

```markdown
#### UC-<MOD>-<NN> — <short name of the use case>

**Primary actor.** <human role or system actor>
**Trigger.** A released production order requests material.
**Preconditions.**
- The production order is `Released` and the operator is authorized for the legal entity and warehouse.
**Main flow.**
1. The operator selects the production order and the material requirement lines.
2. The system computes the eligible available quantity for each stock key.
3. The operator confirms the issue quantity and the source storage location.
4. The system posts the stock issue and returns the movement references.
**Alternate flows.**
- 3a. The requested quantity exceeds the eligible available quantity: the issue is rejected with `INVENTORY_INSUFFICIENT_AVAILABLE` and nothing posts.
- 3b. The item is lot-tracked and no lot is selected: the issue is rejected with `INVENTORY_LOT_REQUIRED`.
**Postconditions.**
- Stock ledger entries exist for every issued line, and the production order's issued quantity projection is updated.
**Requirements.** REQ-INV-004, REQ-INV-011
```

Rules: `Main flow.` steps are numbered and express user intent, not screen layout. `Alternate flows.` steps are labelled with the main-flow step they branch from. `Requirements.` lists only identifiers that exist in the same clause, and every requirement in a module is listed by at least one use case of that module.

#### 24.7 Priority

| Priority | Meaning | Release gate |
|---|---|---|
| `MVP` | Required for the first commercial release: implementation stages 1–5 of §21 | In scope of the §36 gate |
| `Later` | Belongs to stage 6 of §21 or explicitly deferred by a decision | Excluded from the gate; listed in release notes |

A requirement whose implementation stage is ambiguous is `MVP`. A `Later` requirement cites the decision or open issue that defers it in its `Source.` field.

#### 24.8 Verification methods

| Method | Meaning | Evidence accepted at release |
|---|---|---|
| `Test` | A scripted manual end-to-end run observes the behaviour and can fail (the repository ships no test project; verification is manual against the running API and database per `AGENTS.md`) | A recorded run, tagged with the requirement identifier, on the release candidate |
| `Demonstration` | A scripted manual run shows the behaviour on a built system | A recorded run of the scripted steps on the release candidate |
| `Analysis` | A model, measurement, or calculation shows the property holds | A written analysis with its inputs and result, stored with the release record |
| `Inspection` | Review of the artifact against a stated checklist shows the property | A signed review record naming artifact, checklist, and reviewer |

Every `Test` requirement has at least one recorded manual end-to-end scenario whose release record carries the requirement identifier (§36.2).

#### 24.9 Wording rules

1. One `shall` per requirement block. Use cases, acceptance criteria, and notes describe behaviour without a second normative sentence.
2. Requirement text is free of hedging and permissive modal verbs, of open-ended enumerations, of appeals to judgement, and of unspecified qualifiers.
3. Every noun that names a business object is the term used in §22 or in the owning module's concept list.
4. Quantities, limits, thresholds, status names, permission names, and error codes appear literally, never as "the configured value" without a defined default.
5. A cross-module effect names the module that owns it and the contract field it uses, for example "requests the issue through Inventory".
6. An error code names the condition that caused the rejection, in the form `<PREFIX>_<CONDITION>`. Two different conditions never share a code.
7. A requirement never restates Part I prose. It cites the clause instead.
8. Time, money, and quantity appear with their unit or currency scope. Dates are business dates unless stated as timestamps.

#### 24.10 Traceability contract

Every requirement appears exactly once in the matrix of §38, with its use case, its Part I source, its invariant where one applies, and its verification method. Every use case appears at least once. Every invariant of §16 appears at least once. Coverage is a release gate (§36.4), not a reporting nicety: an identifier that exists in a clause and not in the matrix fails the build check described in §36.5.

#### 24.11 Change control

A change to a requirement after this baseline edits the requirement block, its matrix row, and any decision or open issue it contradicts, in one change. A change to a decision edits §24.2 and the §20 record together. New requirements take the next free number in their prefix. A removed requirement is marked withdrawn in §38 with the reason, so that its identifier is never reused.

## 25. System-wide requirements

These requirements bind every module. Module clauses cite them instead of restating them. Where a module needs a narrower rule, it adds a module requirement and cites the system-wide requirement in its `Source.` field.

#### 25.1 Tenancy and data isolation

#### REQ-SYS-001 — Tenant context comes only from the session claim

**Requirement.** The system shall derive the active tenant for every request from the authenticated session claim, ignoring any tenant identifier supplied in the request path, query string, headers, or body.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A request carrying `tenant_id` of another tenant in the body and a valid session for tenant A is served with tenant A data, and the supplied value is not logged as the active tenant.
- A request whose session carries no tenant claim is rejected with `PLATFORM_TENANT_CONTEXT_MISSING` and no data is read.
- A service-to-service call without a tenant claim is rejected with `PLATFORM_TENANT_CONTEXT_MISSING`.
**Source.** §2.1; §16.1; DEC-02

#### REQ-SYS-002 — Cross-tenant access is indistinguishable from absence

**Requirement.** The system shall answer every read or write that targets a record of another tenant with `PLATFORM_RESOURCE_NOT_FOUND` and the 404 status, never 403.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Fetching a purchase order identifier that exists in another tenant returns 404 `PLATFORM_RESOURCE_NOT_FOUND` with no field of the record echoed.
- Updating a record of another tenant returns 404 `PLATFORM_RESOURCE_NOT_FOUND` and leaves the record unchanged.
- A tenant administrator of tenant A receives the same 404 for an identifier that does not exist at all and for one that exists in tenant B.
**Source.** §16.1; DEC-02

#### REQ-SYS-003 — Every tenant-owned table is tenant-qualified

**Requirement.** The system shall store a non-null `tenant_id` on every tenant-owned table, include it in the leading position of every unique index and every access-path index of those tables, and reject tenant-free reference data that is mutable across tenants. Definitionally global catalog data is exempt: `reporting.kpi_definitions` (seeded by Reporting migrations only, REQ-RPT-010) and the Platform permission catalog (defined in code; it holds no tenant rows).

**Priority.** MVP
**Verification.** Inspection
**Acceptance.**
- Schema inspection shows `tenant_id` non-null with a foreign key to the tenant table on all tables of the `master_data`, `inventory`, `procurement`, `manufacturing`, `sales`, `quality`, and `accounting` schemas, and on `reporting` tables other than the exempt global catalog `reporting.kpi_definitions`.
- Schema inspection shows no unique constraint on a business code that omits `tenant_id`.
- A migration that adds a tenant-owned table without the column fails the architecture check in the build.
**Source.** §5.3; §18.1; DEC-01, DEC-05

#### 25.2 Identity, session, and authorization

#### REQ-SYS-004 — Password authentication with tenant-enforced second factor

**Requirement.** The system shall authenticate a user by email address and password, store passwords only as Argon2id hashes, and require an RFC 6238 TOTP second factor whenever the tenant's `mfa_policy` is `required`, verifying a supplied code under the `optional` policy as well.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A stored password row contains an Argon2id hash with its parameters and no reversible representation of the password.
- With the tenant policy `mfa_policy = required`, a correct password without a TOTP code or with an unconfirmed TOTP enrollment returns 401 `PLATFORM_MFA_REQUIRED`, issues no token, and does not count as a failed attempt.
- With the tenant policy `required`, an invalid TOTP code or a code from an already-used 30-second time step returns 401 `PLATFORM_MFA_INVALID`, counts as a failure, and issues no token; TOTP verification accepts the current step and one step either side.
- With the tenant policy `optional`, a sign-in without a TOTP code succeeds; a supplied code is verified and an invalid or replayed code returns 401 `PLATFORM_MFA_INVALID`.
- A user enrolls TOTP with `POST /api/v1/users/current/totp/enroll`, which returns `secret` and `otpauthUri` without confirming the factor, and confirms it with `POST /api/v1/users/current/totp/confirm` carrying the 6-digit code. Enrolling when already confirmed is rejected with `PLATFORM_MFA_ALREADY_ENROLLED`; confirming without an enrollment is rejected with `PLATFORM_MFA_NOT_ENROLLED`.
- A tenant administrator holding `platform.user.manage` resets a user's TOTP with `POST /api/v1/users/{userId}/totp/reset`, which clears the secret, confirmation, and last-used step, revokes the user's active sessions, and records an audit entry.
- Five consecutive password or invalid/replayed MFA failures for one email address within 15 minutes lock further attempts for 15 minutes with 401 `PLATFORM_AUTHENTICATION_LOCKED`; a successful sign-in clears the failure counter.
- A wrong password for an unlocked account returns `PLATFORM_CREDENTIALS_INVALID` without disclosing whether the email address exists.
- With `Oidc` configured (authority, client, redirect), `GET /api/v1/auth/oidc/login` starts the authorization-code flow with state and nonce cookies; the callback validates the identity token signature, issuer, audience, lifetime, and nonce, links or creates the user by verified email, and redirects with a two-minute single-use code that `POST /api/v1/sessions/exchange` redeems for the same session password sign-in issues, without a TOTP challenge because the provider owns MFA.
**Source.** §4.3; §16.1; DEC-25

#### REQ-SYS-005 — Session lifetimes and revocation

**Requirement.** The system shall issue access tokens, refresh tokens, and idle expiry using the tenant's `access_token_minutes`, `refresh_token_hours`, and `idle_timeout_minutes` settings (15 minutes, 8 hours, and 30 minutes for the platform scope or when no tenant policy applies), enforce the shorter of each stored expiry and the tenant's current policy on every authenticated request, refresh the idle expiry on authenticated activity, and terminate every session of a membership when that membership is suspended or the user is deactivated.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A request after the access token lifetime (15 minutes by default, or the tenant's `access_token_minutes`) returns 401 `PLATFORM_SESSION_EXPIRED`.
- A refresh attempt after the refresh lifetime (8 hours by default, or the tenant's `refresh_token_hours`) or after the idle timeout returns 401 `PLATFORM_SESSION_EXPIRED`.
- Shortening a tenant's access, refresh, or idle limit expires an existing session on its next request once the new limit has elapsed, returning 401 `PLATFORM_SESSION_EXPIRED`, even when the stored expiry is later.
- Suspending a membership, deactivating the user, or revoking the session invalidates the access token and refresh token on the next request, returning 401 `PLATFORM_SESSION_REVOKED`.
- A session idle for longer than the tenant's `idle_timeout_minutes` (30 minutes by default) is rejected on the next request even when the access token has not yet expired; each authenticated request advances `last_activity_at` and sets `idle_expires_at` to now plus the current idle limit.
- Platform-scope sessions use the global authentication defaults because no tenant policy applies.
**Source.** §4.1; §4.3; DEC-03

#### REQ-SYS-006 — Every protected operation evaluates permission and scope

**Requirement.** The system shall evaluate the caller's permission for the operation and the organizational scope of the target record on every protected operation, denying the operation when either check fails.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A user holding `purchase-order.approve` at legal entity A receives `PLATFORM_SCOPE_FORBIDDEN` when approving an order of legal entity B.
- A user holding `purchase-order.approve` at organization scope approves an order of any legal entity inside that organization and is denied for an entity outside it.
- A user holding `purchase-order.read` but not `purchase-order.approve` receives `PLATFORM_PERMISSION_DENIED` on the approval endpoint.
- A warehouse-scoped role reads stock of its own warehouse and receives `PLATFORM_SCOPE_FORBIDDEN` for a sibling warehouse.
**Source.** §4.3; §16.1; DEC-03

#### REQ-SYS-007 — Segregation of duties blocks self-approval

**Requirement.** The system shall reject an approval attempt when the acting user is the creator of the document under approval.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A user who created a purchase order and then submits the approval step receives `WORKFLOW_SELF_APPROVAL_FORBIDDEN` and the document stays `PendingApproval`.
- The same user is permitted to approve a document created by another user at the same scope.
- A delegated approval recorded on behalf of the creator is rejected with `WORKFLOW_SELF_APPROVAL_FORBIDDEN`.
**Source.** §16.5; DEC-17

#### 25.3 Provisioning

#### REQ-SYS-008 — Provisioning produces a usable tenant in one operation

**Requirement.** The system shall provision, in one operation keyed by a provisioning request key, a tenant, its organization, its first legal entity, a default warehouse with a default storage location, a chart-of-accounts template, a monthly fiscal calendar, and the default document series for every document type of the MVP. The Platform rows commit in one transaction; the accounting foundation (chart of accounts and fiscal calendar) is completed asynchronously by the idempotent Platform provisioning consumer from the `TenantProvisioningRequested` outbox event, so a failure after the Platform commit is resumed by consumer retry or by replaying the same request key, never by a second tenant.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A completed provisioning request yields exactly one tenant, one organization, one legal entity, one warehouse with one storage location, one COA with the template accounts, twelve fiscal periods of the current year, and one series per MVP document type including Inventory `cycle_count` with prefix `CC`.
- Replaying the same provisioning request key returns the original tenant identifier and creates no second tenant, organization, or series.
- A provisioning request that fails before the Platform commit leaves no tenant, organization, legal entity, or series behind; a failure in the asynchronous accounting foundation leaves the committed tenant intact, and replaying the same request key with the same payload re-enqueues the foundation without creating a second tenant, organization, legal entity, or series.
- Replaying a committed provisioning request key with a different payload answers `PLATFORM_PROVISIONING_KEY_REUSED` before any accounting foundation row is created for it.
**Source.** §4.1; §21 Stage 1; DEC-04, DEC-16

#### 25.4 Document numbering

#### REQ-SYS-009 — Document numbers are allocated from a tenant series and financial numbers are gapless

**Requirement.** The system shall allocate every document number from the series configured for tenant, module, document type, and legal entity in the format `{PREFIX}-{YYYY}-{NNNNNN}`, allocating financial document numbers under row lock inside the posting transaction so that no number is skipped.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- The first purchase order of legal entity A in 2026 receives `PO-2026-000001`, and the next receives `PO-2026-000002`.
- A posting transaction that rolls back after number allocation leaves the financial series unchanged, and the next successful post takes that number.
- Two concurrent posts of the same financial document type in one legal entity receive consecutive distinct numbers with no gap.
- A document type without a configured series in the legal entity is rejected with `PLATFORM_DOCUMENT_SERIES_MISSING`, and exhausting the six-digit sequence returns `PLATFORM_DOCUMENT_SERIES_EXHAUSTED` instead of wrapping.
**Source.** §4.1; DEC-16

#### 25.5 Approval

#### REQ-SYS-010 — One approval step with an optional amount threshold

**Requirement.** The system shall apply at most one approval step to a document type, require that step when the document amount reaches the configured threshold, and return a rejected document to `Draft` with the rejection reason recorded.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With a threshold of 10,000.0000 in the legal-entity currency, a purchase order of 9,999.9999 moves from `Submitted` to `Approved` without an approval step.
- A purchase order of 10,000.0000 becomes `PendingApproval` and stays there until an authorized approver acts.
- Rejection moves the document to `Draft`, stores the reason and the approver, and clears the pending approval instance.
- A document type configured with two approval steps is rejected at configuration save with `WORKFLOW_APPROVAL_STEPS_UNSUPPORTED`.
**Source.** §16.5; §21 Stage 2; DEC-17

#### 25.6 Audit

#### REQ-SYS-011 — The audit log is append-only with seven-year retention

**Requirement.** The system shall append an audit record for every approval, posting, reversal, stock-status transition, role or permission change, and configuration change, and reject every update and every delete against the audit store.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An approval writes one audit record carrying actor, tenant, scope, entity type, entity identifier, before value, after value, and correlation ID.
- An attempted `UPDATE` or `DELETE` on the audit store is rejected by the database and reported as `PLATFORM_AUDIT_WRITE_FORBIDDEN`.
- An audit record for a role assignment change survives deletion of the role it names, because the record stores the role code as text.
- Records older than 7 years are the only ones eligible for removal, and removal runs as a scheduled, audited job.
**Source.** §16.5; §2.2 rule 9; DEC-25

#### 25.7 Numeric, currency, and time rules

#### REQ-SYS-012 — Money, quantities, and rates use fixed precision and a stated currency

**Requirement.** The system shall store monetary amounts as `decimal(19,4)` with an ISO 4217 currency code, quantities as `decimal(18,6)`, and rates as `decimal(18,8)`, rounding monetary results half-up to the currency's minor units at posting.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A unit price of 3.33335 with quantity 3 produces a line amount of 10.0001 at four decimals and a posted amount of 10.00 for a currency with two minor units.
- An amount stored without a currency code is rejected by the database constraint.
- Recalculating a stored amount from its stored inputs and currency reproduces the stored value exactly.
- A quantity of 1.0000005 is rejected or rounded to 1.000001 according to the storage precision, and no silent truncation occurs.
**Source.** §11.2; DEC-06

#### REQ-SYS-013 — Timestamps are UTC and business dates follow the legal-entity timezone

**Requirement.** The system shall store every timestamp in UTC and derive business dates, document dates, and fiscal-period boundaries from the IANA timezone configured on the legal entity that owns the document.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A user in `Asia/Jakarta` posting at 2026-03-31 23:30 local time produces a document dated 2026-03-31 and a UTC timestamp of 2026-03-31T16:30Z.
- The same instant posted for a legal entity in `America/New_York` produces the business date 2026-03-31 and falls in that entity's March period.
- A legal entity configured with an unknown timezone identifier is rejected at save with `PLATFORM_TIMEZONE_INVALID`.
- No stored timestamp has a non-UTC offset.
**Source.** §11.2; DEC-08, DEC-23

#### 25.8 Data lifecycle and concurrency

#### REQ-SYS-014 — Posted records are immutable, master data is deactivated, and conflicts are detected

**Requirement.** The system shall refuse the deletion of any posted or financial record, expose deactivation instead of deletion for master data, and reject an update whose supplied `version` does not match the stored version.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A delete attempt against a posted stock ledger entry or a posted journal entry is rejected with `PLATFORM_POSTED_RECORD_IMMUTABLE` and the record is unchanged.
- Deactivating an item stores `is_active = false` and keeps every historical document reference intact.
- An update carrying `version` 3 against a stored version 4 returns 409 `PLATFORM_CONCURRENCY_CONFLICT` with the current version in the problem detail.
- Ledger tables carry no soft-delete column, as shown by schema inspection.
**Source.** §2.2 rule 6; §16.4; DEC-28, DEC-29

#### 25.9 Client interaction

#### REQ-SYS-015 — Lifecycle work advances by direct manipulation with an equivalent command path

**Requirement.** The system shall present the sales-order, purchase-order, and production-order lifecycles as boards in which a document moves to the lane of an allowed next status by direct manipulation, and shall issue exactly the lifecycle transition request that the owning module's REST contract defines for that move, so that no client-side transition, cached status, or business rule exists.

**Priority.** Later
**Verification.** Demonstration
**Acceptance.**
- Dropping a draft sales order on the confirmed lane sends `POST sales-orders/{id}/confirm` with the document's current version in `If-Match`, and the card displays the status and version the API returns.
- A drop on a lane that is not a legal next status sends no request and the card does not move.
- A rejected transition leaves the card in its original lane and shows the problem code and detail; a version conflict additionally reloads the board.
- Every drag action is available from a keyboard-operable action on the same card, and the drag target state is announced.
- Dropping a reserved sales order on the delivered lane, or an issued purchase order on the received lane, opens a prefilled action sheet; no delivery, goods receipt, or stock effect exists until the sheet is posted, and cancelling the sheet leaves the document unchanged.
- A sheet that posts creates exactly one document through its module's create endpoint and then its posting endpoint under stable idempotency keys; an interrupted posting reuses the created document rather than creating a second one.
- Refreshing the board reproduces the API state, proving no business status is written by the client.

**Source.** §16.5; §19.3; DEC-31, DEC-34

#### REQ-SYS-016 — Stock moves between storage locations by direct manipulation with an equivalent command path

**Requirement.** The system shall present stock as a moves board grouped by storage location, move available quantities between locations, and change stock status when the operator drops a card on another location or on a status gate, issuing exactly one stock transfer that waits for destination receipt or one stock disposition so that the client never alters a balance row.

**Priority.** Later
**Verification.** Demonstration
**Acceptance.**
- Dropping an available card on another storage location issues one `POST /stock-transfers`; the quantity is `in_transit` until the destination receives it from the Transfers surface, after which source available falls and destination available rises by the same amount, and the transfer reference is the single source of the movement.
- A drop on the same location sends no request, and `in_transit` and `scrap` stock are not offered a status move.
- An issued transfer remains `in_transit` until a separate Receive action on the Transfers surface receives it; that receipt does not create a second transfer.
- Dropping a card on a status gate permitted by DEC-12 posts one `POST /stock-dispositions` with the target status and a reference, verified through `IQualityReferenceReader.VerifyDisposition` when releasing `quality_hold`; the server derives the source status from the affected balance, and after reload the source status quantity falls and the target status quantity rises.
- Every drag is available from a keyboard-operable action menu on the same card, and the menu offers the same permitted status moves as the gates.
- A refresh that reproduces the API state shows no balance written by the client.

**Source.** §6.4; §16.2; DEC-34, DEC-35

#### REQ-SYS-017 — A sales order can be composed by direct manipulation with an equivalent click path

**Requirement.** The system shall let an operator compose a sales order by dragging a customer card and item cards from a shelf into an order tray, hold the composition in client memory only, and post it as one `POST /sales-orders` when the operator creates the order.

**Priority.** Later
**Verification.** Demonstration
**Acceptance.**
- Dragging an item into the tray adds one line in the item's base UoM; dropping the same item again raises that line's quantity by one instead of adding a second line.
- Dragging or clicking a customer sets the order customer, and the customer pad shows the selected code and name.
- While composing, no request reaches the API, as shown by an unchanged document list until Create order is pressed.
- Create order sends one `POST /sales-orders` with one line per tray line carrying an explicit unit price and the warehouse's default storage location; the response is shown with a link to the created order.
- A rejected create shows the problem and preserves the tray, and every drag is available by clicking the same card.

**Source.** §9.1; §16.5; DEC-31, DEC-36

#### REQ-SYS-018 — Legal-entity scope is shared across console modules within a session

**Requirement.** The system shall remember the legal entity selected in a module for the life of the interactive session and use it as the default scope when another module opens without an explicit entity argument, while continuing to derive tenant and access from the session only.

**Priority.** Later
**Verification.** Demonstration
**Acceptance.**
- Changing the legal entity in one module and opening another module in the same session shows that entity selected and loads its data.
- A module opened with an explicit entity query argument uses that entity and updates the remembered scope.
- The remembered scope is never part of an authorization decision: a request for an entity the session cannot access still answers with the documented 403 or 404, and the client sends no tenant or legal-entity claim derived from the remembered value.
- A remembered entity that is inactive or invisible falls back to the first active legal entity, and a new session starts from the first active legal entity.

**Source.** §4.2, §4.3; §16.1; DEC-37

#### REQ-SYS-019 — A production order is run by direct manipulation with an equivalent command path

**Requirement.** The system shall let an operator run a released production order from a prefilled sheet that books the remaining material issue, reports each open operation to its planned quantity, and reports the remaining output, and shall let the operator complete an in-progress order as a separate explicit step.

**Priority.** Later
**Verification.** Demonstration
**Acceptance.**
- Dropping a released order on the in-progress lane opens a sheet prefilled with the remaining material quantities, each open operation to its planned quantity, and the remaining output quantity; no stock or production report exists until Post run is pressed.
- Post run issues the remaining material, reports every open operation, and reports the output exactly once per sheet run, using idempotency keys derived from the run; a retry after a failed step does not repeat a posted step.
- Dropping an in-progress order on the completed lane calls the completion rule with the document's current version in `If-Match`, and a rejection (for example held output) leaves the card in its lane and shows the problem.
- Every drag action is available from a keyboard-operable action on the same card.

**Source.** §8.4, §8.5; §16.3; DEC-31, DEC-38

#### REQ-SYS-020 — Inspection outcomes and dispositions are worked by direct manipulation with an equivalent command path

**Requirement.** The system shall present inspections as quality gates and let the operator record the remaining characteristics, release passed stock, and dispose failed stock through the owning module's contract, without the client deriving an inspection status or moving stock itself.

**Priority.** Later
**Verification.** Demonstration
**Acceptance.**
- Dropping a pending or in-progress inspection on the passed or failed lane opens a result sheet for the remaining characteristics of the pinned plan revision; the inspection takes the status the API computes from the recorded values, regardless of which lane the operator aimed at.
- Recording a value outside the characteristic limits leaves the inspection failed and opens the nonconformance the API created for it.
- Dropping a passed inspection on the released lane posts the release disposition and the held quantity becomes available; dropping a failed inspection on the disposed lane records a disposition for each open nonconformance of that inspection.
- No inspection status or stock quantity is written by the client, and every drag is available from a keyboard-operable action on the same card.

**Source.** §10.1, §10.2; §16.3; DEC-31, DEC-39

## 26. Platform & Administration

Platform and Administration owns the tenant boundary and everything above the business modules: provisioning, the organizational hierarchy, identities and memberships, role assignments and their scopes, document series, approval configuration, attachments, and the audit log. Every other module relies on it for tenant resolution, the single permission decision, and document numbers, and it relies on no business module in return. Its data is administrative: who acts, where they act, and under which rules, never a commercial document or a stock quantity.

#### 26.1 Purpose and scope

This clause covers tenant provisioning and default setup, the six-level organizational hierarchy, user invitation and membership, role assignment under scope inheritance, session and authentication policy, document series configuration, approval configuration, attachment metadata, tenant settings, audit review, and the outbound integration hub that delivers signed module events to tenant subscriptions. It excludes business document lifecycles, stock, and accounting postings, which belong to their owning clauses.

Out of MVP scope: self-service signup, user-defined permission strings, multi-step and matrix approval, SSO and OIDC federation, and cross-tenant reporting. The audit log is append-only and read is the only operation the platform exposes on it.

#### 26.2 Actors

| Actor | Description |
| --- | --- |
| Platform operator | Employee of the SaaS provider who executes tenant provisioning requests under a signed order; holds permissions outside every tenant membership. |
| Tenant administrator | User holding `platform.structure.manage`, `platform.user.manage`, `platform.role.assign`, `platform.series.manage`, `platform.approval.configure`, `platform.settings.manage`, and `platform.integration.manage` at a scope inside one tenant. |
| Security auditor | User holding `platform.audit.read`, read-only, at organization or legal-entity scope. |
| End user | Any authenticated user; carries one tenant claim and one membership per session. |
| Authentication service | System actor that verifies credentials, issues and revokes sessions, and enforces tenant MFA policy. |
| Authorization service | System actor that answers the single permission check for every module and returns the deciding scope. |
| Document numbering service | System actor that allocates document numbers per series under row lock. |
| Audit service | System actor that appends audit records and serves audit queries and exports. |

#### 26.3 Use cases

#### UC-PLT-01 — Provision a tenant

**Primary actor.** Platform operator
**Trigger.** A signed subscription order is approved for a new customer.
**Preconditions.**
- The operator holds `platform.tenant.provision` and the request carries a unique provisioning request key.
- No tenant exists for the request key.

**Main flow.**
1. The operator submits the provisioning request with legal name, country, IANA timezone, base currency, and request key.
2. The system validates the request key against prior attempts and the currency against the ISO 4217 list.
3. The system creates the tenant, organization, first legal entity, default facility `MAIN` (Main Facility, the legal entity's country, the legal name as address line 1, and Headquarters as city), default warehouse `MAIN` under that facility, default storage location, chart-of-accounts template, monthly fiscal calendar, and default document series in one transaction, and enqueues the corresponding Platform integration events in the same transaction.
4. The system writes the provisioning audit records including the facility and returns the tenant identifier with the created organization, legal entity, facility, warehouse, and storage location identifiers.
5. The operator attaches the signed order document to the tenant record.

**Alternate flows.**
- 2a. The request key matches a completed provisioning request with the same payload: the system returns the original tenant identifier and creates nothing.
- 2b. The request key is reused with a different payload: the request is rejected with `PLATFORM_PROVISIONING_KEY_REUSED`.
- 2c. The base currency is absent from the ISO 4217 list: the request is rejected with `PLATFORM_SETTING_VALUE_INVALID`.
- 5a. The uploaded order document exceeds 25 MB: the attachment is rejected with `PLATFORM_ATTACHMENT_TOO_LARGE` and the tenant record stands unchanged.

**Postconditions.**
- The tenant has one organization, one legal entity, one default facility `MAIN` with one default warehouse referencing it, one default storage location, one chart-of-accounts template, twelve fiscal periods, and default document series.
- Replaying the request key returns the same identifiers, including the facility identifier.

**Requirements.** REQ-SYS-008, REQ-PLT-001, REQ-PLT-002, REQ-PLT-014

#### UC-PLT-02 — Set up the organizational structure

**Primary actor.** Tenant administrator
**Trigger.** A new production facility opens.
**Preconditions.**
- The administrator holds `platform.structure.manage` at the target legal entity.
- The legal entity is active and carries an IANA timezone and a base currency.

**Main flow.**
1. The administrator selects the legal entity and creates the facility with code, name, and address.
2. The administrator creates the warehouse under that facility with code and name.
3. The system creates the default storage location of the new warehouse and returns its code.
4. The administrator opens Structure → Departments, filters by legal entity or facility, and creates a department with code, name, optional facility, and cost-center code.
5. The administrator reviews the structure tree and confirms the change.

**Alternate flows.**
- 1a. The administrator selects a parent whose node type is not permitted at that depth: the creation is rejected with `PLATFORM_HIERARCHY_DEPTH_INVALID`.
- 2a. The warehouse is submitted with a legal entity other than the facility's legal entity: the creation is rejected with `PLATFORM_HIERARCHY_INVALID`.
- 4a. Deactivating a department without `If-Match` is rejected with `PLATFORM_PRECONDITION_REQUIRED`; a stale version is rejected with `PLATFORM_CONCURRENCY_CONFLICT`.
- 5a. The administrator deactivates a warehouse holding three open documents: the deactivation is rejected with `PLATFORM_SCOPE_IN_USE` and `fields["documents"]` lists the three `Module:Type:Number` identifiers.

**Postconditions.**
- Facility, warehouse, and default storage location exist with depth 4, 5, and 6 and one legal-entity reference each.
- One audit record exists per created node.
- Departments carry an optional facility and cost center code and are selectable by requisition and manufacturing department selectors within the caller's legal-entity scope.
- Every created, updated, deactivated, or reactivated node publishes `OrganizationStructureChanged` from the Platform transactional outbox in the same transaction as its audit record.

**Requirements.** REQ-PLT-001, REQ-PLT-002, REQ-PLT-003, REQ-PLT-011

#### UC-PLT-03 — Invite a user

**Primary actor.** Tenant administrator
**Trigger.** A new employee joins the tenant.
**Preconditions.**
- The administrator holds `platform.user.manage` at the inviting scope.

**Main flow.**
1. The administrator enters the email address and the inviting scope.
2. The system checks that no membership exists for that address in the tenant.
3. The system creates the invitation with a single-use token and an expiry 7 days after issue, then sends the email.
4. The invitee follows the link, sets a password, and the system creates the identity.
5. The system records the acceptance in the audit log and lists the user with zero role assignments.

**Alternate flows.**
- 2a. An active membership exists for the address: the invitation is rejected with `PLATFORM_MEMBERSHIP_EXISTS`.
- 4a. The token is past its 7-day expiry: acceptance is rejected with `PLATFORM_INVITATION_EXPIRED`.
- 4b. The token was accepted earlier: acceptance is rejected with `PLATFORM_INVITATION_ALREADY_USED` and the existing identity is left unchanged.

**Postconditions.**
- The identity and exactly one membership row in the inviting tenant exist, with zero role assignments.
- The invitation token is marked used and its acceptance timestamp is stored.

**Requirements.** REQ-PLT-012, REQ-PLT-013

#### UC-PLT-04 — Assign membership and role

**Primary actor.** Tenant administrator
**Trigger.** An employee changes function and needs warehouse-level rights.
**Preconditions.**
- The administrator holds `platform.role.assign` at a scope that contains the target scope.
- The target user holds a membership in the tenant.

**Main flow.**
1. The administrator selects the user and the tenant membership.
2. The administrator picks a role from the release catalog and a scope of organization, legal entity, facility, or warehouse.
3. The system validates the scope against the administrator's own scope and validates each permission string against the catalog version.
4. The system stores the assignment with scope type, scope identifier, and effective date, then publishes the change.
5. The administrator reviews the user's effective permissions at one warehouse and confirms downward inheritance.

**Alternate flows.**
- 2a. The user holds no membership in this tenant: the assignment is rejected with `PLATFORM_MEMBERSHIP_REQUIRED`.
- 3a. The target scope sits outside the administrator's scope: the assignment is rejected with `PLATFORM_SCOPE_FORBIDDEN`.
- 3b. The role references a permission string absent from the release catalog: the assignment is rejected with `PLATFORM_PERMISSION_UNKNOWN`.

**Postconditions.**
- One role assignment row exists and every descendant scope inherits its permissions.
- The effective-permission view at a descendant warehouse lists the inherited permissions with the deciding scope.

**Requirements.** REQ-PLT-004, REQ-PLT-005, REQ-PLT-012

#### UC-PLT-05 — Sign in and manage a session

**Primary actor.** End user
**Trigger.** The user opens the application.
**Preconditions.**
- The user holds an active membership in at least one tenant, or a platform role for a platform session.

**Main flow.**
1. The user starts TOTP enrollment with `POST /api/v1/users/current/totp/enroll`, receives the secret and `otpauth://` provisioning URI, adds them to an authenticator app, and confirms a 6-digit code with `POST /api/v1/users/current/totp/confirm`.
2. The user submits email, password, optional tenant identifier or platform scope, and a 6-digit TOTP code when the tenant policy requires MFA or an authenticator is configured.
3. The system verifies the password hash, resolves the selected membership and tenant settings, verifies the TOTP code within the current step and one step either side when required or supplied, and rejects a code from an already-used step.
4. The system issues an access token, refresh token, and idle expiry using the tenant's session settings (15 minutes, 8 hours, and 30 minutes for the platform scope or when no tenant policy applies) and attaches tenant, membership, and scope claims to the session.
5. The user calls a protected endpoint; the owning module asks the authorization contract and receives permitted or denied with the deciding scope. The session validator re-checks the shorter of each stored expiry and the tenant's current policy and advances the idle expiry on activity.
6. The user signs out and the system revokes the session.

**Alternate flows.**
- 1a. Enrollment is requested after TOTP is already confirmed: the request is rejected with `PLATFORM_MFA_ALREADY_ENROLLED`.
- 1b. Confirmation is requested before enrollment: the request is rejected with `PLATFORM_MFA_NOT_ENROLLED`.
- 1c. An administrator holding `platform.user.manage` resets a user's TOTP with `POST /api/v1/users/{userId}/totp/reset`: the secret, confirmation, and last-used step are cleared and the user's sessions are revoked.
- 2a. Five consecutive password or invalid/replayed MFA failures within 15 minutes lock the account for 15 minutes with `PLATFORM_AUTHENTICATION_LOCKED`.
- 3a. The tenant requires MFA and the code is missing or TOTP is unconfirmed: the sign-in is rejected with 401 `PLATFORM_MFA_REQUIRED` and issues no session; the attempt is not counted as a failure.
- 3b. A supplied code is invalid or replayed: the sign-in is rejected with 401 `PLATFORM_MFA_INVALID` and counts as a failure.
- 5a. The user was deactivated, the membership was suspended, or the session was revoked after sign-in: the call returns 401 `PLATFORM_SESSION_REVOKED`.
- 5b. The session exceeds the tenant's idle timeout or a shortened session policy: the next call returns 401 `PLATFORM_SESSION_EXPIRED`.
- 5c. The user attempts to suspend the membership bound to the current session: the request is rejected with `PLATFORM_MEMBERSHIP_PROTECTED` and the membership stays active.

**Postconditions.**
- An active session record exists with tenant identifier, issue time, access issue time, last activity time, and expiry values derived from the tenant settings; sign-out stores a revocation timestamp.
- No session outlives the deactivation of its user, the suspension of its membership, or the tenant's current session policy.

**Requirements.** REQ-PLT-006, REQ-PLT-008, REQ-PLT-017

#### UC-PLT-06 — Configure a document series

**Primary actor.** Tenant administrator
**Trigger.** A document type is enabled for a legal entity.
**Preconditions.**
- The administrator holds `platform.series.manage` at the legal entity.

**Main flow.**
1. The administrator selects the legal entity, the module, and the document type.
2. The administrator sets the prefix and marks the series financial or non-financial.
3. The system validates the prefix length and the uniqueness of the series key for the current year.
4. The system creates the series and shows the next-number preview in the form `{PREFIX}-2026-000001`.

**Alternate flows.**
- 2a. The prefix is longer than 8 characters or contains a lowercase letter: the save is rejected with `PLATFORM_DOCUMENT_SERIES_PREFIX_INVALID`.
- 3a. A series exists for the same legal entity, module, document type, and year: the save is rejected with `PLATFORM_DOCUMENT_SERIES_DUPLICATE`.
- 4a. The administrator changes the prefix of a series that has allocated one number: the change is rejected with `PLATFORM_DOCUMENT_SERIES_IN_USE`.

**Postconditions.**
- One series row exists; allocation under row lock keeps financial series gapless and permits gaps on non-financial series.
- The prefix change for a future year is stored without altering the current year's next number.

**Requirements.** REQ-PLT-015

#### UC-PLT-07 — Configure approval

**Primary actor.** Tenant administrator
**Trigger.** Purchase orders above a value threshold require a second pair of eyes.
**Preconditions.**
- The administrator holds `platform.approval.configure` at the legal entity.
- The release catalog contains the candidate approver and creator roles.

**Main flow.**
1. The administrator selects the document type and the legal entity.
2. The administrator sets the amount threshold, the approver role, the effective date, and the segregation flag.
3. The system validates threshold precision, the single approver role, and the creator-to-approver separation when segregation is on.
4. The system saves one active configuration and publishes the change to the consuming modules.
5. The administrator reads the preview: `999.9999` bypasses approval and `1000.0000` requires it.

**Alternate flows.**
- 2a. The administrator submits two approver roles for one document type: the save is rejected with `WORKFLOW_APPROVAL_CONFIGURATION_INVALID`.
- 3a. The threshold carries 5 decimal places: the save is rejected with `WORKFLOW_APPROVAL_CONFIGURATION_INVALID`.
- 3b. Segregation is on and the approver role equals the creating role: the save is rejected with `WORKFLOW_SELF_APPROVAL_FORBIDDEN`.

**Postconditions.**
- Exactly one active configuration exists per legal entity and document type, effective from the stated date.
- Documents dated before the effective date keep the prior configuration.

**Requirements.** REQ-PLT-016

#### UC-PLT-08 — Review the audit log

**Primary actor.** Security auditor
**Trigger.** A quarterly access review or a security incident.
**Preconditions.**
- The auditor holds `platform.audit.read` at the scope being reviewed.

**Main flow.**
1. The auditor filters by date range, actor, entity type, entity identifier, or correlation ID.
2. The system returns the first page of 100 records ordered by timestamp descending.
3. The auditor follows the cursor to the next page and exports the result set to CSV.
4. The auditor opens one record and reads actor, tenant, scope, before value, after value, and correlation ID.

**Alternate flows.**
- 1a. The date range starts after it ends: the query is rejected with `PLATFORM_AUDIT_RANGE_INVALID`.
- 2a. The requested page size is 201: the query is rejected with `PLATFORM_PAGE_SIZE_EXCEEDED`.
- 3a. The export would exceed 100,000 records: the export is refused with `PLATFORM_AUDIT_EXPORT_LIMIT` and the result count is returned.

**Postconditions.**
- Neither the query nor the export changes or removes a record.
- The export streams the filtered rows newest first and ends with a `row_count` line and a `sha256` line; the checksum covers the CSV body before the trailer. The ceiling is 100,000 rows by default, configurable per deployment through `Platform:AuditExportMaxRows`.

**Requirements.** REQ-PLT-007, REQ-PLT-009

#### UC-PLT-09 — Change tenant settings

**Primary actor.** Tenant administrator
**Trigger.** The customer security policy changes.
**Preconditions.**
- The administrator holds `platform.settings.manage` at the organization scope.

**Main flow.**
1. The administrator opens tenant settings: MFA policy, default timezone, session limits, and attachment MIME allowlist.
2. The administrator sets MFA to required, the default timezone to `Asia/Jakarta`, shortens the session limits, and adds `application/pdf` to the allowlist.
3. The system validates the timezone against the IANA database and stores the new values with one audit record and one `TenantSettingsChanged` event per changed key; existing sessions are capped by the new limits on their next authenticated request.
4. The administrator opens the legal entity and changes the base currency from USD to EUR while the entity has zero posted journal entries.
5. The system applies the new currency to the next posting request and reports the entity currency as EUR.

**Alternate flows.**
- 3a. The setting key is unknown: the save is rejected with `PLATFORM_SETTING_UNKNOWN`.
- 3b. The timezone is absent from the IANA database: the save is rejected with `PLATFORM_SETTING_VALUE_INVALID`.
- 3c. An existing session exceeds a shortened access, refresh, or idle limit: its next authenticated request returns 401 `PLATFORM_SESSION_EXPIRED`.
- 4a. One journal entry is already posted in the entity: the currency change is rejected with `PLATFORM_BASE_CURRENCY_LOCKED`.

**Postconditions.**
- The settings version increments once, and the next authenticated request observes the new values, including shorter session limits returning `PLATFORM_SESSION_EXPIRED` once elapsed.
- Each changed setting key has one audit record with before and after values and the actor identifier; the base-currency change also records before and after values.
- Each changed setting key has one `TenantSettingsChanged` event in the same transaction, carrying the previous value, new value, actor identifier, and timestamp.

**Requirements.** REQ-PLT-009, REQ-PLT-010

#### UC-PLT-10 — Manage outbound integrations

**Primary actor.** Tenant administrator
**Trigger.** A customer system must react to module events without polling the API.
**Preconditions.**
- The administrator holds `platform.integration.manage` at the organization scope.
- The tenant holds fewer than 20 webhook subscriptions.

**Main flow.**
1. The administrator lists the event catalog and sees each module with its published event types.
2. The administrator creates a subscription named `ERP bridge`, with an HTTPS endpoint, the event types `GoodsReceiptPosted` and `SalesOrderConfirmed`, and the active flag on.
3. The system validates the name, the URL, and every event type against the catalog, stores the subscription at version 1, and returns the subscription with its signing secret once.
4. The administrator sends a test delivery; the system signs a probe body and records the attempt with its response status.
5. The administrator rotates the signing secret and receives the new secret once; later deliveries are signed with it.
6. The administrator opens the delivery log, filters it by `failed`, and retries one delivery manually.
7. The administrator clears the active flag; the subscription stops producing deliveries and the view reports `active` false.

**Alternate flows.**
- 2a. Outside development, the endpoint is not HTTPS or carries userinfo or a fragment: the create is rejected with `PLATFORM_WEBHOOK_URL_INVALID`.
- 2b. A named type is outside the catalog, or `*` is combined with another type: the create is rejected with `PLATFORM_WEBHOOK_EVENT_INVALID`.
- 2c. The name is blank or longer than 80 characters: the create is rejected with `PLATFORM_WEBHOOK_NAME_INVALID`.
- 3a. The tenant already holds 20 subscriptions: the create is rejected with `PLATFORM_WEBHOOK_LIMIT_REACHED`.
- 4a. The endpoint answers non-2xx or times out: the test result reports `success` false with the response status or the transport error, and the subscription is unchanged.
- 6a. The delivery belongs to another tenant or does not exist: the retry is rejected with `PLATFORM_WEBHOOK_DELIVERY_NOT_FOUND`.

**Postconditions.**
- The subscription exists at its current version with its name, URL, event types, and active flag.
- The delivery log holds one row per event and subscription with status, attempt count, response status, and last error.
- The signing secret was returned only by create and rotation, and no read view carries it.

**Requirements.** REQ-PLT-018, REQ-PLT-019

#### 26.4 Functional requirements

#### REQ-PLT-001 — Organizational hierarchy integrity

**Requirement.** The system shall reject any facility, warehouse, storage location, or department whose parent contradicts the fixed hierarchy of tenant → organization → legal entity → facility → warehouse → storage location, or whose legal entity differs from the legal entity of its parent.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Creating warehouse W-9 under facility F-1 of legal entity LE-1 with `legal_entity_id` LE-2 is rejected with `PLATFORM_HIERARCHY_INVALID` and no warehouse row is written.
- Creating a facility under a legal entity of another tenant is rejected with `PLATFORM_HIERARCHY_INVALID` and no facility row is written.
- Creating storage location S-3 against warehouse W-1 of legal entity LE-1 with `legal_entity_id` LE-2 is rejected with `PLATFORM_HIERARCHY_INVALID`.
- A warehouse created under F-1 stores exactly one `legal_entity_id` and exactly one `facility_id`.

**Source.** §4.2; DEC-03; IV-ORG-02

#### REQ-PLT-002 — Default storage location per warehouse

**Requirement.** The system shall create exactly one default storage location inside the transaction that creates a warehouse and mark a stock line without a location with that default.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Creating warehouse W-1 returns one storage location with `is_default` true and code `W-1-DEFAULT`.
- A goods receipt line submitted without a storage location persists `storage_location_id` of `W-1-DEFAULT`.
- Deactivating the default storage location while W-1 is active is rejected with `PLATFORM_DEFAULT_LOCATION_REQUIRED`.
- A warehouse creation that rolls back leaves 0 storage location rows.

**Source.** §6.2; DEC-04; DEC-11

#### REQ-PLT-003 — Deactivation blocked by open transactions

**Requirement.** The system shall reject the deactivation of a legal entity, facility, warehouse, or storage location while at least one open transaction references that scope and return the identifiers of every blocking document.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Deactivating warehouse W-1 that holds one unposted goods receipt returns 409 `PLATFORM_SCOPE_IN_USE` with `fields.documents` containing `Procurement:goods_receipt:<number>`.
- Deactivating a scope with open inventory, procurement, manufacturing, sales, accounting, or quality documents returns every blocking `Module:Type:Number` identifier in `fields.documents`; posted, completed, closed, cancelled, and rejected history does not block.
- After that receipt posts and 0 open documents remain, the same deactivation succeeds, stores `deactivated_at`, and reports status `inactive` on the next read.
- Deactivation writes 1 audit record and leaves every dependent row in place with its identifier unchanged.

**Source.** §4.2; DEC-28; IV-ORG-02

#### REQ-PLT-004 — Static permission catalog

**Requirement.** The system shall serve the role and permission catalog as a read-only list fixed at release time and reject role definitions that reference a permission string outside it.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- `POST /api/v1/platform/permissions` with resource `invoice` and action `void` is rejected with `PLATFORM_PERMISSION_CATALOG_READ_ONLY` and writes no row.
- Creating a role that references `inventory.nonexistent-action` is rejected with `PLATFORM_PERMISSION_UNKNOWN`.
- The catalog endpoint returns every permission used by a release endpoint together with the value `catalog_version = "24.1"`.
- Every permission string used by an endpoint or role template exists in the served catalog.

**Source.** §4.3; DEC-03; IV-ORG-03

#### REQ-PLT-005 — Role assignment scope validation

**Requirement.** The system shall reject a role assignment whose target scope is not contained in the scope of the administrator performing the assignment.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An administrator scoped to facility F-1 assigning a role at legal entity LE-1 is rejected with `PLATFORM_SCOPE_FORBIDDEN`.
- The same administrator assigning at warehouse W-1 inside F-1 succeeds and stores scope type `warehouse` with identifier W-1.
- The same administrator assigning at sibling facility F-2 is rejected with `PLATFORM_SCOPE_FORBIDDEN`.
- An assignment at warehouse W-1 grants the permission at W-1 and at no sibling warehouse.

**Source.** §4.3; DEC-03; IV-ORG-03

#### REQ-PLT-006 — Single permission check contract

**Requirement.** The system shall answer every permission check through one contract that returns permitted or denied together with the scope that decided the answer.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A check for `inventory.goods-receipt.post` by a user assigned the role at warehouse W-1 returns permitted with `deciding_scope` of type `warehouse` and identifier W-1.
- The same check for a user whose only assignment sits at legal entity LE-1 returns denied with `PLATFORM_ACCESS_DENIED` and `deciding_scope` of type `legal_entity` and identifier LE-1.
- A check naming a permission outside the catalog returns `PLATFORM_PERMISSION_UNKNOWN`.
- A check naming another user returns that user's decision with its deciding scope and requires `platform.role.read` at the requested scope; a user with no membership in the caller's tenant answers `PLATFORM_RESOURCE_NOT_FOUND`.
- 10,000 consecutive checks against a warm cache complete with p95 latency of 20 ms.

**Source.** §4.3; §14.1; DEC-03; IV-ORG-03

#### REQ-PLT-007 — Audit query and export

**Requirement.** The system shall return audit records filtered by actor, entity type, entity identifier, date range, or correlation ID with cursor pagination and CSV export.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A query filtered by correlation ID `c-4711` returns every record of that request in descending timestamp order.
- A page size of 201 is rejected with `PLATFORM_PAGE_SIZE_EXCEEDED`; a page size of 200 is accepted.
- Export of a result set of 10,000 records returns a CSV with `row_count` 10,000 and a SHA-256 checksum line.
- The query returns zero records older than 7 years.
- Audit records of a legal entity under legal hold (`legalHold` on the legal entity, set by PATCH) are never purged; each retention purge batch writes one summary audit record per tenant (`audit.retention.purge`, actor `system:audit-retention`) carrying the purged count and cutoff.

**Source.** §4.3; DEC-25; DEC-26

#### REQ-PLT-008 — Deactivation revokes sessions

**Requirement.** The system shall revoke every active session of a user within 1 second of that user's deactivation.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Deactivating user U-1 holding two active sessions returns both session identifiers as revoked.
- The next request with either revoked access token returns 401 `PLATFORM_SESSION_REVOKED`.
- A refresh attempt with a revoked refresh token returns 401 `PLATFORM_SESSION_REVOKED`.
- Reactivating U-1 issues no session from the revoked tokens; a fresh sign-in is required.

**Source.** §4.3; DEC-03; DEC-25

#### REQ-PLT-009 — Settings changes audited and effective next request

**Requirement.** The system shall audit every tenant settings change and apply the stored values to the next authenticated request, including the tenant's MFA policy and session limits.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Changing the MFA policy from optional to required writes 1 audit record carrying the before value, the after value, and the actor identifier.
- The sign-in immediately before the change succeeds with a password alone; the first sign-in after it returns 401 `PLATFORM_MFA_REQUIRED` without a TOTP code.
- Shortening the idle timeout or access-token lifetime causes an existing session to return 401 `PLATFORM_SESSION_EXPIRED` on its next request once the new limit has elapsed; lengthening a limit does not extend a stored expiry beyond its stored value.
- An unknown setting key is rejected with `PLATFORM_SETTING_UNKNOWN`.
- A timezone value outside the IANA database is rejected with `PLATFORM_SETTING_VALUE_INVALID`.

**Source.** §4.3; DEC-08; DEC-25

#### REQ-PLT-010 — Base currency immutable after first posting

**Requirement.** The system shall reject a change to a legal entity's base currency after the first journal entry in that entity has posted.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With one posted journal entry in LE-1 under USD, a change to EUR is rejected with `PLATFORM_BASE_CURRENCY_LOCKED` and the entity still reports USD.
- With 0 posted entries, the same change succeeds, is audited, and the next request reports EUR.
- With 0 posted entries and 5 draft journals, the change to EUR succeeds.

**Source.** §5.3; DEC-07; DEC-08

#### REQ-PLT-011 — Fixed hierarchy depth

**Requirement.** The system shall accept only the node sequence tenant, organization, legal entity, facility, warehouse, storage location and reject a node whose parent type breaks that sequence.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Creating a facility with a warehouse as parent returns 422 `PLATFORM_HIERARCHY_DEPTH_INVALID`.
- Creating a legal entity directly under a facility is rejected with `PLATFORM_HIERARCHY_DEPTH_INVALID`.
- The permitted chain stores depth values 1 through 6 on the six created rows.
- A second organization under the same tenant is rejected with `PLATFORM_HIERARCHY_DEPTH_INVALID`.

**Source.** §4.1; §4.2; DEC-04

#### REQ-PLT-012 — Tenant isolation of memberships

**Requirement.** The system shall resolve the tenant of every request from the session claim and return `PLATFORM_RESOURCE_NOT_FOUND` for a record owned by another tenant of the same user.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A user with memberships in tenants T-1 and T-2, signed into T-1, requests a T-2 item by identifier and receives 404 `PLATFORM_RESOURCE_NOT_FOUND`.
- A list endpoint under the T-1 session returns zero rows belonging to T-2.
- A `tenantId` header of T-2 sent under a T-1 session is ignored and the response is computed for T-1.
- Suspending the T-2 membership leaves the T-1 session operating normally.

**Source.** §2.1; DEC-01; DEC-02; IV-ORG-04

#### REQ-PLT-013 — Invitation expiry and single use

**Requirement.** The system shall expire a user invitation 7 days after issue and reject any acceptance of an expired or already accepted token.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Accepting an invitation issued 7 days and 1 minute earlier returns 410 `PLATFORM_INVITATION_EXPIRED`.
- Accepting a token accepted once already returns 409 `PLATFORM_INVITATION_ALREADY_USED` and leaves the existing identity unchanged.
- Accepting a token at 6 days and 23 hours creates the identity with zero role assignments.
- An invitation accepted after expiry leaves 0 membership rows behind.

**Source.** §4.3; DEC-03; DEC-25

#### REQ-PLT-014 — Attachment metadata and limits

**Requirement.** The system shall store attachment metadata against the owning entity reference and reject uploads larger than 25 MB or outside the tenant MIME allowlist.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A 25 MB PDF uploaded against legal entity LE-1 succeeds and stores entity type `legal_entity`, the entity identifier, 26214400 bytes, and a SHA-256 checksum.
- An upload of 26214401 bytes is rejected with `PLATFORM_ATTACHMENT_TOO_LARGE` and stores no metadata row.
- An `application/x-msdownload` upload is rejected with `PLATFORM_ATTACHMENT_TYPE_NOT_ALLOWED` when the allowlist holds `application/pdf` and `image/png`.
- After `image/png` joins the allowlist, the same 1048576-byte PNG upload succeeds and stores its metadata row.
- An upload naming a random entity identifier is rejected with `PLATFORM_ATTACHMENT_INVALID`; the referenced entity must exist in the caller's tenant through its owning module's `IAttachmentEntityValidator`.
- PDF bytes uploaded with a declared `image/png` content type are stored as `application/pdf` (the type is sniffed from magic bytes, never trusted from the client); bytes matching no sniffable type but declaring `image/png`, `image/jpeg`, or `application/pdf` are rejected with `PLATFORM_ATTACHMENT_TYPE_NOT_ALLOWED`.
- Reading an attachment or its content requires the caller's assignment to cover the owning entity's scope; outside that scope the answer is 403, and another tenant's attachment answers 404.

**Source.** §17; DEC-25; DEC-28

#### REQ-PLT-015 — Document series immutability after allocation

**Requirement.** The system shall block a document series change once the series has allocated at least one document, except a prefix change that applies to a future year.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Changing the prefix of series `PO` with `last_number` 1 and one allocated document is rejected with `PLATFORM_DOCUMENT_SERIES_IN_USE`.
- The same series with zero allocations accepts prefix `PUR` and the next number reads `PUR-2027-000001`.
- Setting the 2027 prefix while 2026 holds twelve allocations succeeds and leaves the 2026 next number at `PO-2026-000013`.

**Source.** §7.3; DEC-16

#### REQ-PLT-016 — Approval configuration validation

**Requirement.** The system shall validate approval configuration on save against a non-negative four-decimal threshold, one approver role, and creator-to-approver separation when the tenant enables segregation.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A threshold of `-0.0001` is rejected with `WORKFLOW_APPROVAL_CONFIGURATION_INVALID`.
- A threshold with 5 decimal places is rejected with `WORKFLOW_APPROVAL_CONFIGURATION_INVALID`.
- Segregation enabled with the approver role among the creator's own effective role assignments returns `WORKFLOW_SELF_APPROVAL_FORBIDDEN`; the creator role is derived from the authenticated caller's assignments on the server, never from the request body.
- With no approval configuration, a `stock_adjustment`, `cycle_count`, or `purchase_requisition` instance may be decided by any holder of the module approve permission (`inventory.adjust.approve` or `procurement.requisition.approve`) at the legal entity who is not the requester; any other document type without a configuration is rejected.
- The configuration-create, approval-decide, and document-series-create audit records commit in the same transaction as their state change.
- Threshold `1000.0000` with one approver role saves, so `999.9999` bypasses approval and `1000.0000` requires it.

**Source.** §19.2; DEC-17; IV-WF-02; IV-WF-03

#### REQ-PLT-017 — Sign-in binds exactly one tenant, or the platform scope

**Requirement.** The system shall bind every session to exactly one tenant membership, or to the platform scope for a platform operator, rejecting a sign-in whose identity holds more than one active membership and names no tenant.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An identity with one active membership receives a session carrying that tenant and that membership.
- An identity with two active memberships and no tenant code is rejected with `PLATFORM_MEMBERSHIP_SELECTION_REQUIRED` and no session row is written.
- The same identity naming the tenant code of its second membership receives a session for that tenant only, and the token carries no permission of the first.
- A platform operator receives a session with the platform scope, a null tenant, and a null membership, and provisions a tenant with it.

**Source.** §4.3; §25.2; DEC-03, DEC-32; IV-ORG-04

#### REQ-PLT-018 — Outbound webhook subscriptions

**Requirement.** The system shall store webhook subscriptions per tenant, each carrying a name, an HTTPS endpoint with no userinfo or fragment (HTTP is accepted only for loopback and private addresses in development), a non-empty set of event types drawn from the published catalog or exactly `*`, an active flag, and a version, and reject a tenant's twenty-first subscription. Event types are module-qualified as `Module:Type`; a legacy unqualified type name expands to the qualified pair of every module that publishes it, and an unqualified stored value matches only when exactly one module publishes the type.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A subscription for `GoodsReceiptPosted` is created at version 1, appears in its tenant's list with its pending and failed delivery counts, and appears in no other tenant's list.
- A subscription for `Inventory:GoodsReceiptPosted` receives deliveries only for Inventory's `GoodsReceiptPosted` (the single owner of that type); Procurement publishes `GoodsReceiptRequested` when a receipt request is stored and never a second `GoodsReceiptPosted`. Dispatch consumption is recorded per (tenant, module, event) in `platform.webhook_dispatch_marks`, and a source outbox row is marked dispatched only when at least one delivery was created for it or its type is absent from its module's catalog, so in-process inbox consumers declared by module clauses can still read it.
- A blank name or a name longer than 80 characters is rejected with `PLATFORM_WEBHOOK_NAME_INVALID`; outside development, an endpoint that is not HTTPS or carries userinfo is rejected with `PLATFORM_WEBHOOK_URL_INVALID`.
- A type outside the catalog, or `*` combined with any other type, is rejected with `PLATFORM_WEBHOOK_EVENT_INVALID`.
- A create while the tenant already holds 20 subscriptions is rejected with `PLATFORM_WEBHOOK_LIMIT_REACHED`; the 20 existing subscriptions are unchanged.

**Source.** §26.8; DEC-33

#### REQ-PLT-019 — Signed delivery, retry, and delivery log

**Requirement.** The system shall sign every delivery with HMAC-SHA256 over the exact request body bytes under the subscription secret, retry a failed delivery on the fixed backoff ladder up to eight attempts, and retain one delivery record per event and subscription with its status, attempt count, response status, and last error.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A delivery carries `X-ManufacturingWorks-Signature: sha256=<hex>`, which verifies against the subscription secret and the received body bytes, plus `X-ManufacturingWorks-Event`, `X-ManufacturingWorks-Event-Id`, `X-ManufacturingWorks-Delivery`, and `X-ManufacturingWorks-Timestamp`. When the source outbox row carries a correlation ID, the delivery also sends it as `X-Correlation-Id`.
- The body is `{ id, type, module, occurredAt, correlationId, data }`, where `type` and `module` are those of the source event and `data` is the payload published by the owning module.
- A non-2xx response, a transport failure, or a timeout schedules the next attempt at 1 minute, 5 minutes, 15 minutes, 1 hour, 6 hours, 12 hours, and 24 hours, and the eighth failed attempt settles the delivery as `failed` with its response status or last error retained.
- A manual retry of a failed delivery resets its attempt count to zero, schedules it immediately, and returns the delivery view; retrying a `pending` or `succeeded` delivery answers 409 `PLATFORM_WEBHOOK_DELIVERY_NOT_RETRYABLE`, retrying under an inactive subscription answers 409 `PLATFORM_WEBHOOK_SUBSCRIPTION_INACTIVE`, and a delivery of another tenant answers `PLATFORM_WEBHOOK_DELIVERY_NOT_FOUND`. No read view returns the signing secret, which is encrypted at rest (Data Protection).

**Source.** §26.8; DEC-33

#### 26.5 Module invariants

- Every business transaction belongs to exactly one tenant and, inside that tenant, exactly one legal entity.
- A facility belongs to exactly one legal entity, a warehouse belongs to the legal entity of its facility, and a storage location belongs to exactly one warehouse.
- No storage location exists without a warehouse and no warehouse exists without a facility.
- Every warehouse carries exactly one default storage location, and every stock line names a storage location.
- A role assignment grants its permissions at the assigned scope and its descendants only, never at an ancestor or a sibling.
- No permission string exists outside the catalog shipped with the release, and a permission decision names exactly one deciding scope.
- A membership exists in exactly one tenant, and a session carries exactly one tenant claim.
- Deactivation preserves every row and every identifier; no deactivation deletes a record or cascades a delete to a dependent scope.
- Permission evaluation and open-transaction guards address the six scope levels tenant, organization, legal entity, facility, warehouse, and storage location; role assignments remain limitable to organization, legal entity, facility, and warehouse only.
- Open documents blocking deactivation are: Inventory in-transit stock transfers, pending-approval stock adjustments and cycle counts, active reservations, and non-zero stock balances at the warehouse or storage location; Procurement draft or submitted purchase requisitions, purchase orders not closed, rejected, or cancelled, open goods receipts, and draft purchase returns; Manufacturing production orders not completed, closed, or cancelled and open material plans; Sales sales orders not completed, cancelled, or rejected, open delivery requests, draft sales returns, and unposted customer invoice requests; Accounting draft journal entries and draft supplier or customer invoices, notes, payments, and receipts plus open bank statements; Quality pending or in-progress inspections, open nonconformances, and open corrective actions. Posted history and an open fiscal period alone do not block deactivation, and storage locations cascaded by warehouse deactivation do not re-enter the guard.
- Provisioning creates the default facility `MAIN` before its default warehouse, every warehouse carries a facility of its legal entity, and existing warehouses without a facility are backfilled to an existing facility or a new `MAIN` facility by migration.
- A legal entity's base currency can change only while the entity has no posted journal entry; the first posted journal entry locks it, and draft entries do not.
- Every settings change, role assignment change, deactivation, and invitation acceptance appends an audit record with actor, tenant, before value, after value, and correlation ID.
- Platform writes each §26.6 integration event to its transactional outbox in the same database transaction as the state change and uses the request trace identifier as `correlationId`.

#### 26.6 Published integration events

| Event or contract | Direction | Counterpart | Payload essential fields |
| --- | --- | --- | --- |
| `TenantProvisioned` | Outbound | All modules; Reporting | tenantId, organizationId, legalEntityId, defaultWarehouseId, baseCurrency, fiscalCalendarId, eventId, occurredAt |
| `OrganizationStructureChanged` | Outbound | All modules; Reporting | tenantId, nodeType, nodeId, parentId, changeType, legalEntityId, effectiveFrom, eventId |
| `UserDeactivated` | Outbound | All modules | tenantId, userId, deactivatedAt, revokedSessionIds, actorId, eventId |
| `MembershipSuspended` | Outbound | All modules | tenantId, userId, membershipId, suspendedAt, reasonCode, eventId |
| `RoleAssignmentChanged` | Outbound | All modules | tenantId, userId, roleCode, scopeType, scopeId, changeType, effectiveFrom, eventId |
| `DocumentSeriesConfigured` | Outbound | Procurement, Sales, Manufacturing, Accounting | tenantId, legalEntityId, module, docType, prefix, isFinancial, seriesYear, eventId |
| `ApprovalConfigurationChanged` | Outbound | Procurement, Sales, Manufacturing, Accounting | tenantId, legalEntityId, docType, threshold, approverRole, effectiveFrom, eventId |
| `TenantSettingsChanged` | Outbound | All modules | tenantId, settingKey, previousValue, newValue, actorId, eventId, occurredAt |

Platform emits every event in this table from its transactional outbox in the same database transaction as the mutation, with the request trace identifier as `correlationId` and the event identifier in both the outbox row and the payload `eventId`. `TenantProvisioned` fires once on first provisioning; `fiscalCalendarId` is an empty string because provisioning creates twelve fiscal periods without a separate calendar identifier, and the provisioning response also returns the default facility identifier. `OrganizationStructureChanged` fires for every organization, legal-entity, facility, warehouse, storage-location, and department creation, update, deactivation, and reactivation, including the nodes created by provisioning; `nodeType` is one of `organization`, `legal_entity`, `facility`, `warehouse`, `storage_location`, or `department`, `changeType` is one of `created`, `updated`, `deactivated`, or `reactivated`, and `parentId` is the parent node in the hierarchy (for an organization, its tenant; for a department, its facility when set, otherwise its legal entity). `UserDeactivated` carries the identifiers of the sessions revoked in the same transaction. `MembershipSuspended` carries `suspendedAt` and `reasonCode`. `RoleAssignmentChanged` fires on provisioning membership bootstrap, membership creation, invitation acceptance, role-assignment create, and role-assignment delete, with `changeType` `created` or `deleted`. `DocumentSeriesConfigured` fires for every series created by provisioning or legal-entity creation and on series create and update. `ApprovalConfigurationChanged` fires once for each saved approval configuration and covers deactivation of prior active rows in the same transaction. `TenantSettingsChanged` fires once per changed setting key with a unique `eventId`.

#### 26.7 Consumed contracts and events

| Contract | Counterpart | Purpose |
| --- | --- | --- |
| `WebhookDeliveryEnqueued` (in-process) | Procurement, Inventory, Manufacturing, Sales, Quality, Accounting | Each module's outbox dispatcher pushes a published event to the Platform delivery queue. Platform reads no module outbox and subscribes to no module event, so the dependency direction stays module → Platform. |
| `AuthorizationCheck` (`POST /api/v1/platform/authorization/check`) | Every module | Published by Platform for the single permission decision of REQ-PLT-006, over HTTP outside a transaction and in-process inside one. |
| `IPostedJournalReader.HasPostedJournal(tenantId, legalEntityId)` | Accounting | Answers whether the legal entity holds at least one posted `JournalEntry`; Platform calls it before allowing a base-currency change, and draft entries do not lock the currency. |
| `IOpenScopeTransactionReader.FindOpenAsync(tenantId, scopeType, scopeId, ct)` | Inventory, Procurement, Manufacturing, Sales, Accounting, Quality | Returns every open document of the calling module that references the target legal entity, facility, warehouse, or storage location so Platform rejects deactivation with `PLATFORM_SCOPE_IN_USE` before mutating scope state. |
| The eight events of 26.6 | Every module | Published by Platform so consumers keep local projections of tenant, scope, series, and approval configuration; each event is replayable by event ID. |

#### 26.8 Outbound integration hub

Platform publishes the outbound integration hub: authenticated management of tenant-scoped webhook subscriptions over published events that each business module pushes from its transactional outbox to the Platform delivery queue. The hub reads no module outbox table. A subscription carries a name, an endpoint that is an absolute HTTPS URL with no userinfo or fragment (HTTP is accepted only for loopback and private addresses in development), a non-empty set of event types from the published catalog or exactly `*`, a signing secret, an active flag, and a version. A tenant holds at most 20 subscriptions. The catalog groups the events of §26.6 and of the module clauses by module and returns each event type by its published name, for example `GoodsReceiptPosted`; the eight Platform events of §26.6 appear under the `Platform` module, and a type outside the catalog, or `*` combined with any other type, answers `PLATFORM_WEBHOOK_EVENT_INVALID`. Saving a subscription validates its name, URL, and event types: the name answers `PLATFORM_WEBHOOK_NAME_INVALID`, the URL answers `PLATFORM_WEBHOOK_URL_INVALID`, and the twenty-first subscription in a tenant answers `PLATFORM_WEBHOOK_LIMIT_REACHED`.

A delivery posts JSON `{ id, type, module, occurredAt, correlationId, data }`, where `id` is the event identifier, `type` the catalog type, `module` the owning module, `occurredAt` the source timestamp, `correlationId` the correlation ID of the source transaction, and `data` the event payload. `X-ManufacturingWorks-Signature` carries `sha256=<hex HMAC-SHA256 of the exact body bytes>` under the subscription secret; `X-ManufacturingWorks-Event`, `X-ManufacturingWorks-Event-Id`, `X-ManufacturingWorks-Delivery`, and `X-ManufacturingWorks-Timestamp` carry the event type, event ID, delivery ID, and delivery attempt timestamp; `X-Correlation-Id` carries the source transaction correlation ID when the outbox row has one. A receiver verifies the signature before parsing the body.

Delivery is asynchronous and at-least-once; the receiver deduplicates on the event ID. A 2xx response settles the delivery as `succeeded`. Any other response, a transport failure, or a timeout schedules the next attempt at 1 minute, 5 minutes, 15 minutes, 1 hour, 6 hours, 12 hours, and 24 hours, and the eighth failed attempt settles it as `failed`. One delivery record exists per event and subscription and retains the module, event ID, event type, status, attempt count, next attempt time, last attempt time, response status, last error, creation time, and completion time. A failed delivery is manually retryable, and a retry records a new attempt against the same record.

URL safety: outside development the endpoint must be an absolute HTTPS URL with no userinfo, fragment, or embedded credentials, and its host must resolve to a public address. Development accepts HTTP loopback and private addresses for testing; outside development a delivery whose host resolves to a non-public address is blocked and recorded with the resolution error. A disabled subscription produces no new delivery and no delivery is attempted after the subscription is disabled.

Secret handling: the signing secret is generated on create, returned once in that response, and replaced only by rotation, which also returns it once; no list, read, or patch response carries it, and rotation applies to deliveries attempted after it commits.

The hub exposes these endpoints, tagged Platform in `api/openapi.yaml`:

| Method and path | Purpose |
|---|---|
| `GET /api/v1/webhooks` | List the tenant's subscriptions with pending and failed delivery counts. |
| `GET /api/v1/webhooks/events` | List the event catalog grouped by module. |
| `POST /api/v1/webhooks` | Create a subscription and return it with the signing secret. |
| `PATCH /api/v1/webhooks/{id}` | Change the name, URL, event types, or active flag under `If-Match`. |
| `POST /api/v1/webhooks/{id}/rotate-secret` | Replace the signing secret and return it once. |
| `POST /api/v1/webhooks/{id}/test` | Send a signed probe and report the outcome. |
| `GET /api/v1/webhooks/{id}/deliveries` | List deliveries newest first, filtered by status. |
| `POST /api/v1/webhook-deliveries/{id}/retry` | Retry a failed delivery. |

Rejections are `application/problem+json`: 400 `PLATFORM_WEBHOOK_NAME_INVALID`, `PLATFORM_WEBHOOK_URL_INVALID`, `PLATFORM_WEBHOOK_EVENT_INVALID`, `PLATFORM_WEBHOOK_STATUS_INVALID`; 404 `PLATFORM_WEBHOOK_NOT_FOUND`, `PLATFORM_WEBHOOK_DELIVERY_NOT_FOUND`; 409 `PLATFORM_WEBHOOK_LIMIT_REACHED` and the shared concurrency conflict on a stale `If-Match`; 401 and 403 use the shared platform session and access codes.

## 27. Master Data

Master Data owns the definitions every transactional module references: items, item categories, units of measure and conversions, business partners with customer and supplier profiles, addresses, contacts, price lists, supplier item prices, payment terms, tax registrations, and the currency reference catalog. Identity rows are tenant-scoped and settings rows are per legal entity, so a code is defined once and purchased, sold, stored, and taxed per entity. The module owns no balances, no quantities, and no postings; it queries Inventory, Procurement, and Sales only to decide whether a definition is still editable and resolves prices synchronously through `IPriceResolver`.

#### 27.1 Purpose and scope

Master Data defines what an item, a partner, a unit, a term, and a tax registration are, and what each legal entity does with them. It stores the item type and tracking policy that Inventory enforces at posting, the payment terms that Sales and Procurement use to derive due dates, and the currency catalog that constrains every monetary field in the system. Item company settings hold the per-entity purchasing defaults (purchasing unit, purchasing tax code, buyer group), sales defaults (sales unit, price list, sales tax code), inventory defaults (default warehouse, storage location, receipt stock status), and optional base sales and purchase prices; customer profiles carry the sales currency, price list, tax code, credit-limit reference, and payment terms; supplier profiles carry the purchasing currency, tax registration, and payment terms. Price lists belong to one legal entity and are denominated in that legal entity's base currency; each price-list entry stores one item's price per its base unit for an effective date range. Supplier item prices belong to one legal entity, supplier, and item, use the legal entity base currency, and store price per item base unit for an effective date range. It holds no stock balance, no ledger, and no document; a definition that stops being usable is deactivated, never deleted. Exchange-rate reference data is catalogued here for the later release that introduces foreign-currency conversion, so the tenancy and precision rules of the currency catalog apply to it from the first row.

#### 27.2 Actors

| Actor | Description |
| --- | --- |
| Master data administrator | Creates and maintains items, categories, units of measure, conversions, partners, price lists, supplier item prices, payment terms, and tax registrations; holds `masterdata.*` permissions. |
| Procurement officer | Requests supplier profiles, supplier payment terms, and supplier item prices; reads item purchasing settings and resolves purchase prices through `IPriceResolver`. |
| Sales administrator | Requests customer profiles, price-list assignment, and price-list entries; reads item sales settings and resolves sales prices through `IPriceResolver`. |
| Accounting administrator | Maintains the tax codes and the tenant currency catalog that master-data rows reference. |
| Warehouse operator | Reads tracking policy and UOM conversions while posting stock; holds no master-data write permission. |
| Platform authorization service | Evaluates `masterdata.*` permissions and legal-entity scope on every master-data operation; supplies the legal-entity directory and warehouse directory. |
| Inventory | Answers stock-existence and stock-movement queries through `IStockAvailabilityReader` and `IItemStockMovementReader`, locking a tracking policy or base unit and gating item deactivation. |
| Procurement | Answers open purchase-order line existence through `IOpenPurchaseOrderLineReader` to gate item deactivation. |
| Sales | Answers open sales-order line existence through `IOpenSalesOrderLineReader` to gate item deactivation. |
| Event outbox | Distributes master-data events to consuming modules with an event ID. |

#### 27.3 Use cases

#### UC-MDM-01 — Create or update an item

**Primary actor.** Master data administrator
**Trigger.** A new material or service is introduced, or an existing item definition changes.
**Preconditions.**
- The administrator holds `masterdata.item.write` for the tenant.
- The referenced item category and base unit of measure exist in the tenant.
**Main flow.**
1. The administrator enters the item code, description, item type, base unit of measure, and item category.
2. The system trims the code and validates tenant-wide uniqueness case-insensitively.
3. The administrator selects the tracking policy of none, lot, or serial and sets the required-expiry flag.
4. The administrator saves; the system writes the identity row and publishes `ItemCreated`.
5. The administrator changes the description, up to 2000 characters, or the category; the system stores the new version and publishes `ItemUpdated`.
6. The administrator requests deactivation; the system checks on-hand quantity and open documents before clearing the active flag.
**Alternate flows.**
- 1a. The item type is outside the eight-value enumeration: the save is rejected with `MASTERDATA_ITEM_TYPE_UNKNOWN` and no row is written.
- 2a. The trimmed code matches an existing item of the tenant: the save is rejected with `MASTERDATA_CODE_DUPLICATE`.
- 5a. A base-unit change is requested after at least one stock movement exists or while item conversions exist: the update is rejected with `MASTERDATA_BASE_UOM_LOCKED`.
- 6a. On-hand or in-transit quantity is non-zero or one open purchase order or sales order line references the item: deactivation is rejected with `MASTERDATA_ITEM_IN_USE`.
**Postconditions.**
- Exactly one tenant-scoped identity row exists for the item, and consumers project its code, description, base unit, tracking policy, and active flag.
**Requirements.** REQ-MDM-001, REQ-MDM-002, REQ-MDM-007, REQ-MDM-012

#### UC-MDM-02 — Maintain UOM conversions

**Primary actor.** Master data administrator
**Trigger.** A purchasing or sales unit differs from the item's base unit.
**Preconditions.**
- The item exists with a stored base unit of measure.
- The alternate unit exists in the tenant unit catalog.
**Main flow.**
1. The administrator selects the item and its base unit of measure.
2. The administrator adds an alternate unit and a conversion factor with eight decimal places.
3. The system validates that the factor is greater than zero.
4. The system converts 10 alternate units to base units and converts the result back to the alternate unit.
5. The administrator saves; the system stores the single-step conversion and publishes `UomConversionChanged`.
**Alternate flows.**
- 2a. The requested pair is reachable only through the existing conversions A→B and B→C: the save is rejected with `MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED`.
- 3a. The factor is `0.00000000`: the save is rejected with `MASTERDATA_CONVERSION_FACTOR_INVALID`.
- 4a. The round trip deviates from 10.000000 alternate units by more than 0.000001: the save is rejected with `MASTERDATA_CONVERSION_ROUNDTRIP_MISMATCH`.
**Postconditions.**
- One conversion row exists for the item and alternate unit pair, and Inventory applies it to every stock posting of that unit.
**Requirements.** REQ-MDM-004, REQ-MDM-005, REQ-MDM-012

#### UC-MDM-03 — Maintain item company settings per legal entity

**Primary actor.** Master data administrator
**Trigger.** An item becomes transactable in a legal entity.
**Preconditions.**
- The item identity row exists.
- The administrator is authorized for the target legal entity scope.
**Main flow.**
1. The administrator selects the item and the legal entity.
2. The administrator enters purchasing defaults: purchasing unit, purchasing tax code, and buyer group.
3. The administrator enters sales defaults: sales unit, price list, and sales tax code.
4. The administrator enters inventory defaults: default warehouse, default storage location, and receipt stock status; when the receipt stock status is omitted it inherits the item category default.
5. The administrator enters the optional base sales price and base purchase price and saves the settings row.
6. The system validates the tax codes against the legal entity tax-code catalog, the price list against the legal entity, the warehouse and storage location against the legal entity, and every currency against the active tenant currency catalog.
7. The system returns the identity row and that entity's settings row in one response.
**Alternate flows.**
- 1a. The legal entity does not belong to the tenant: the request is rejected with `MASTERDATA_SETTINGS_SCOPE_INVALID`; the caller's assignment does not cover the legal entity: the request is rejected with `PLATFORM_SCOPE_FORBIDDEN`.
- 2a. The tax code, price list, warehouse, or storage location belongs to another legal entity or the location does not belong to the selected warehouse: the save is rejected with `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- 2b. The legal entity base currency is not active in the tenant currency catalog while a base price is supplied: the save is rejected with `MASTERDATA_CURRENCY_UNKNOWN`.
- 3a. The chosen purchasing or sales unit has no conversion to the base unit: the save is rejected with `MASTERDATA_CONVERSION_MISSING`.
**Postconditions.**
- A settings row exists for the item and entity, and purchase order lines, sales order lines, and stock postings for that pair pass validation.
**Requirements.** REQ-MDM-006, REQ-MDM-013, REQ-MDM-014

#### UC-MDM-04 — Change an item's tracking policy

**Primary actor.** Master data administrator
**Trigger.** An item starts or stops being lot-tracked or serial-tracked.
**Preconditions.**
- The item identity row exists and the administrator holds `masterdata.item.write`.
**Main flow.**
1. The administrator opens the item and selects a new tracking policy.
2. The system queries Inventory for at least one stock ledger entry of the item.
3. The system validates the required-expiry flag against the selected policy.
4. The administrator confirms; the system stores the new policy and publishes `ItemUpdated`.
**Alternate flows.**
- 2a. At least one stock ledger entry exists: the change is rejected with `MASTERDATA_TRACKING_POLICY_LOCKED`.
- 3a. Required-expiry is set on the none policy: the change is rejected with `MASTERDATA_TRACKING_POLICY_INVALID`.
**Postconditions.**
- The stored tracking policy equals the requested policy, or remains unchanged with no event published.
**Requirements.** REQ-MDM-003, REQ-MDM-012

#### UC-MDM-05 — Create or update an item category

**Primary actor.** Master data administrator
**Trigger.** A grouping of items is introduced or renamed.
**Preconditions.**
- The administrator holds `masterdata.category.write` for the tenant.
**Main flow.**
1. The administrator enters the category code, name, and optional parent category.
2. The system trims the code and validates tenant-wide uniqueness case-insensitively.
3. The administrator sets the default tracking policy and default receipt stock status for the category, or updates those fields and the parent through `PATCH /api/v1/item-categories/{categoryId}`.
4. The system validates that the category is not its own parent and that the new parent is not a descendant of the category.
5. The system stores the category and makes it selectable for items and item filters; deactivation clears the active flag through `POST /api/v1/item-categories/{categoryId}/deactivate`.
**Alternate flows.**
- 1a. The parent category is the category itself or one of its own descendants: the save is rejected with `MASTERDATA_CATEGORY_CYCLE`.
- 2a. The trimmed code matches an existing category of the tenant: the save is rejected with `MASTERDATA_CODE_DUPLICATE`.
**Postconditions.**
- One category row exists with its defaults, and items created after the change inherit the default tracking policy until overridden, and item company settings inherit the default receipt stock status until overridden.
**Requirements.** REQ-MDM-001

#### UC-MDM-06 — Create a business partner with addresses and contacts

**Primary actor.** Master data administrator
**Trigger.** A new supplier or customer organization is onboarded.
**Preconditions.**
- The administrator holds `masterdata.partner.write` for the tenant.
**Main flow.**
1. The administrator enters the partner code, legal name, and country of registration.
2. The system trims the code and validates tenant-wide uniqueness case-insensitively.
3. The administrator adds billing, shipping, and registered addresses for a legal entity, and updates or deactivates them through `PATCH /api/v1/business-partners/{partnerId}/addresses/{addressId}` and `POST /api/v1/business-partners/{partnerId}/addresses/{addressId}/deactivate`.
4. The administrator optionally marks one billing address and one shipping address as default.
5. The administrator adds contacts with name, email address, and telephone number, and updates or deactivates them through `PATCH /api/v1/business-partners/{partnerId}/contacts/{contactId}` and `POST /api/v1/business-partners/{partnerId}/contacts/{contactId}/deactivate`.
6. The administrator updates the partner identity through `PATCH /api/v1/business-partners/{partnerId}` with `If-Match`, changing name, country, customer or supplier role flags, or active flag; the response carries `isCustomer`, `isSupplier`, `createdAt`, and `updatedAt`.
7. The system authorizes every read and write against the address legal entity scope, stores the partner, its addresses, and its contacts, then publishes `BusinessPartnerUpdated`.
**Alternate flows.**
- 1a. The trimmed code matches an existing partner of the tenant: the save is rejected with `MASTERDATA_CODE_DUPLICATE`.
- 3a. An address legal entity lies outside the tenant: the save is rejected with `MASTERDATA_SETTINGS_SCOPE_INVALID`; the caller's assignment does not cover the legal entity: the save is rejected with `PLATFORM_SCOPE_FORBIDDEN`.
- 4a. A second default billing address is set for the same partner and legal entity: the save is rejected with `MASTERDATA_ADDRESS_DEFAULT_CONFLICT`.
- 5a. A contact carries neither an email address nor a telephone number: the save is rejected with `MASTERDATA_VALUE_INVALID`.
- 6a. The partner holds a customer or supplier profile and the update clears the matching `isCustomer` or `isSupplier` flag: the save is rejected with `MASTERDATA_PARTNER_PROFILE_REQUIRED`.
- 6b. `If-Match` is absent or stale: the save is rejected with `PLATFORM_PRECONDITION_REQUIRED` or `PLATFORM_CONCURRENCY_CONFLICT`.
**Postconditions.**
- The partner identity row, its addresses, and its contacts are stored, and consumers project the code, legal name, and active flag.
**Requirements.** REQ-MDM-001, REQ-MDM-008, REQ-MDM-009, REQ-MDM-012, REQ-MDM-017

#### UC-MDM-07 — Maintain a customer profile

**Primary actor.** Sales administrator
**Trigger.** A partner starts selling to the tenant.
**Preconditions.**
- The partner identity row exists.
- The actor holds `masterdata.customer.write` for the legal entity scope.
**Main flow.**
1. The actor enables the customer profile on the existing partner.
2. The actor selects the sales currency and the price list and sets the tax code.
3. The system validates the tax code against the legal entity tax-code catalog, the sales currency against the active tenant catalog, and the price list against the legal entity.
4. The actor selects the default payment terms for the profile and the optional credit-limit reference.
5. The system authorizes the operation against the legal-entity scope, stores the profile on the existing partner row, and publishes `BusinessPartnerUpdated`.
**Alternate flows.**
- 1a. The legal entity does not belong to the tenant: the save is rejected with `MASTERDATA_SETTINGS_SCOPE_INVALID`; the caller's assignment does not cover the legal entity: the save is rejected with `PLATFORM_SCOPE_FORBIDDEN`.
- 2a. The tax code or price list belongs to another legal entity: the save is rejected with `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- 2b. The currency code is absent or inactive in the tenant catalog: the save is rejected with `MASTERDATA_CURRENCY_UNKNOWN`.
- 4a. The selected payment term id or code is absent or inactive in the tenant catalog: the save is rejected with `MASTERDATA_PAYMENT_TERM_UNKNOWN` and an inactive term is never attached to the profile.
**Postconditions.**
- The partner holds a customer profile carrying price list, sales currency, and credit limit reference, with one partner row in the partner table.
**Requirements.** REQ-MDM-008, REQ-MDM-012, REQ-MDM-013

#### UC-MDM-08 — Maintain a supplier profile

**Primary actor.** Procurement officer
**Trigger.** A partner starts supplying the tenant.
**Preconditions.**
- The partner identity row exists.
- The actor holds `masterdata.supplier.write` for the legal entity scope.
**Main flow.**
1. The actor enables the supplier profile on the existing partner.
2. The actor selects the payment terms and the purchasing currency.
3. The actor selects the supplier tax registration used for purchase documents.
4. The system validates the purchasing currency against the active tenant catalog, the terms against the tenant terms catalog, and the tax registration against the partner and legal entity.
5. The system authorizes the operation against the legal-entity scope, stores the profile on the existing partner row, and publishes `BusinessPartnerUpdated`.
**Alternate flows.**
- 1a. The legal entity does not belong to the tenant: the save is rejected with `MASTERDATA_SETTINGS_SCOPE_INVALID`; the caller's assignment does not cover the legal entity: the save is rejected with `PLATFORM_SCOPE_FORBIDDEN`.
- 2a. The currency code is absent or inactive in the tenant catalog: the save is rejected with `MASTERDATA_CURRENCY_UNKNOWN`.
- 2b. The selected payment term id or code is absent or inactive in the tenant catalog: the save is rejected with `MASTERDATA_PAYMENT_TERM_UNKNOWN` and an inactive term is never attached to the profile.
- 3a. The tax registration belongs to another partner or is inactive: the save is rejected with `MASTERDATA_TAX_REGISTRATION_MISMATCH`.
**Postconditions.**
- The partner holds a supplier profile with payment terms and purchasing currency, and purchase order defaults resolve from it.
**Requirements.** REQ-MDM-008, REQ-MDM-010, REQ-MDM-012

#### UC-MDM-09 — Maintain payment terms

**Primary actor.** Accounting administrator
**Trigger.** A new settlement arrangement is agreed with suppliers or customers.
**Preconditions.**
- The actor holds `masterdata.paymentterms.write` for the tenant.
**Main flow.**
1. The actor enters the terms code, name, and net days.
2. The actor selects the due-date rule of invoice date or end of month.
3. The actor adds an early-payment discount percentage with its discount days.
4. The system validates net days between 1 and 365 and discount days below net days.
5. The actor may update or deactivate the terms through `PATCH /api/v1/payment-terms/{paymentTermId}` and `POST /api/v1/payment-terms/{paymentTermId}/deactivate`, carrying the current version in `If-Match`; inactive terms remain readable for existing profiles but are not selectable for new profile assignments.
6. The system stores the terms change, increments the version, and publishes `PaymentTermsChanged`.
**Alternate flows.**
- 1a. The trimmed terms code matches an existing terms row of the tenant: the save is rejected with `MASTERDATA_CODE_DUPLICATE`.
- 3a. Discount days equal or exceed net days: the save is rejected with `MASTERDATA_PAYMENT_TERMS_INVALID`.
- 5a. A profile saves a deactivated payment term by id or code: the save is rejected with `MASTERDATA_PAYMENT_TERM_UNKNOWN`.
**Postconditions.**
- The terms are selectable on partner profiles, and each invoice request that uses them stores the computed due date.
**Requirements.** REQ-MDM-001, REQ-MDM-010

#### UC-MDM-10 — Maintain a tax registration for a partner

**Primary actor.** Accounting administrator
**Trigger.** A partner supplies a tax registration number for a country.
**Preconditions.**
- The partner identity row exists.
- The actor holds `masterdata.taxregistration.write` for the tenant.
**Main flow.**
1. The actor selects the partner and the country of registration.
2. The actor selects the tax type and enters the registration number.
3. The system validates the number against the generic format of 4 to 32 alphanumeric characters, dots, or hyphens, or the country-specific rule where one applies.
4. The system validates uniqueness for the partner, country, and tax type combination.
5. The system stores the registration and publishes `BusinessPartnerUpdated`; updates and deactivations use `PATCH /api/v1/business-partners/{partnerId}/tax-registrations/{registrationId}` and `POST /api/v1/business-partners/{partnerId}/tax-registrations/{registrationId}/deactivate`.
**Alternate flows.**
- 3a. The number fails the format: the save is rejected with `MASTERDATA_TAX_NUMBER_INVALID`.
- 4a. An identical registration exists for the same partner, country, and tax type: the save is rejected with `MASTERDATA_TAX_REGISTRATION_DUPLICATE`.
**Postconditions.**
- The registration is stored and resolvable when a tax code of the legal entity is applied to a document line.
**Requirements.** REQ-MDM-011, REQ-MDM-012

#### UC-MDM-11 — Maintain price lists, price-list entries, and supplier item prices

**Primary actor.** Master data administrator, sales administrator, procurement officer
**Trigger.** A legal entity prices items through a price list or negotiates supplier item prices.
**Preconditions.**
- The legal entity belongs to the tenant and the caller is authorized for it.
- The item, tenant UOM catalog, tenant currency catalog, and active supplier profile exist.
**Main flow.**
1. The administrator creates a price list through `POST /api/v1/price-lists` with legal entity, code, name, and optional currency; the currency defaults to and must equal the legal entity base currency.
2. The administrator adds dated entries through `POST /api/v1/price-lists/{priceListId}/entries` with item, unit, price, effective-from, and optional effective-to.
3. The system normalizes the price to the item base unit; when the request unit is not the item base unit it requires an item conversion and stores the base unit code on the entry.
4. The system rejects an active entry whose date range overlaps another active entry for the same price list and item.
5. The administrator records a supplier item price through `POST /api/v1/supplier-item-prices` with legal entity, supplier, item, unit, price, currency, and effective dates; the supplier must hold an active profile in that legal entity.
6. The administrator deactivates a price list, entry, or supplier item price through its `PATCH .../deactivate` route carrying the current version in `If-Match`; reads and writes are authorized against the owning legal entity.
**Alternate flows.**
- 1a. The currency is absent or inactive in the tenant currency catalog: the request is rejected with `MASTERDATA_CURRENCY_UNKNOWN`.
- 1b. The currency does not equal the legal entity base currency: the request is rejected with `MASTERDATA_VALUE_INVALID`.
- 3a. The requested unit has no conversion to the item base unit: the request is rejected with `MASTERDATA_CONVERSION_MISSING`.
- 4a. The effective range overlaps an active entry for the same list or supplier, item, and date range: the request is rejected with `MASTERDATA_VALUE_INVALID`.
- 5a. The supplier is inactive or lacks an active profile for the legal entity: the request is rejected with `MASTERDATA_PARTNER_PROFILE_REQUIRED` or `MASTERDATA_PARTNER_INACTIVE`.
- 6a. The caller lacks scope on the owning legal entity: the request is rejected with `PLATFORM_SCOPE_FORBIDDEN`.
**Postconditions.**
- Price-list entries and supplier item prices are stored with base-unit prices and legal-entity base currency, active ranges do not overlap, and deactivated rows are retained for history.
**Requirements.** REQ-MDM-013, REQ-MDM-015

#### UC-MDM-12 — Resolve sales and purchase prices

**Primary actor.** Sales order and quotation processing, procurement purchasing
**Trigger.** A sales quotation/order line or purchase order line needs a unit price without an explicit manual price.
**Preconditions.**
- The item and item company settings exist for the legal entity.
- The caller supplies tenant, legal entity, partner, item, date, and optional unit of measure.
**Main flow.**
1. Sales calls `IPriceResolver.ResolveSales(PriceQuery)`; the resolver first reads the customer's active legal-entity profile price list and selects the latest active effective entry for the item and date, returning source `price_list` and the entry id.
2. When no price-list entry applies, sales falls back to the item company `BaseSalesPrice`, returning source `item_base` and the settings id.
3. Procurement calls `IPriceResolver.ResolvePurchase(PriceQuery)`; the resolver selects the latest active effective supplier item price for the supplier, item, legal entity, and date, returning source `supplier` and the supplier-price id.
4. When no supplier price applies, procurement falls back to the item company `BasePurchasePrice`, returning source `item_default` and the settings id.
5. When the query carries a non-base UOM, the resolver verifies an item conversion exists before returning the base-unit price.
**Alternate flows.**
- 1a. The item has no company settings in the legal entity: the call is rejected with `MASTERDATA_ITEM_SETTINGS_MISSING`.
- 1b. Sales finds neither a price-list entry nor a base sales price: the call is rejected with `SALES_PRICE_NOT_FOUND`.
- 3a. Procurement finds neither a supplier price nor a base purchase price: the call is rejected with `PROCUREMENT_PRICE_NOT_FOUND`.
- 4a. The query UOM has no conversion to the item base unit: the call is rejected with `MASTERDATA_CONVERSION_MISSING`.
**Postconditions.**
- Callers store the resolved unit price, currency, source, and reference id on their document line; the resolver does not mutate master data or documents.
**Requirements.** REQ-MDM-006, REQ-MDM-016

#### 27.4 Functional requirements

#### REQ-MDM-001 — Master-data codes are unique per tenant

**Requirement.** The system shall enforce tenant-wide uniqueness of item, business-partner, unit-of-measure, and item-category codes on the trimmed, case-insensitive value through a database unique constraint that includes `tenant_id`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Creating item code `RM-100` and then ` rm-100 ` in the same tenant is rejected with `MASTERDATA_CODE_DUPLICATE` and the second row is absent.
- Creating `RM-100` in a second tenant succeeds, leaving 2 rows with distinct `tenant_id` values.
- The unique index on each of the four tables lists `tenant_id` as its leading column.
**Source.** §5.3; DEC-05; IV-ORG-01

#### REQ-MDM-002 — Item type is restricted to the eight-value enumeration

**Requirement.** The system shall reject an item type outside the enumeration raw material, packaging, component, semi-finished, finished good, consumable, service, and non-stock with `MASTERDATA_ITEM_TYPE_UNKNOWN`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Item type `component` is stored and returned by the item read endpoint.
- Item type `sub_assembly` is rejected with `MASTERDATA_ITEM_TYPE_UNKNOWN` and no item row is written.
- The stored column constraint admits exactly 8 values and rejects a ninth at the database level.
**Source.** §5.3; §17; DEC-05

#### REQ-MDM-003 — Tracking policy is locked once stock exists

**Requirement.** The system shall reject a change to an item's tracking policy when at least one stock ledger entry exists for that item.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- For an item with 0 ledger entries, a change from none to lot succeeds and the stored policy reads `lot`.
- For an item with 1 ledger entry, the same change is rejected with `MASTERDATA_TRACKING_POLICY_LOCKED` and the stored policy remains `none`.
- Setting required-expiry on a none policy is rejected with `MASTERDATA_TRACKING_POLICY_INVALID`.
**Source.** §6.2; DEC-11; IV-INV-05; UC-MDM-04

#### REQ-MDM-004 — UOM conversion is single-step and round-trip exact

**Requirement.** The system shall store each unit-of-measure conversion as a single-step factor of eight decimal places between an item's base unit and one alternate unit, rejecting a request that is satisfiable only through a transitive chain.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A conversion with factor `1.00000000` converts 12 alternate units to 12.000000 base units.
- A request to convert unit C through the existing conversions A→B and B→C is rejected with `MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED`.
- Converting 7.500000 base units to the alternate unit and back yields a deviation of 0.000000, inside the 0.000001 tolerance.
**Source.** §5.3; DEC-06; UC-MDM-02

#### REQ-MDM-005 — Conversion factor and base unit are guarded

**Requirement.** The system shall reject a conversion change whose factor is not greater than zero and a base-unit change for an item that has at least one stock movement.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A factor of `0.00000000` is rejected with `MASTERDATA_CONVERSION_FACTOR_INVALID`.
- A factor of `-2.50000000` is rejected with `MASTERDATA_CONVERSION_FACTOR_INVALID`.
- Changing the base unit from `KG` to `G` on an item with 4 stock movements is rejected with `MASTERDATA_BASE_UOM_LOCKED` and the stored base unit remains `KG`.
**Source.** §5.3; DEC-06; IV-MFG-02

#### REQ-MDM-006 — Item company settings gate every transaction

**Requirement.** The system shall reject a purchase order line, sales order line, or stock posting whose item has no company settings row for the document's legal entity, and shall store per-entity purchasing and sales defaults (units, tax codes, buyer group, price list, default warehouse and storage location, receipt stock status) and optional base sales and purchase prices with legal-entity scope authorization and validation against the tenant and legal-entity catalogs.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A purchase order line for item `FG-200` in legal entity L1 without a settings row is rejected with `MASTERDATA_ITEM_SETTINGS_MISSING` or `PROCUREMENT_ITEM_SETTINGS_MISSING` at the calling module boundary.
- The same line succeeds after the settings row for (item `FG-200`, entity L1) is stored.
- A settings row for (item `FG-200`, entity L2) leaves the L1 line rejected with `MASTERDATA_ITEM_SETTINGS_MISSING`.
- Reading or writing settings for a legal entity outside the tenant or caller scope is rejected with `MASTERDATA_SETTINGS_SCOPE_INVALID` or `PLATFORM_SCOPE_FORBIDDEN`; an unknown tax code, price list, warehouse, or mismatched storage location is rejected with `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- A purchasing or sales unit without a conversion to the base unit is rejected with `MASTERDATA_CONVERSION_MISSING`.
**Source.** §5.3; DEC-05; IV-ORG-02

#### REQ-MDM-007 — Item deactivation requires zero stock and no open document

**Requirement.** The system shall reject item deactivation while the item's on-hand or in-transit quantity is non-zero or at least one open document references the item.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An item with on-hand 0.000000 and 0 open documents is deactivated and its active flag reads `false`.
- An item with on-hand 1.000000 is rejected with `MASTERDATA_ITEM_IN_USE`.
- An item with on-hand 0.000000 and in-transit 1.000000 is rejected with `MASTERDATA_ITEM_IN_USE`.
- An item with on-hand 0.000000 referenced by 1 open purchase order line is rejected with `MASTERDATA_ITEM_IN_USE`.
- An item with on-hand 0.000000 referenced by 1 open sales order line is rejected with `MASTERDATA_ITEM_IN_USE`.
**Source.** §5.3; DEC-28; UC-MDM-01

#### REQ-MDM-008 — One partner row carries both commercial profiles

**Requirement.** The system shall store a customer profile and a supplier profile on the same business-partner identity row without creating a second partner record, shall return `isCustomer`, `isSupplier`, `createdAt`, and `updatedAt` on every partner response, and shall reject clearing `isCustomer` or `isSupplier` through `PATCH /api/v1/business-partners/{partnerId}` while the partner still holds the corresponding profile with `MASTERDATA_PARTNER_PROFILE_REQUIRED`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Enabling both profiles on partner `BP-0042` leaves exactly 1 row for that code in the partner table.
- A partner with 0 profiles used on a document line is rejected with `MASTERDATA_PARTNER_PROFILE_REQUIRED`.
- The partner read response returns the customer object and the supplier object with the identical `partnerId` value, together with `isCustomer`, `isSupplier`, `createdAt`, and `updatedAt`.
- Patching a partner that holds a customer profile to `isCustomer: false` is rejected with `MASTERDATA_PARTNER_PROFILE_REQUIRED`; after the profile is removed the same patch succeeds.
**Source.** §5.3; §17; DEC-05

#### REQ-MDM-009 — Address roles and per-entity defaults

**Requirement.** The system shall hold partner addresses under the roles billing, shipping, and registered, with at most one default billing address and at most one default shipping address per partner per legal entity.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Storing a second default billing address for partner `BP-0042` in legal entity L1 is rejected with `MASTERDATA_ADDRESS_DEFAULT_CONFLICT`.
- The same partner holds 1 default billing address in L1 and 1 in L2, giving 2 stored defaults across 2 entities.
- An address stored with role `registered` leaves both default flags unchanged.
**Source.** §4.2; §5.3; UC-MDM-06

#### REQ-MDM-010 — Payment terms compute a stored due date

**Requirement.** The system shall compute an invoice due date from the payment terms' net days and due-date rule and store that date on the invoice request, and shall reject saving a customer or supplier profile that references an absent or inactive payment term by id or code with `MASTERDATA_PAYMENT_TERM_UNKNOWN`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- 30 net days on rule invoice date, applied to invoice date 2027-03-04, stores a due date of 2027-04-03.
- 30 net days on rule end of month, applied to invoice date 2027-03-04, stores a due date of 2027-04-30.
- Terms of 45 net days with 60 discount days are rejected with `MASTERDATA_PAYMENT_TERMS_INVALID`.
- Saving a customer or supplier profile with an inactive payment term id or code is rejected with `MASTERDATA_PAYMENT_TERM_UNKNOWN`, while reading an existing profile still returns its stored inactive term code for identification.
**Source.** §9.3; DEC-08; UC-MDM-09

#### REQ-MDM-011 — Tax registrations are unique and format-checked

**Requirement.** The system shall reject a partner tax registration that duplicates an existing registration for the same partner, country, and tax type or that fails the generic registration-number format of 4 to 32 alphanumeric characters, dots, or hyphens, or the country-specific rule where one applies.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A second VAT registration `DE811234567` for partner `BP-0042`, country `DE`, is rejected with `MASTERDATA_TAX_REGISTRATION_DUPLICATE`.
- A registration number shorter than 4 or longer than 32 characters, or carrying a character outside letters, digits, dots, and hyphens, is rejected with `MASTERDATA_TAX_NUMBER_INVALID`.
- A `DE` VAT number of 6 characters is rejected with `MASTERDATA_TAX_NUMBER_INVALID`.
- The same number stored under tax type `EXCISE` for the same partner and country is accepted.
**Source.** §12.2; DEC-22; UC-MDM-10

#### REQ-MDM-012 — Master-data changes publish projection events

**Requirement.** The system shall publish `ItemCreated`, `ItemUpdated`, `ItemDeactivated`, `BusinessPartnerUpdated`, `UomConversionChanged`, and `PaymentTermsChanged` through the outbox carrying code, description, tracking policy, base unit, active flag, tenant ID, and event ID.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Updating an item description writes exactly 1 `ItemUpdated` outbox row carrying the previous and new description plus the event ID.
- Deactivating an item writes `ItemDeactivated` with `activeFlag: false` and no `ItemUpdated` row in the same transaction.
- Replaying `ItemCreated` by its event ID delivers the payload once and creates no duplicate projection row.
**Source.** §13.2; DEC-14; DEC-30

#### REQ-MDM-013 — Currency values come from the tenant catalog

**Requirement.** The system shall restrict item, partner, price-list, and ledger currency values to codes present in the tenant currency catalog carrying an ISO 4217 code, minor units, an active flag, and a version; currency updates and deactivations require `If-Match` with the current version, reject a missing header with `PLATFORM_PRECONDITION_REQUIRED`, and reject a stale version with `PLATFORM_CONCURRENCY_CONFLICT`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A customer profile set to `IDR`, where the catalog holds `IDR` with 2 minor units, stores the code with 2 minor units.
- A customer profile set to `XYZ` is rejected with `MASTERDATA_CURRENCY_UNKNOWN`.
- A price list, price-list entry, or supplier item price whose stored or requested currency does not equal the legal entity base currency is rejected with `MASTERDATA_VALUE_INVALID`.
- Currencies are updated and deactivated through `PATCH /api/v1/currencies/{code}` and `POST /api/v1/currencies/{code}/deactivate`; deactivating a catalog currency blocks new assignments while existing documents keep their stored code.
- `PATCH /api/v1/currencies/{code}` updates `minorUnits` and/or `isActive` and increments `version`; sending a stale `If-Match` returns 409 `PLATFORM_CONCURRENCY_CONFLICT` and leaves the row unchanged, while omitting `If-Match` returns `PLATFORM_PRECONDITION_REQUIRED`.
- `POST /api/v1/currencies/{code}/deactivate` stores `isActive: false` and increments `version`; repeating deactivation at the current version returns the unchanged inactive row, and `PATCH /api/v1/currencies/{code}` with `{"isActive": true}` reactivates it under the current `If-Match`.
**Source.** §5.3; §22; DEC-06; DEC-07

#### REQ-MDM-014 — A read returns one entity's settings only

**Requirement.** The system shall return, for a master-data read in a legal-entity context, the tenant identity row together with the settings row of that legal entity only.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Reading item `FG-200` in legal entity L1 returns 1 identity object and 1 settings object whose `legalEntityId` is L1.
- Item `FG-200` holds settings in L1 and L2; the L1 response contains no L2 field values.
- Reading an item with no settings row in L1 returns the identity object, an absent settings object, and HTTP status 200.
**Source.** §5.3; DEC-02; DEC-05; UC-MDM-03

#### REQ-MDM-015 — Price lists and supplier item prices are legal-entity scoped

**Requirement.** The system shall store price lists per legal entity with a base-currency code, price-list entries per item and effective date range with unit price stored per item base unit, and supplier item prices per legal entity, supplier, item, and effective date range, rejecting missing conversions, overlapping active ranges, and currencies outside the legal entity base currency or active tenant currency catalog.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Creating a price-list entry of `12.5000` for item `FG-200` returns unit price `12.5000` and `uomCode` equal to the item base unit.
- Creating an entry with a different UOM without an item conversion is rejected with `MASTERDATA_CONVERSION_MISSING`; with a conversion, the stored unit price is converted to the base unit and `uomCode` is the base unit.
- Creating a second active entry for the same price list, item, and overlapping dates is rejected with `MASTERDATA_VALUE_INVALID`.
- Creating a supplier item price of `11.2500` for an active supplier profile succeeds; a price list, entry, or supplier price in a currency other than the legal entity base currency is rejected with `MASTERDATA_VALUE_INVALID`, and an unknown currency is rejected with `MASTERDATA_CURRENCY_UNKNOWN`.
- Deactivating a price list, entry, or supplier item price through its `PATCH .../deactivate` route clears `isActive` and retains the row with an incremented version.
**Source.** §5.3; §22; UC-MDM-11

#### REQ-MDM-016 — Sales and purchase prices resolve through one contract

**Requirement.** The system shall expose `IPriceResolver.ResolveSales(PriceQuery)` and `ResolvePurchase(PriceQuery)` returning unit price, currency, source (`price_list`, `item_base`, `supplier`, `item_default`), and reference id; sales resolves the customer's legal-entity price list's latest active effective entry for the item and date before item company `BaseSalesPrice`, and procurement resolves the active supplier item price for the supplier, item, and date before item company `BasePurchasePrice`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With an active price-list entry `12.5000` and item base `9.7500`, resolving sales on the effective date returns `12.5000`, source `price_list`, and the entry id.
- After deactivating the entry, resolving sales returns `9.7500`, source `item_base`, and the settings id.
- With an active supplier price `11.2500` and item default `12.0000`, resolving purchase returns `11.2500`, source `supplier`, and the supplier-price id; without either, the call is rejected with `PROCUREMENT_PRICE_NOT_FOUND`.
- Missing item company settings is rejected with `MASTERDATA_ITEM_SETTINGS_MISSING`; missing sales price is rejected with `SALES_PRICE_NOT_FOUND`; a query UOM without a conversion is rejected with `MASTERDATA_CONVERSION_MISSING`.
**Source.** §5.3; §9.3; UC-MDM-12

#### REQ-MDM-017 — Master-data categories and reference records support update and deactivation

**Requirement.** The system shall enforce category default tracking policy and receipt stock status, reject category cycles with `MASTERDATA_CATEGORY_CYCLE`, and provide update and deactivation routes for categories, payment terms, tax registrations, partner addresses, partner contacts, and currencies with optimistic concurrency through `If-Match` for versioned rows while preserving scope authorization and legal-entity ownership validation.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Setting a category as its own or a descendant's parent is rejected with `MASTERDATA_CATEGORY_CYCLE`.
- Creating an item without a tracking policy inherits the category `defaultTrackingPolicy`; saving item company settings without `receiptStockStatus` inherits the category `defaultReceiptStockStatus`.
- Each of categories, payment terms, tax registrations, partner addresses, partner contacts, and currencies can be updated and deactivated through its documented route, with inactive records retained and version incremented; partner subresource updates and deactivations carry the current `If-Match` and stale versions are rejected with `PLATFORM_CONCURRENCY_CONFLICT`.
- Address reads and writes outside the caller's legal-entity scope are rejected with `PLATFORM_SCOPE_FORBIDDEN` or hidden from the list.
- The currency catalog supports `PATCH /api/v1/currencies/{code}` for `minorUnits` and `isActive`, including reactivation with `isActive: true` under `If-Match`, and `POST /api/v1/currencies/{code}/deactivate` for deactivation; business partner updates clear a customer or supplier role only after its profile is gone.
- Every `PATCH /api/v1/business-partners/{partnerId}`, partner-address, partner-contact, tax-registration, payment-term, and currency update without `If-Match` is rejected with `PLATFORM_PRECONDITION_REQUIRED`.
**Source.** §5.3; UC-MDM-05, UC-MDM-06, UC-MDM-09, UC-MDM-10

#### 27.5 Module invariants

- Master-data identity is tenant-scoped: one row per code per tenant, never one row per legal entity.
- A code is never reused after deactivation, so historical documents keep a resolvable reference.
- A settings row never references an item, partner, price list, or tax code of another tenant.
- A price list belongs to one legal entity, uses that entity's base currency, and its entries store prices per item base unit with non-overlapping active date ranges.
- A supplier item price belongs to one legal entity, supplier, item, and base-currency range with non-overlapping active dates.
- A set of conversions never introduces a second base unit for an item.
- A master-data write never changes a stock quantity, a ledger balance, or a journal amount.

#### 27.6 Published integration events

| Event or contract | Direction | Counterpart | Payload essential fields |
| --- | --- | --- | --- |
| `ItemCreated` | Published | Inventory, Procurement, Sales, Manufacturing, Reporting | event ID, tenant ID, item ID, code, description, item type, base unit, tracking policy, active flag |
| `ItemUpdated` | Published | Inventory, Procurement, Sales, Manufacturing, Reporting | event ID, tenant ID, item ID, code, description, tracking policy, base unit, active flag, changed fields |
| `ItemDeactivated` | Published | Inventory, Procurement, Sales, Reporting | event ID, tenant ID, item ID, code, deactivation timestamp, active flag `false` |
| `BusinessPartnerUpdated` | Published | Procurement, Sales, Accounting, Reporting | event ID, tenant ID, partner ID, code, legal name, customer profile flag, supplier profile flag, active flag |
| `UomConversionChanged` | Published | Inventory, Procurement, Sales, Manufacturing | event ID, tenant ID, item ID, base unit, alternate unit, factor with eight decimals |
| `PaymentTermsChanged` | Published | Procurement, Sales, Accounting | event ID, tenant ID, terms code, net days, due-date rule, discount percentage, discount days |
| `IPriceResolver` (`ResolveSales`, `ResolvePurchase`) | Published contract | Sales, Procurement | tenant, legal entity, partner, item, date, UOM; resolved unit price, currency, source (`price_list`, `item_base`, `supplier`, `item_default`), reference id; missing settings returns `MASTERDATA_ITEM_SETTINGS_MISSING`, missing prices return `SALES_PRICE_NOT_FOUND` or `PROCUREMENT_PRICE_NOT_FOUND`, missing conversion returns `MASTERDATA_CONVERSION_MISSING` |

#### 27.7 Consumed contracts and events

| Contract | Counterpart | Purpose |
| --- | --- | --- |
| Authorization evaluation | Platform | Resolves `masterdata.*` permission and scope before any read or write, per §13.2 rules 1–2 |
| Session tenant claim | Platform | Supplies `tenant_id` and the caller identity for every operation; client-supplied tenant identifiers are ignored (DEC-02) |
| Legal-entity profile | Platform | Supplies base currency and IANA timezone used to validate settings rows and price-list/supplier-price currencies |
| Scope authorization | Platform | Demands legal-entity scope through `IScopeAuthorizer` for settings, pricing, profile, address, and legal-entity-filtered reads and writes |
| Warehouse directory | Platform | Validates default warehouse and storage location against the legal entity and warehouse ownership |
| Stock existence and movement queries | Inventory | Answers whether any stock ledger entry or non-zero on-hand exists for an item, which decides the tracking-policy lock, base-unit lock, and deactivation gate |
| Open purchase-order line reader | Procurement | Answers whether an open purchase order line references an item for the deactivation gate |
| Open sales-order line reader | Sales | Answers whether an open sales order line references an item for the deactivation gate |
| Tax-code directory | Accounting | Validates tax codes against the legal entity tax-code catalog |

Master Data consumes no integration events; it resolves the stock, open-order, legal-entity, warehouse, and tax-code facts above through synchronous contracts so that policy locks, deactivation decisions, and settings validation read the authoritative data at the moment of the request.
## 28. Inventory & Warehouse

Inventory & Warehouse is the single authority for stock quantity, stock status, reservations, inventory valuation, and lot genealogy. It records every physical movement as an immutable ledger entry and maintains the balance and valuation projections that reservation, issue, and reporting decisions read. Procurement, Sales, Manufacturing, and Quality request stock effects through its contracts; none of them writes stock.

#### 28.1 Purpose and scope

The module owns warehouses and storage locations as stock dimensions, the stock ledger, the balance projection per stock key, the availability computation, reservations and their expiry, the stock-status machine, moving weighted average valuation per legal entity and item, legal-entity inventory timing settings, tracking policies at posting time, and lot genealogy. It also owns the posting operations that convert an approved commercial or production document into a stock fact, and the outbox events that announce those facts.

The module does not own purchase orders, sales orders, production orders, inspection plans, or journal entries. It does not decide whether stock is acceptable: Quality decides, and Inventory applies the decision as a status transition. It does not compute production cost or WIP: Manufacturing supplies actuals, and Inventory values material at its own valuation. Every stock effect in the MVP passes through a posting operation defined in 28.4, and the module exposes no direct table write path to another module.

#### 28.2 Actors

| Actor | Description |
|---|---|
| Warehouse operator | Human role. Posts goods receipts, material issues, transfers, and counted quantities; confirms destination arrival. |
| Warehouse supervisor | Human role. Records adjustment reasons, creates stock adjustments and cycle counts, and reviews overdue in-transit transfers. |
| Adjustment approver | Human role. Approves a stock adjustment or cycle count whose absolute value delta exceeds 1 percent of the affected stock key's on-hand value, and is never its creator. |
| Order processor | Human role. Creates and releases reservations for sales and production demand. |
| Production operator | Human role. Confirms production output receipt against a released production order. |
| Returns clerk | Human role. Receives an authorized sales return into the warehouse. |
| Quality manager | Human role. Determines the disposition and applies it through the `ApplyDisposition` contract. |
| Quality engineer | Human role. Queries lot genealogy forward and backward for complaints and recalls. |
| Quality Management module | System actor. Answers `RequiresInspection` and initiates `ApplyDisposition`; never writes stock. |
| Master Data module | System actor. Supplies the item tracking policy and the item and location master records. |
| Platform module | System actor. Supplies tenant context, authorization, and scope. |
| Inventory scheduler | System actor. Releases expired reservations, retries pending stock-posting accounting, reports overdue in-transit transfers, and runs the daily projection reconciliation. |

#### 28.3 Use cases

#### UC-INV-01 — Post a goods receipt against a purchase order

**Primary actor.** Warehouse operator
**Trigger.** An approved purchase order has a supplier delivery at the warehouse.
**Preconditions.**
- The purchase order is `Approved` or `PartiallyReceived` and the operator is authorized for the legal entity and the receiving warehouse.
- The item carries company settings for the legal entity and an active tracking policy.
**Main flow.**
1. The operator selects the purchase order and the delivery lines.
2. The system resolves the tracking policy, the destination storage location, and the lot or serial identifiers.
3. The operator records the received quantity per line and confirms the posting.
4. The system validates the warehouse, the storage location, and the legal entity of the document.
5. The system calls `RequiresInspection` and fixes the stock status of each received line.
6. The system posts the ledger entries, the balance projection, the valuation update, and the outbox event in one transaction.
7. The system returns the receipt number `GR-2026-000123` and one movement reference per line.
**Alternate flows.**
- 2a. The item is lot-tracked and no lot is entered: the posting is rejected with `INVENTORY_LOT_REQUIRED` and 0 ledger entries are written.
- 2b. The request omits a storage location: Inventory records the line against the warehouse default storage location.
- 4a. The storage location belongs to another warehouse: the posting is rejected with `INVENTORY_LOCATION_WAREHOUSE_MISMATCH`.
- 4b. The warehouse belongs to another legal entity: the posting is rejected with `INVENTORY_WAREHOUSE_ENTITY_MISMATCH`.
- 5a. `RequiresInspection` answers true: the received quantity is recorded in `quality_hold` and becomes available only through `ApplyDisposition`.
- 6a. The same `Idempotency-Key` is presented a second time: the request returns `GR-2026-000123` with 0 new ledger entries.
**Postconditions.**
- Ledger entries exist for every received line and the balance projection holds the received quantity under the correct stock key.
- The moving weighted average unit cost is recomputed and stored on the movement, and `GoodsReceiptPosted` is in the outbox.
**Requirements.** REQ-INV-001, REQ-INV-002, REQ-INV-010, REQ-INV-012, REQ-INV-017, REQ-INV-018, REQ-INV-022, REQ-INV-023

#### UC-INV-02 — Issue materials to a production order

**Primary actor.** Warehouse operator
**Trigger.** A released production order requests material.
**Preconditions.**
- The production order is `Released` or `InProgress` with pinned formula and BOM revisions.
- The operator is authorized for the legal entity and the issuing warehouse.
**Main flow.**
1. The operator selects the production order and the material requirement lines.
2. The system computes the eligible available quantity for each stock key from the single server-side formula.
3. The operator confirms the issue quantity and the source storage location, optionally citing a reservation for the demand.
4. The system validates the tracking details, consumes any cited reservation in the posting transaction, checks eligible available quantity, and posts the issue at the current unit cost.
5. The system returns the issue number `GI-2026-000764` and the movement references.
**Alternate flows.**
- 3a. The requested 60.000000 exceeds an on-hand quantity of 40.000000: the issue is rejected with `INVENTORY_INSUFFICIENT_ON_HAND` and nothing posts.
- 3b. The item is serial-tracked and no serial is selected: the issue is rejected with `INVENTORY_SERIAL_REQUIRED`.
- 3c. Available stock is reserved and no reservation is cited: the issue is rejected with `INVENTORY_INSUFFICIENT_AVAILABLE` and nothing posts.
- 3d. A cited reservation is released, expired, belongs to another legal entity or stock key, or has insufficient open quantity: the issue is rejected with `INVENTORY_RESERVATION_NOT_OPEN` or `INVENTORY_RESERVATION_EXCEEDS_OPEN` and nothing posts.
- 4a. A row-lock conflict persists after one retry: the issue fails with `INVENTORY_CONCURRENCY_CONFLICT` and writes 0 entries.
**Postconditions.**
- Stock ledger entries exist for every issued line, the balance is decremented, the valuation value falls at an unchanged unit cost, and any cited reservation records the consumed quantity and remaining open quantity with the balance reserved quantity reduced.
- `GoodsIssuePosted` is in the outbox and the order's issued-quantity projection is updated from the event.
**Requirements.** REQ-INV-003, REQ-INV-005, REQ-INV-010, REQ-INV-013, REQ-INV-017, REQ-INV-022, REQ-INV-024

#### UC-INV-03 — Transfer stock between warehouses

**Primary actor.** Warehouse operator
**Trigger.** A destination warehouse needs stock held at another warehouse of the same legal entity.
**Preconditions.**
- The source balance holds the transfer quantity in `available`.
- Both warehouses belong to the document's legal entity and the operator is authorized at both.
**Main flow.**
1. The operator selects the item, the lot, the source warehouse and location, the destination warehouse and location, and the quantity.
2. The system validates location and legal-entity consistency on both sides.
3. The system posts the issue leg into `in_transit` under the transfer reference `TR-2026-000045`.
4. The destination operator confirms physical arrival against the same transfer reference.
5. The system posts the receipt leg, converts `in_transit` to `available`, and returns both movement references.
**Alternate flows.**
- 1a. The destination location belongs to another warehouse: the transfer is rejected with `INVENTORY_LOCATION_WAREHOUSE_MISMATCH` and 0 entries are written.
- 2a. The destination warehouse belongs to another legal entity: the transfer is rejected with `INVENTORY_WAREHOUSE_ENTITY_MISMATCH`.
- 4a. Arrival is not confirmed within the legal-entity transit timeout (7 days by default): the transfer appears on the overdue in-transit report with age equal to the timeout, and the report writes no ledger entry and changes no status.
**Postconditions.**
- Two legs share `TR-2026-000045`, source in-transit is 0.000000 after receipt, and destination available equals the transferred quantity.
- `StockTransferred` is in the outbox with the transfer reference and both legal-entity and warehouse identifiers.
**Requirements.** REQ-INV-002, REQ-INV-008, REQ-INV-009, REQ-INV-022, REQ-INV-023

#### UC-INV-04 — Post a stock adjustment with reason and approval

**Primary actor.** Warehouse supervisor
**Trigger.** A damage report or a physical discrepancy requires a stock correction.
**Preconditions.**
- The supervisor is authorized for the warehouse and an adjustment reason code exists for the legal entity.
- A balance row exists for the stock key.
**Main flow.**
1. The supervisor selects the stock key, the adjustment direction, and the adjustment quantity.
2. The system computes the adjustment value at the current legal-entity unit cost and compares its absolute value with 1 percent of the on-hand value of the affected stock key.
3. The supervisor records the reason code and links the evidence attachment.
4. When the absolute value delta exceeds the threshold, the system opens a Platform approval instance for `stock_adjustment`, stores the adjustment as `pending_approval` with the returned `approvalInstanceId`, and returns the document with 0 ledger entries. Otherwise the adjustment posts immediately.
5. An approver other than the creator holding `inventory.adjust.approve` posts a pending adjustment through `POST /stock-adjustments/{stockAdjustmentId}/post` with `If-Match` and `Idempotency-Key`; the call records the approval decision when the instance is pending, posts one adjustment entry, increments the version, and returns `ADJ-2026-000208` with the movement reference.
**Alternate flows.**
- 2a. A value of 140.0000 against an on-hand value of 10,000.0000 exceeds the 1 percent threshold: creation returns `pending_approval` with an approval instance identifier and writes 0 stock entries.
- 2b. A pending adjustment posted without an approved instance, or whose approval instance was rejected, is rejected with `INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED` and writes 0 entries.
- 2c. A pending adjustment posted by a caller without `inventory.adjust.approve` is rejected with `PLATFORM_PERMISSION_DENIED` and writes 0 entries.
- 4a. The approver is the creator: the approval is rejected with `WORKFLOW_SELF_APPROVAL_FORBIDDEN`.
- 5a. The correction of an earlier entry carries no original entry reference: the posting is rejected with `INVENTORY_REVERSAL_SOURCE_REQUIRED`.
- 5b. A reversal names an original entry whose stock key differs: the posting is rejected with `INVENTORY_REVERSAL_SOURCE_REQUIRED` and writes 0 entries.
- 5c. Repeating the post with the same idempotency key or on an already posted adjustment returns the existing adjustment and writes 0 new entries.
**Postconditions.**
- A below-threshold adjustment posts once with `status = posted`; an above-threshold adjustment stays `pending_approval` until posted. One ledger entry references the evidence and approval instance, the balance and valuation are updated, and `StockAdjusted` is in the outbox.
**Requirements.** REQ-INV-001, REQ-INV-002, REQ-INV-007, REQ-INV-021, REQ-INV-022

#### UC-INV-05 — Reserve stock for a demand

**Primary actor.** Order processor
**Trigger.** A confirmed sales order or a released production order requires reserved stock.
**Preconditions.**
- The demand document exists in an eligible status and the operator is authorized for the legal entity: a sales order in `confirmed`, `partially_reserved`, `reserved`, or `partially_delivered`, or a production order in `released` or `in_progress`.
- The demand document resolves through a registered `IReserveDemandSource` implementation and carries `Reservable = true`.
- The stock key exists with a balance row.
**Main flow.**
1. The system lists eligible demand documents for the legal entity with their status, owning-module document number, and reservability; the operator searches by document number and selects the demand document and its requirement lines.
2. The system computes the available quantity per stock key with the single server-side formula.
3. The system validates the legal entity, the resolved demand document, and the item, warehouse, and storage location ownership, resolves the expiry days from the legal-entity inventory settings (`GET /api/v1/inventory-settings?legalEntityId=`), then locks the balance row and records the reservation with its expiry.
4. Repeating a reservation with an existing `Idempotency-Key` returns the original reservation with HTTP 200 before identifier, status, or version checks apply.
5. The system returns the reservation references and the available quantity after the reservation.
**Alternate flows.**
- 1a. The demand reference is unknown, belongs to another legal entity, has a mismatched module or document type, or is not reservable in its current status: the request is rejected with `INVENTORY_DEMAND_INVALID` and 0 reservations are written.
- 2a. The demand needs 41.000000 against 40.000000 available: the reservation is rejected with `INVENTORY_INSUFFICIENT_AVAILABLE` and 0 reservations are written.
- 3a. A lock conflict clears on the retry: 1 reservation is written and 1 retry is recorded.
- 3b. The lock conflict persists on the retry: the request fails with `INVENTORY_CONCURRENCY_CONFLICT` and 0 reservations are written.
- 3c. No legal-entity expiry setting exists: the reservation is created with a 30-day expiry.
- 3d. The legal entity identifier is absent, or an item, warehouse, or storage location identifier is invalid: the reservation is rejected with `PLATFORM_SETTING_VALUE_INVALID` and writes 0 reservations.
- 3e. The warehouse belongs to another legal entity or the storage location belongs to another warehouse: the reservation is rejected with `INVENTORY_WAREHOUSE_ENTITY_MISMATCH` or `INVENTORY_LOCATION_WAREHOUSE_MISMATCH` and writes 0 reservations.
- 3f. Consuming an open reservation requires the issue warehouse, storage location, positive quantity, optional unit, and source document through `POST /api/v1/reservations/{reservationId}/consume` with `Idempotency-Key`; the system posts the goods issue and consumes the reservation in one transaction so on-hand, value, ledger, and reservation consumption change together, and repeats the same key returning the original movement. Callers that only release stock call `/release`.
**Postconditions.**
- The reservation exists with expiry `2027-01-07`, reserved quantity 100.000000, available 0.000000, and `ReservationCreated` is in the outbox.
- The legal-entity inventory settings endpoint returns the transit timeout and reservation expiry applied to new documents, defaulting to 7 and 30 days when no custom row exists.
**Requirements.** REQ-INV-004, REQ-INV-005, REQ-INV-015, REQ-INV-016, REQ-INV-022, REQ-INV-024, REQ-INV-025

#### UC-INV-06 — Release a reservation

**Primary actor.** Order processor
**Trigger.** A demand is cancelled, reduced, or fulfilled.
**Preconditions.**
- The reservation exists in `Active` for the demand document.
**Main flow.**
1. The operator selects the reservation and the release quantity.
2. The system validates the release quantity against the reserved quantity.
3. The system releases the quantity and recomputes the available quantity for the stock key.
4. The system publishes `ReservationReleased` and returns the release reference.
**Alternate flows.**
- 2a. The reservation already expired and the scheduled job released it with reason `expired`: the request returns the existing release reference, sets reserved 0.000000, and writes 0 new records.
- 3a. A partial release of 15.000000 from 40.000000 leaves reserved 25.000000 and available 75.000000.
- 3b. The release takes reserved quantity to 0.000000 and restores available to 100.000000.
**Postconditions.**
- The reservation is `Released`, the balance projection reflects the restored available quantity, the reservation records `releaseReason` and `releasedBy`, and `ReservationReleased` is in the outbox.
**Requirements.** REQ-INV-004, REQ-INV-005, REQ-INV-015, REQ-INV-022

#### UC-INV-07 — Receive production output from a production order

**Primary actor.** Production operator
**Trigger.** A production report records an output quantity on a released production order.
**Preconditions.**
- The production order is `Released` or `InProgress` with pinned formula, BOM, and routing revisions.
- The output lot is identified and the operator is authorized for the legal entity and warehouse.
**Main flow.**
1. The operator selects the production order and the output line.
2. The system resolves the output item, the output lot, the destination warehouse, and the storage location.
3. The operator confirms the received quantity and the reported scrap quantity.
4. The system calls `RequiresInspection`; for production output the gate answers false, so the receipt is recorded in `available`.
5. The system posts the receipt at accumulated actual WIP value, writes genealogy from the consumed input lots, and publishes `ProductionOutputRecorded`.
**Alternate flows.**
- 3a. A serial-tracked output line carries quantity 2.000000: the receipt is rejected with `INVENTORY_SERIAL_QUANTITY_INVALID`.
- 4a. An active production-output inspection plan does not hold the output automatically; an inspection may be opened on demand against the output event.
- 5a. The output lot is missing: the receipt is rejected with `INVENTORY_LOT_REQUIRED` and 0 ledger entries are written.
**Postconditions.**
- One ledger entry exists for the output lot, the unit cost is stored on the movement, and one genealogy row exists per consumed input lot.
- The legal-entity valuation and ledger net value agree after the receipt, and the daily reconciliation and query report 0 discrepancies for the affected stock key.
- `ProductionOutputRecorded` is in the outbox with the production order and output lot references.
**Requirements.** REQ-INV-002, REQ-INV-010, REQ-INV-011, REQ-INV-012, REQ-INV-018, REQ-INV-022

#### UC-INV-08 — Receive a sales return

**Primary actor.** Returns clerk
**Trigger.** An authorized sales return arrives at the warehouse.
**Preconditions.**
- The return authorization references an original delivery and the clerk is authorized for the legal entity and warehouse.
**Main flow.**
1. The clerk selects the return authorization and its lines.
2. The system resolves the original delivery, its lots, and the authorized return quantities.
3. The clerk records the received quantity and the condition of the goods.
4. The system posts the receipt through the quality gate and writes the genealogy link to the original delivery.
5. The system publishes `SalesReturnReceived` and returns `SR-2026-000117`.
**Alternate flows.**
- 3a. The returned lot carries expiry `2026-11-01` and the receipt date is `2026-12-08`: the receipt is rejected with `INVENTORY_LOT_EXPIRED` and 0 entries are written.
- 4a. `RequiresInspection` answers false: the line posts in `available` and the genealogy link is still written.
**Postconditions.**
- The received quantity is in `quality_hold` when the gate requires inspection and in `available` otherwise, one genealogy row exists per returned lot, the legal-entity valuation and ledger net value agree after the receipt, and `SalesReturnReceived` is in the outbox.
**Requirements.** REQ-INV-006, REQ-INV-010, REQ-INV-011, REQ-INV-018, REQ-INV-022

#### UC-INV-09 — Apply a quality disposition to held stock

**Primary actor.** Quality manager
**Trigger.** Quality records a disposition for inspected stock.
**Preconditions.**
- Stock exists in `quality_hold` for the referenced inspection and the actor holds the disposition permission.
**Main flow.**
1. The actor selects the held stock key, the quantity to dispose, the target status, and the Quality inspection or nonconformance reference.
2. The system verifies the reference through `IQualityReferenceReader.VerifyDisposition` for the tenant, legal entity, item, and lot, validates the permitted transition from the current stock status, and requires the quantity to be at most the source quantity.
3. The system applies the transition through `ApplyDisposition` and publishes `StockStatusChanged`.
4. The system returns the new status and the disposed quantity.
**Alternate flows.**
- 2a. The target status `available` is requested for a key in `scrap`: the call is rejected with `INVENTORY_STATUS_TRANSITION_INVALID`.
- 3a. A `quality_hold` release has no real verified Quality inspection or nonconformance reference: the call is rejected with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED` and the quantity stays 50.000000 in `quality_hold`.
- 4a. A partial disposition of 30.000000 from 50.000000 moves 30.000000 to `available` and leaves 20.000000 in `quality_hold`.
- 4b. A disposition to `scrap` debits the source balance and ledger by the issued cost computed from the legal-entity valuation, credits the scrap target with the quantity at `0.0000` value and unit cost, reduces the legal-entity valuation by the issued cost, and commits a pending `inventory.scrap` stock posting; if Accounting rejects the follow-up call, the stock effect remains and the caller receives `409 INVENTORY_ACCOUNTING_PENDING` for the sweeper to retry.
**Postconditions.**
- The target status quantities are correct, the transition carries actor, timestamp, reason, and verified disposition reference, the scrap target carries zero value and zero unit cost, the legal-entity valuation reflects scrap, the ledger net value equals the valuation and GL scrap amount, reporting treats scrap-target stock as zero value, and `StockStatusChanged` is in the outbox.
**Requirements.** REQ-INV-006, REQ-INV-019, REQ-INV-022, REQ-INV-026

#### UC-INV-10 — Record a cycle count and post its differences

**Primary actor.** Warehouse operator
**Trigger.** A cycle count document opens for a storage location.
**Preconditions.**
- The location holds at least one balance row and the operator is creating a cycle count for it; the count starts `pending_approval` or `posted`.
**Main flow.**
1. The operator opens the count sheet for `WH-01/LOC-A-03`, which lists the stock keys of the location.
2. The operator enters the counted quantity for each key without seeing the projected quantity, together with any lot or serial code for a tracked item.
3. The system validates that the item is stock-managed in the legal entity and resolves lot and serial codes to existing records.
4. The system reconciles each counted key against its ledger sum, compares the counted quantity with the projected quantity, and computes the difference and its value at the current legal-entity unit cost.
5. The system allocates the count number from `cycle_count` (`CC-2026-000019`). When any line's absolute difference value exceeds 1 percent of the on-hand value of its affected stock key, the system opens a Platform approval instance for `cycle_count`, leaves the count `pending_approval` with `approvalInstanceId`, and writes 0 stock entries. Otherwise it posts one adjustment per non-zero difference linked to the count and sets the count `posted`.
6. For a pending count, a user other than the creator holding `inventory.adjust.approve` posts through `POST /cycle-counts/{cycleCountId}/post` with `If-Match` and `Idempotency-Key`; the call records the approval decision when pending, posts one adjustment per non-zero stock key, and sets the count `posted`.
**Alternate flows.**
- 1a. The item is not stock-managed in the legal entity: creation is rejected with `INVENTORY_ITEM_NOT_STOCK_MANAGED` and no count is written.
- 2a. A lot or serial code does not resolve to an existing record: creation is rejected with `INVENTORY_LOT_NOT_FOUND` or `INVENTORY_SERIAL_NOT_FOUND` and no count is written.
- 3a. The projected quantity of a counted key differs from its ledger sum: the count is blocked with `INVENTORY_LEDGER_PROJECTION_MISMATCH` for the affected key.
- 5a. A pending count posted without an approved instance, or whose approval instance was rejected, is rejected with `INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED` and remains `pending_approval`; a caller without `inventory.adjust.approve` receives `PLATFORM_PERMISSION_DENIED`, and the creator deciding receives `WORKFLOW_SELF_APPROVAL_FORBIDDEN`.
- 6a. The count line was already posted: the resubmission returns the existing adjustment reference and writes 0 new entries; posting an already posted cycle count returns the existing document.
**Postconditions.**
- One adjustment exists per stock key with a non-zero difference, 0 adjustments exist for keys without a difference, the count status is `pending_approval`, `posted`, or `rejected`, and the reconciliation query returns 0 discrepancy rows for the counted keys.
**Requirements.** REQ-INV-007, REQ-INV-014, REQ-INV-020, REQ-INV-021, REQ-INV-022

#### UC-INV-11 — Query lot genealogy forward and backward

**Primary actor.** Quality engineer
**Trigger.** A customer complaint or a recall requires tracing a lot.
**Preconditions.**
- The engineer is authorized for the legal entity that owns the lot; `legalEntityId` may be supplied to scope the request when the lot belongs to more than one entity.
**Main flow.**
1. The engineer selects a lot or serial number, a direction, and optionally the requesting legal entity.
2. The system resolves the requesting legal entity, traverses only links in that legal entity, and stops at any link or next lot owned by another legal entity, counting each stopping link in `boundaryRows`.
3. The system returns the production orders, deliveries, consumed quantities, and timestamps of every reachable lot within the legal entity; `deliveryId` is populated only when the genealogy link's source module is Sales and source type is delivery.
4. The engineer exports the result with tenant, legal-entity scope, boundary count, and as-of time.
**Alternate flows.**
- 2a. No genealogy record exists for the lot: the query returns 0 edges and the lot node with 0 quantity instead of an error.
- 3a. A reachable link or next lot belongs to another legal entity: the traversal stops there, excludes it from nodes and edges, and counts it once in `boundaryRows`.
**Postconditions.**
- The response lists every reachable lot within the requesting legal entity with its quantity, the boundary count is reported, the query writes 0 ledger entries, and the export states the as-of time.
**Requirements.** REQ-INV-001, REQ-INV-011

#### 28.4 Functional requirements

#### REQ-INV-001 — Every posting writes a complete, immutable ledger entry set

**Requirement.** The system shall write, inside one transaction, a stock ledger entry for each affected stock key carrying legal entity, item, warehouse, storage location, lot, serial, stock status, quantity, source document reference, actor, UTC timestamp, and event ID.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A goods receipt of 12.500000 units of a lot-tracked item writes 1 ledger entry with lot `LOT-2026-0417`, status `quality_hold`, and source reference `PO-2026-000321`.
- A 3-line transfer writes 3 ledger entries that share the transfer reference `TR-2026-000045` and one event ID.
- A receipt of a serial-tracked item stores serial `SN-000418` with quantity `1.000000` on its own ledger entry.
**Source.** §6.4 rule 6; §14.4; DEC-11; IV-INV-01

#### REQ-INV-002 — Balance projection updated in the posting transaction

**Requirement.** The system shall update the balance projection row of each affected stock key inside the same transaction that writes its ledger entries, creating the row on first movement and never creating a row without ledger history.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A receipt of 10.000000 against a new stock key leaves 1 balance row with on-hand 10.000000 and the same transaction ID as its ledger entry.
- A rolled-back posting leaves 0 balance rows and 0 ledger entries for that stock key.
- A projection rebuild for a stock key with 0 movements creates 0 balance rows.
**Source.** §6.4 rule 8; DEC-14; IV-INV-06

#### REQ-INV-003 — A stock issue respects on-hand, reservations, and available quantity

**Requirement.** The system shall reject a stock issue whose quantity exceeds the on-hand quantity of its stock key or the eligible available quantity after reservations, writing no ledger entry and no balance change. An issue citing an open reservation shall validate the reservation's tenant, legal entity, stock key, and remaining quantity, consume it in the posting transaction, record the consumption and remaining quantity on the reservation, and reduce the stock balance reserved quantity by the consumed quantity; an issue without a reservation shall require `quantity - reserved >= issue quantity` and reject otherwise with `INVENTORY_INSUFFICIENT_AVAILABLE`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With on-hand 5.000000 and reserved 0.000000, an issue of 5.000001 is rejected with `INVENTORY_INSUFFICIENT_ON_HAND` and on-hand remains 5.000000.
- An issue of exactly 5.000000 succeeds and leaves on-hand 0.000000 and unit cost 0.0000.
- With on-hand 10.000000 and reserved 10.000000, an issue of 10.000000 without a reservation is rejected with `INVENTORY_INSUFFICIENT_AVAILABLE` and on-hand remains 10.000000.
- Citing the open reservation for the same issue posts the issue, consumes the reservation, and reduces on-hand and reserved to 0.000000 with the consumption record showing remaining 0.000000.
- A citation to a released, expired, mismatched, or insufficient reservation is rejected with `INVENTORY_RESERVATION_NOT_OPEN` or `INVENTORY_RESERVATION_EXCEEDS_OPEN` and nothing posts.
- No tenant, legal-entity, or warehouse setting disables the check: the settings API exposes 0 negative-stock keys.
**Source.** §6.4 rule 4; DEC-10; DEC-12; IV-INV-02

#### REQ-INV-004 — Reservation cannot exceed eligible available stock

**Requirement.** The system shall reject a stock reservation whose requested quantity exceeds the eligible available quantity of its stock key.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With on-hand 100.000000, reserved 60.000000, and no held or blocked quantity, a reservation of 41.000000 is rejected with `INVENTORY_INSUFFICIENT_AVAILABLE` and reserved stays 60.000000.
- A reservation of 40.000000 succeeds and raises reserved quantity to 100.000000, leaving available 0.000000.
- With 25.000000 in `quality_hold` and 75.000000 available, a reservation request is capped at 75.000000.
**Source.** §6.4 rule 5; DEC-12; IV-INV-03

#### REQ-INV-005 — Availability is one server-side computation

**Requirement.** The system shall compute the available quantity server-side as on-hand minus reserved minus quality-held minus blocked, excluding in-transit quantity at both source and destination, ignoring any client-supplied availability value.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- For on-hand 120.000000, reserved 30.000000, quality-held 10.000000, and blocked 5.000000, the response states available 75.000000.
- A request body carrying `available: 999.000000` is processed with the server value 75.000000 and stores no client value.
- A transfer of 20.000000 from a key with available 75.000000 leaves source available 55.000000 and destination available unchanged until the receipt leg posts.
**Source.** §6.3; DEC-12; DEC-14; IV-INV-02

#### REQ-INV-006 — Stock status transitions restricted to the permitted set

**Requirement.** The system shall reject any stock status transition that is not in the permitted set over `available`, `quality_hold`, `blocked`, `in_transit`, and `scrap`. `POST /stock-dispositions` accepts no caller-controlled source-status override; the server derives the source status from the affected stock balance and validates the transition against `StockStatusTransitions`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- `available` to `quality_hold` succeeds and records actor, timestamp, reason, and source document.
- `scrap` to `available` is rejected with `INVENTORY_STATUS_TRANSITION_INVALID` and 8.000000 stays in `scrap`.
- `blocked` to `quality_hold` is rejected with `INVENTORY_STATUS_TRANSITION_INVALID` and 4.000000 remains in `blocked`.
**Source.** §6.3; DEC-12; IV-WF-01

#### REQ-INV-007 — Posted entries are immutable and corrections reference the original

**Requirement.** The system shall keep posted ledger entries immutable and route every correction through a reversal or adjustment entry that carries the identifier of the original entry and targets the same stock key.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A reversal of a 10.000000 receipt writes 1 new entry with quantity −10.000000 and `reverses_entry_id` set to the original, while the original keeps quantity 10.000000 and its created timestamp.
- A reversal whose quantity delta does not exactly negate the original entry quantity is rejected with `INVENTORY_REVERSAL_QUANTITY_MISMATCH`, and a reversal of an entry that already carries a posted or pending reversal is rejected with `INVENTORY_REVERSAL_ALREADY_POSTED`; both write 0 entries.
- A reversal entry carries the exact negated value and unit cost of the original entry, not a recomputation at the current valuation.
- An adjustment with no original entry reference is rejected with `INVENTORY_REVERSAL_SOURCE_REQUIRED` and writes 0 entries.
- A direct update or delete against a posted entry modifies 0 rows and leaves the ledger checksum unchanged.
**Source.** §6.4 rules 1–2; DEC-28; IV-INV-01; IV-WF-05

#### REQ-INV-008 — Transfer posts two legs under one reference

**Requirement.** The system shall post a stock transfer as an issue leg that moves the quantity into `in_transit` and a receipt leg at the destination that converts `in_transit` to `available`, both carrying the same transfer reference.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A transfer of 30.000000 issues with status `in_transit` under `TR-2026-000045`, and before receipt the destination holds 0.000000.
- The receipt leg writes 1 entry against `TR-2026-000045`, sets source in-transit to 0.000000 and destination available to 30.000000.
- A second receipt leg against `TR-2026-000045` is rejected with `INVENTORY_TRANSFER_ALREADY_RECEIVED` and leaves in-transit at 0.000000.
**Source.** §6.4 rule 3; DEC-12; IV-WF-01

#### REQ-INV-009 — Overdue in-transit transfers are reported

**Requirement.** The system shall list every transfer whose receipt leg has not posted within the legal-entity transit timeout configured through `GET/PUT /api/v1/inventory-settings`, defaulting to 7 days when no setting row exists and evaluating the query against the current legal-entity timeout, on a query that writes no ledger entry and changes no status. A new transfer stores its planned arrival as issue timestamp plus that timeout.

**Priority.** MVP
**Verification.** Demonstration
**Acceptance.**
- A transfer issued 8 days earlier with no receipt appears with age 8 days and reference `TR-2026-000031`.
- A transfer issued 6 days earlier does not appear on the report.
- With the legal-entity timeout set to 3 days, a 4-day-old transfer appears and the report returns 1 row for it.
**Source.** §6.4 rule 3; DEC-12

#### REQ-INV-010 — Tracking policy enforced at posting

**Requirement.** The system shall enforce the item tracking policy at posting, requiring a lot for a lot-tracked item, a serial for a serial-tracked item, a quantity of exactly 1.000000 per serial line, and a non-expired lot for an item with the expiry flag. A receipt may name a lot or serial by code; Inventory creates the record on first use, reuses it on later receipts, and fills a missing expiry from the receipt. A non-receipt movement may only reference an existing record. Adjustments, transfers, and reservations accept a lot or serial code and resolve it to an existing record; they never create one.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A lot-tracked item posted without a lot is rejected with `INVENTORY_LOT_REQUIRED` and writes 0 ledger entries.
- A serial-tracked item posted without a serial is rejected with `INVENTORY_SERIAL_REQUIRED`.
- A serial line with quantity 2.000000 is rejected with `INVENTORY_SERIAL_QUANTITY_INVALID` and leaves on-hand unchanged.
- A lot with expiry `2026-11-30` received on `2026-12-08` is rejected with `INVENTORY_LOT_EXPIRED` and 0 rows are written.
- A receipt naming lot code `LOT-2026-001` creates the lot and posts 10.000000; a second receipt with the same code reuses that lot.
- An issue naming an unknown lot code is rejected with `INVENTORY_LOT_NOT_FOUND` and writes 0 ledger entries.
- An adjustment naming an existing lot code posts against that lot; an unknown code is rejected with `INVENTORY_LOT_NOT_FOUND` and writes 0 ledger entries.
**Source.** §6.2; §6.4 rule 7; DEC-11; IV-INV-05

#### REQ-INV-011 — Lot genealogy written at receipt

**Requirement.** The system shall write a lot genealogy record at production receipt linking each input lot to the output lot, the production order, and the consumed quantity of that input lot, and at sales-return receipt linking the returned lot to the original delivery lot and the returned quantity. Genealogy traversal is scoped to the requesting legal entity, stops at a lot owned by another entity, and counts those crossing rows in `boundaryRows`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Receiving 100.000000 of `FG-LOT-2026-0088` against `MO-2026-000512` writes 2 genealogy rows with consumed quantities 60.000000 and 40.000000.
- Receiving a sales return of 2.000000 writes 1 genealogy row linking the original delivery lot to the returned lot with quantity 2.000000.
- A production receipt into an output lot that omits genealogy consumptions for an input lot already issued to the order is rejected with `INVENTORY_GENEALOGY_CONSUMPTIONS_REQUIRED` and writes 0 entries; the set of issued input lots is read from the ledger, not trusted from the caller.
- The forward query for `LOT-2026-0417` returns 3 downstream lots and the backward query for `FG-LOT-2026-0088` returns 2 input lots.
**Source.** §15.5; §10.2; DEC-14

#### REQ-INV-012 — Receipt recomputes the moving weighted average

**Requirement.** The system shall recompute the moving weighted average unit cost on every receipt as prior inventory value plus receipt value divided by prior quantity plus receipt quantity, rounded half-up to 4 decimals, and store that unit cost on the movement.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With 100.000000 on hand at 12.0000 and a receipt of 50.000000 at 18.0000, the new unit cost is 14.0000 and the receipt entry stores 14.0000.
- With 1.000000 at 10.0000 and a receipt of 2.000000 at 10.0001, the stored unit cost is 10.0001.
- Stock balance and stock ledger views report the same legal-entity unit cost after the receipt.
- Landed cost of 500.0000 on a receipt is excluded, so the unit cost derives from the goods value alone.
**Source.** §6.5; DEC-06; DEC-09

#### REQ-INV-013 — Issue consumes valuation without recomputing it

**Requirement.** The system shall value an issue at the current unit cost of its (legal entity, item) valuation, without recomputing that unit cost, and carry zero value and zero unit cost when the item quantity reaches zero.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With 100.000000 at 14.0000, an issue of 40.000000 stores value 560.0000 and unit cost 14.0000, leaving 60.000000 at 840.0000.
- An issue that takes the item quantity to 0.000000 stores value 0.0000 and unit cost 0.0000.
- A receipt of 10.000000 at 20.0000 after a zero balance sets unit cost 20.0000 and ignores the prior 14.0000.
**Source.** §6.5; DEC-09; IV-ACC-05

#### REQ-INV-014 — Valuation and balance reconcile to the ledger

**Requirement.** The system shall provide `GET /api/v1/stock-reconciliation?legalEntityId={id}&itemId={id}` scoped to an authorized legal entity, returning `balanced`, `discrepancyCount`, ledger-derived versus stored `stock_balances` rows per stock key, and ledger-derived versus stored `stock_valuations` rows per item with quantities, values, differences, and a `matches` flag; the ledger-derived valuation excludes `in_transit` and `scrap` entries, and the query writes no ledger entry, balance, valuation, or audit row. A daily job evaluates every tenant and legal entity and logs each mismatch with `INVENTORY_LEDGER_PROJECTION_MISMATCH` without mutating stock.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- After 1,000 postings across 40 stock keys, the reconciliation query returns 0 rows with a non-zero difference.
- A deleted balance row for `WH-01/LOC-A/ITEM-0042` produces 1 discrepancy row with ledger quantity 25.000000 and balance quantity 0.000000 and raises `INVENTORY_LEDGER_PROJECTION_MISMATCH`.
- The reconciliation query returns `balanced = true` and `discrepancyCount = 0` when balances and valuations match the ledger, and writes 0 ledger rows, 0 balance rows, 0 valuation rows, and 0 audit records.
- Removing a stock valuation row leaves the valuation reconciliation row with the ledger value, valuation value 0.0000, a non-zero difference, and `matches = false`.
**Source.** §6.4 rule 8; DEC-14; IV-INV-06

#### REQ-INV-015 — Reservations expire and are released by the scheduler

**Requirement.** The system shall store per-legal-entity inventory settings through `GET /api/v1/inventory-settings?legalEntityId={id}` and `PUT /api/v1/inventory-settings`, with `transitTimeoutDays` and `reservationExpiryDays` between 1 and 365 days, defaulting to 7 and 30 days, incrementing `version` and `updatedAt` on every save, requiring `inventory.adjust.manage` at the entity for both routes, and exposing `IInventorySettingsReader` so Inventory, Sales, and Manufacturing resolve reservation expiry from the entity setting instead of global or module-local defaults. A scheduled job releases open expired reservations, persisting release reason `expired` and releasing actor `system:reservation-expiry-job` on the reservation and on its audit record and restoring the reserved balance.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A reservation created on `2026-12-08` under the 30-day default expires on `2027-01-07`; after setting the legal entity to 3-day expiry, a reservation created on `2026-12-08` expires on `2026-12-11`.
- `GET /api/v1/inventory-settings?legalEntityId=` returns `legalEntityId`, `transitTimeoutDays`, `reservationExpiryDays`, `version`, and `updatedAt`; `PUT` saves and increments `version`; a caller without `inventory.adjust.manage` at the entity receives `PLATFORM_PERMISSION_DENIED`, and a caller outside legal-entity scope on either route receives `PLATFORM_SCOPE_FORBIDDEN`.
- The job releases an open reservation that expired 1 day earlier, sets reserved to 0.000000, restores 40.000000 to available, and records `releaseReason = expired` and `releasedBy = system:reservation-expiry-job` on the reservation and on the released audit row with detail carrying the reason and actor.
- A reservation expiring on `2027-01-07` keeps reserved 40.000000 after the job run on `2026-12-08`.
- An expired reservation is excluded from active reservation queries and no longer contributes to a demand's reserved projection.
**Source.** §6.3; DEC-12; DEC-25

#### REQ-INV-016 — Concurrent allocation serialized by row lock

**Requirement.** The system shall serialize stock allocation by row lock on the balance row of the stock key, retry one conflicting attempt, and fail the retried attempt with `INVENTORY_CONCURRENCY_CONFLICT`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Two concurrent reservations of 60.000000 and 50.000000 against 100.000000 available leave exactly 1 successful reservation and 1 rejection with `INVENTORY_INSUFFICIENT_AVAILABLE`.
- A lock conflict that clears on the retry produces 1 reservation, 1 retry, and 0 conflict errors.
- A lock conflict that persists on the retry returns `INVENTORY_CONCURRENCY_CONFLICT` with 0 reservations written.
**Source.** §6.4 rule 5; DEC-29; IV-INV-04

#### REQ-INV-017 — Posting requests are idempotent by key

**Requirement.** The system shall return the original result and write nothing when a create, receipt, or release request repeats an idempotency key, checking the replay before status or version validation.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A second `POST` of `inventory:goodsReceipt:GR-2026-000123:1` returns HTTP 200 with the original 3 movement references and 0 new ledger entries.
- A corrected version keyed `inventory:goodsReceipt:GR-2026-000123:2` creates 1 new entry set.
- A repeated reservation create or release with its original key returns the original result with HTTP 200 even after the reservation reached a later status, writing 0 new records.
- A stock-affecting `POST` without the `Idempotency-Key` header returns HTTP 400 and writes 0 ledger entries.
**Source.** §14.4; DEC-15; DEC-26

#### REQ-INV-018 — Receipt consults the inspection requirement

**Requirement.** The system shall call `RequiresInspection(itemId, sourceType, legalEntityId)` during goods receipt and sales-return receipt and record the received quantity in `quality_hold` when the answer is true; production-output receipts are not automatically held because the gate answers false for production output.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With the contract answering true for `ITEM-0042` and `sourceType=goodsReceipt`, a receipt of 50.000000 stores status `quality_hold` and available stays 0.000000.
- With the contract answering false, the same receipt stores status `available` and available becomes 50.000000.
- A production-output receipt with an active production-output inspection plan still receives false from the gate and posts in `available`.
- A contract timeout fails the receipt with `INVENTORY_QUALITY_GATE_UNAVAILABLE` and writes 0 ledger entries.
**Source.** §10.2; DEC-13; IV-MFG-03

#### REQ-INV-019 — Disposition is the only release path

**Requirement.** The system shall clear `quality_hold` only through `ApplyDisposition` or the public `POST /stock-dispositions` path that shares the same stock-status applier, validating the permitted transition and requiring at least one real Quality inspection or nonconformance reference verified through `IQualityReferenceReader.VerifyDisposition` for the tenant, legal entity, item, lot, requested quantity, target status, and current status. An inspection reference must be Passed with sufficient unreleased eligible quantity (or released quantity for a reversal), a nonconformance reference must be Open with remaining quantity at least the requested disposition, the referenced item, legal entity, and lot must match, and lot-tracked stock with an absent or mismatched lot is rejected; all mismatches are rejected with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED` before any stock change. A direct quality-held release with an absent or unknown reference is rejected with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`. The public request carries no caller-controlled source-status override.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A disposition with target `available` and a verified inspection reference moves 50.000000 from `quality_hold` to `available` and publishes 1 `StockStatusChanged`.
- `POST /stock-dispositions` releasing `quality_hold` stock with an absent, unknown, cross-entity, or wrong-item/lot quality reference is rejected with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED` and 50.000000 stays in `quality_hold`.
- A pending or failed inspection reference, an exhausted or closed nonconformance reference, a disposition requesting more than the eligible or remaining quantity, or a lot-tracked disposition with an absent or mismatched lot is rejected with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED` and no stock changes.
- A direct status write against a `quality_hold` key outside the stock-status applier modifies 0 rows.
- A disposition linked to a nonconformance with a null inspection reference applies the transition and returns the movement reference.
- A request attempting to override the source status is ignored and the server derives the actual source status from the affected balance.
**Source.** §10.2; DEC-13; DEC-12

#### REQ-INV-020 — Cycle count posts one adjustment per stock key

**Requirement.** The system shall allocate a cycle count number from the `cycle_count` document series with prefix `CC`, validate that the item is stock-managed in the legal entity, resolve lot and serial codes to existing records, compare each counted quantity with the projected quantity of its stock key, store the document status as `pending_approval`, `posted`, or `rejected` together with its approval instance identifier, and post at most one adjustment per stock key per count document linked to the count document. A count whose line value delta does not exceed 1 percent of the on-hand value posts on creation; a count exceeding that threshold opens a Platform approval instance for `cycle_count`, stays `pending_approval`, and posts once through `POST /cycle-counts/{cycleCountId}/post` after approval by a different user holding `inventory.adjust.approve`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A counted quantity of 48.000000 against a projected 50.000000 with a small value delta posts 1 adjustment of −2.000000 with count reference `CC-2026-000019` and status `posted`.
- A count whose absolute difference value exceeds 1 percent of the on-hand value of an affected key returns `pending_approval` with an `approvalInstanceId` and posts 0 adjustments; posting through `/post` after another user with `inventory.adjust.approve` approves creates one adjustment per non-zero key and sets status `posted`.
- A second submission for the same stock key on `CC-2026-000019` returns the existing adjustment and writes 0 new entries.
- A counted quantity equal to the projected 50.000000 posts 0 adjustments and sets status `posted`.
- Creating a count in legal entity L1 allocates `CC-2026-000001`; a non-stock-managed item is rejected with `INVENTORY_ITEM_NOT_STOCK_MANAGED`.
**Source.** §6.4 rule 2; DEC-14; IV-INV-06

#### REQ-INV-021 — Adjustment above the threshold requires approval

**Requirement.** The system shall compare the absolute value delta of a stock adjustment with 1 percent of the on-hand value of the affected stock key, open a Platform approval instance for `stock_adjustment` and leave the adjustment `pending_approval` when that threshold is exceeded, and otherwise post immediately. A pending adjustment posts only through `POST /stock-adjustments/{stockAdjustmentId}/post` with `If-Match` and `Idempotency-Key`, requires the `inventory.adjust.approve` permission, records the approval decision on the Platform instance when it is still pending, requires a deciding user different from the creator, and posts once with no duplicate stock or accounting effect. The adjustment view exposes `version` for `If-Match`, and the Inventory operations UI shows `status` (`pending_approval`, `posted`, or `rejected`) in the adjustments status column, displays adjustment status separately from stock status, and renders Post for pending adjustments and pending cycle counts only to holders of `inventory.adjust.approve`. The global `Inventory:AdjustmentApprovalThreshold` setting is not used.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An adjustment of 140.0000 on an on-hand value of 10,000.0000 returns `pending_approval` with an `approvalInstanceId` and posts 0 entries; a below-threshold adjustment of 90.0000 posts immediately with 0 approvals.
- Posting the pending adjustment by the creator is rejected with `WORKFLOW_SELF_APPROVAL_FORBIDDEN`; posting by an approver without `inventory.adjust.approve` is rejected with `PLATFORM_PERMISSION_DENIED`; posting by another user holding `inventory.adjust.approve` posts once, increments the version, and writes one ledger and GL effect.
- Repeating the post with the same idempotency key or posting an already posted adjustment returns the existing adjustment and writes 0 new entries.
- The adjustment response includes `version`; a stale `If-Match` is rejected with `PLATFORM_CONCURRENCY_CONFLICT`, and the UI hides Post from users without `inventory.adjust.approve` while showing pending, posted, and rejected outcomes.
- A pending adjustment posted with a missing or rejected approval instance is rejected with `INVENTORY_ADJUSTMENT_APPROVAL_REQUIRED`.
**Source.** §6.4 rule 2; DEC-17; IV-WF-03

#### REQ-INV-022 — Event written in the posting transaction

**Requirement.** The system shall write each posting's integration event to the outbox inside the posting transaction, carrying event ID, legal entity, source document reference, and occurred-at in UTC.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A goods receipt writes 1 `GoodsReceiptPosted` outbox row with the same transaction ID as its ledger entries.
- A rolled-back posting leaves 0 outbox rows and 0 ledger entries.
- Replaying the event by its event ID yields the same consumer payload and creates 0 additional ledger entries.
**Source.** §14.3; DEC-30; DEC-14

#### REQ-INV-023 — Warehouse and location consistency validated at posting

**Requirement.** The system shall reject a posting whose storage location belongs to a different warehouse than the named warehouse with `INVENTORY_LOCATION_WAREHOUSE_MISMATCH`, and a posting whose warehouse belongs to a different legal entity than the document with `INVENTORY_WAREHOUSE_ENTITY_MISMATCH`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A posting to `WH-01` with location `LOC-B-07` owned by `WH-02` is rejected with `INVENTORY_LOCATION_WAREHOUSE_MISMATCH` and writes 0 entries.
- A posting of warehouse `WH-03` of `LE-02` on a document of `LE-01` is rejected with `INVENTORY_WAREHOUSE_ENTITY_MISMATCH`.
- A posting without a location is recorded against the warehouse default `LOC-DEFAULT` and stores that location identifier.
**Source.** §4.2; §6.2; DEC-11; IV-ORG-02

#### REQ-INV-024 — Availability query returns the full stock-key breakdown

**Requirement.** The system shall return availability per stock key with on-hand, reserved, quality-held, blocked, in-transit, and available quantities, and reject an aggregate request that omits the key dimensions.

**Priority.** MVP
**Verification.** Demonstration
**Acceptance.**
- A query for `ITEM-0042` at `WH-01` returns 1 row per stock key with on-hand 120.000000, reserved 30.000000, quality-held 10.000000, blocked 5.000000, in-transit 20.000000, and available 75.000000.
- A request omitting the legal entity and the storage location is rejected with `INVENTORY_STOCK_KEY_INCOMPLETE` and returns 0 rows.
- A query for an item held in 4 lots returns 4 rows, each with its lot identifier, lot code, and all 6 quantity columns.
- A balance row and a ledger entry for a lot- or serial-tracked stock key carry the lot or serial identifier and its code when the tracking record exists.
**Source.** §6.3; DEC-11; DEC-14

#### REQ-INV-025 — Reservation demand validation and active demand rows

**Requirement.** The system shall resolve a reservation creation demand reference only through registered `IReserveDemandSource` implementations, reject unknown, cross-entity, mismatched, or non-reservable demand documents with `INVENTORY_DEMAND_INVALID`, mark a demand document `Reservable` only for eligible sales orders and released or in-progress production orders, and expose `GetActiveByDemand` returning active reservation rows with reserved, released, consumed, and remaining quantities plus item, warehouse, location, lot, unit, demand, status, and expiry.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A reservation against a draft sales order or an unknown document reference is rejected with `INVENTORY_DEMAND_INVALID` and writes 0 reservations.
- A reservation against a confirmed or partially delivered sales order or a released production order succeeds and is listed by `GetActiveByDemand` with remaining quantity, warehouse, location, item, unit, demand reference, status `active`, and expiry.
- After consumption or expiry release, the row is no longer returned by `GetActiveByDemand` when no remaining quantity or active state remains.
- A demand document in another legal entity is rejected with `INVENTORY_DEMAND_INVALID`.
**Source.** §6.3; §6.4; DEC-12; IV-INV-03

#### REQ-INV-026 — Scrap posts accounting after the stock commit

**Requirement.** The system shall compute the issued cost from the legal-entity valuation on a scrap disposition, debit the source balance and ledger by that cost, credit the scrap target with the quantity at `0.0000` value and unit cost, reduce the legal-entity valuation by that cost, write the stock ledger entries and a stock posting with `AccountingEventType = inventory.scrap`, `AccountingStatus = pending`, and a stable idempotency key, commit the stock effect, and only then call Accounting in a follow-up transaction with the issued cost. The ledger net value equals the reduced valuation and the GL scrap amount, and balance and reporting reads treat scrap-target stock as zero value and zero unit cost. When Accounting rejects or is unavailable, the caller receives `409 INVENTORY_ACCOUNTING_PENDING`; the stock effect remains committed and `AccountingRetryService` retries the pending posting with the same key.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Scrapping 10.000000 of an item valued at 12.0000 debits the source balance and ledger by 120.0000, credits the scrap target with 10.000000 at value 0.0000 and unit cost 0.0000, reduces the legal-entity valuation by 120.0000, writes the scrap ledger entries and stock posting with event type `inventory.scrap` and status `pending`, and posts the Accounting request only after the stock transaction commits.
- The ledger net value equals the legal-entity valuation and GL scrap amount after scrap, the stock-balances query reports the scrap target at value 0.0000 and unit cost 0.0000, and the reconciliation query reports 0 discrepancies for the affected keys.
- With Accounting unavailable, the scrap call returns `409 INVENTORY_ACCOUNTING_PENDING` and the stock valuation and ledger remain committed.
- A retry by `AccountingRetryService` posts the same idempotency key once; repeating the sweep or the request creates no second journal entry and no second stock movement.
**Source.** §11.4; DEC-15; DEC-30

#### REQ-INV-027 — Lot context contract is tenant and legal-entity scoped

**Requirement.** The system shall expose `ILotContextReader.GetLotContext(lotId, legalEntityId)` returning the lot's item, legal entity, warehouse, storage location, stock status, on-hand quantity, and unit of measure from the current tenant and requested legal entity, and return no context when the lot does not exist in that tenant or has no balance in that legal entity.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A lot with on-hand 25.000000 in legal entity L1 returns its item, warehouse, location, stock status, on-hand 25.000000, and base unit for L1.
- Requesting the same lot for legal entity L2 returns no context and exposes no L1 balance.
- Requesting a lot from another tenant returns no context.
**Source.** §28.1; DEC-02; DEC-11

#### 28.5 Module invariants

- The stock ledger is append-only: no operation updates or deletes a posted entry, and a correction exists only as a new entry that references the original.
- No ledger entry exists without a source document reference and an actor.
- No stored quantity is negative for any stock key at any point in time.
- A projection never outlives the ledger that corroborates it: a balance or valuation row without matching ledger history is a defect, not a valid state.
- Stock status never encodes a reservation; a reservation is a separate fact with its own lifecycle and expiry.
- A lot does not appear in two warehouses inside one ledger entry set.
- Quantities are stored with 6 decimals, monetary values with 4 decimals, and unit costs with 4 decimals.

#### 28.6 Published integration events

| Event or contract | Direction | Counterpart | Payload essential fields |
|---|---|---|---|
| `GoodsReceiptPosted` | Outbound | Procurement, Accounting, Reporting | receiptId, legalEntityId, itemId, warehouseId, locationId, lotId, serialIds, quantity, unitCost, stockStatus, sourceRef, eventId, occurredAt |
| `GoodsIssuePosted` | Outbound | Sales, Manufacturing, Accounting, Reporting | issueId, legalEntityId, itemId, quantity, unitCost, value, sourceRef, eventId, occurredAt |
| `StockTransferred` | Outbound | Accounting, Reporting | transferRef, legalEntityId, itemId, lotId, fromWarehouseId, toWarehouseId, quantity, legType, eventId, occurredAt |
| `StockAdjusted` | Outbound | Accounting, Reporting | adjustmentId, legalEntityId, itemId, warehouseId, quantityDelta, valueDelta, reasonCode, approvalInstanceId, eventId, occurredAt |
| `ReservationCreated` | Outbound | Sales, Manufacturing | reservationId, legalEntityId, itemId, warehouseId, quantity, demandRef, expiresAt, eventId, occurredAt |
| `ReservationReleased` | Outbound | Sales, Manufacturing | reservationId, legalEntityId, itemId, quantity, releaseReason, eventId, occurredAt |
| `ProductionOutputRecorded` | Outbound | Manufacturing, Quality, Accounting, Reporting | productionOrderId, legalEntityId, outputItemId, outputLotId, quantity, unitCost, stockStatus, eventId, occurredAt |
| `SalesReturnReceived` | Outbound | Sales, Quality, Accounting | returnId, originalDeliveryId, legalEntityId, itemId, lotId, quantity, stockStatus, eventId, occurredAt |
| `StockStatusChanged` | Outbound | Quality, Sales, Manufacturing, Reporting | stockKey, priorStatus, newStatus, quantity, reason, dispositionRef, accountingStatus, actor, eventId, occurredAt |
| `InventoryValuationChanged` | Outbound | Accounting, Reporting | legalEntityId, itemId, quantity, value, unitCost, sourceRef, eventId, occurredAt |

#### 28.7 Consumed contracts and events

| Contract | Counterpart | Purpose |
|---|---|---|
| `RequiresInspection(itemId, sourceType, legalEntityId)` | Quality Management | Decide whether a goods-receipt or sales-return receipt is recorded in `quality_hold`; returns false for production output and inactive plans. |
| `ApplyDisposition` | Quality Management | Apply an accepted disposition as a permitted stock-status transition with a verified Quality inspection or nonconformance reference. |
| `IQualityReferenceReader.VerifyDisposition` | Quality Management | Verify that an inspection or nonconformance reference belongs to the tenant, legal entity, item, and lot before quality-held stock is released. |
| `GetLotContext(lotId, legalEntityId)` | Sales, Quality, Manufacturing | Return the lot's item, legal entity, warehouse, storage location, stock status, on-hand quantity, and unit of measure within the tenant and legal entity. |
| `GetItemTrackingPolicy(itemId)` | Master Data | Resolve lot, serial, and expiry enforcement at posting. |
| Authorization and scope check `<resource>.<action>` | Platform | Authorize the actor for the legal entity, warehouse, and action. |
| `IInventorySettingsReader` and `/api/v1/inventory-settings` | Inventory (published to Sales and Manufacturing) | Resolve reservation expiry (default 30 days) and transit timeout (default 7 days) from the legal-entity inventory settings row; stock adjustment and cycle count approval uses the fixed 1 percent of on-hand value threshold. |

The module consumes the following events as posting context; none of them creates a stock effect on its own.

| Event or contract | Direction | Counterpart | Payload essential fields |
|---|---|---|---|
| `PurchaseOrderApproved` | Inbound | Procurement | purchaseOrderId, legalEntityId, supplierId, lines, expectedQuantity, approvedAt |
| `ProductionOrderReleased` | Inbound | Manufacturing | productionOrderId, legalEntityId, itemId, plannedQuantity, pinnedRevisionIds, releasedAt |
| `ProductionReportRecorded` | Inbound | Manufacturing | productionOrderId, operationId, completedQuantity, scrapQuantity, outputLotId, reportedAt |
| `SalesReturnAuthorized` | Inbound | Sales | returnAuthorizationId, originalDeliveryId, customerId, lines, authorizedQuantity |
## 29. Procurement

Procurement owns the commercial commitment chain toward suppliers: purchase requisitions, RFQs and supplier quotations, purchase orders, goods receipt requests, three-way match orchestration, purchase returns, and purchase order closure. It stores ordered, received, invoiced, cancelled, waived, and remaining quantities as separate facts. It never writes a stock quantity, a stock ledger entry, a valuation amount, or a journal entry. Physical stock effects travel to Inventory as requests and supplier liabilities belong to Accounting (§7.2). Procurement collection queries (purchase requisitions, RFQs, purchase orders, goods receipts, purchase returns) and supplier delivery performance return only legal entities the caller can read at `procurement.read`; supplying `legalEntityId` requires read scope at that entity and otherwise answers `403 PLATFORM_SCOPE_FORBIDDEN`. Delivery performance applies the same rule to the legal entities of its underlying purchase orders.

#### 29.1 Purpose and scope

This clause defines the behaviour of the Procurement module for the MVP stages and the two later-release sourcing features of §21. It covers the purchase order lifecycle of §7.3, the three-way match rules of §7.4, the quantity projection that Procurement maintains from Inventory events, and the contracts Procurement consumes from Inventory, Manufacturing, and Accounting. Stock ownership, valuation, supplier payment execution, and financial statements stay outside this clause and are cited where they apply (§6, §11, §12).

#### 29.2 Actors

| Actor | Description |
| --- | --- |
| Requester | Human user in a department who raises a material or service need for a legal entity. |
| Buyer | Human user who creates requisitions, runs RFQs, selects quotations, issues purchase orders, and records purchase returns. |
| Procurement manager | Human user who approves requisitions and purchase orders, waives outstanding quantity, and clears match exceptions when the override permission is assigned. |
| Accounts payable clerk | Human user in Accounting who records supplier invoices and requests match exception clearing. |
| Warehouse operator | Human user who raises goods receipt requests and executes the physical return of goods. |
| Supplier | External organization that submits quotations and delivers goods against a purchase order; it is not a system user. |
| Inventory module | System actor that posts goods receipts and issues, publishes `GoodsReceiptPosted`, and owns all stock quantities (§6.4). |
| Manufacturing module | System actor that calls `IPurchaseRequisitionSuggester` from a planning run and publishes `PurchaseRequisitionSuggested` (DEC-19). |
| Accounting module | System actor that records supplier invoices and reads the match result through `GetMatchResult` (§7.4). |
| Approval workflow | System actor that holds the single-step approval instance of DEC-17 and records approver, decision, and reason. |

#### 29.3 Use cases

#### UC-PRC-01 — Create a purchase requisition

**Primary actor.** Buyer
**Trigger.** A department states a material need.
**Preconditions.**
- The buyer holds `procurement.requisition.manage` for the legal entity.
- Each added item is active and holds company settings for the legal entity.
**Main flow.**
1. The buyer selects the legal entity, the requesting department, and the required date.
2. The buyer adds item lines with quantity, unit of measure, and the pegged demand reference.
3. The system resolves the item company settings and an estimated price for each line.
4. The buyer submits the requisition for approval.
5. The system opens a `purchase_requisition` approval instance through `IApprovalWorkflow.OpenRequired` and stores its instance id and persistent numeric instance number.
6. The system stores the requisition in status `Submitted` and returns the requisition number.
**Alternate flows.**
- 2a. The requisition originates from an `IPurchaseRequisitionSuggester` planning suggestion: Procurement creates it in `Draft` with the suggested lines, the pegged demand reference, and 0 approval requests.
- 3a. An item holds no company settings for the legal entity: the line save is rejected with `PROCUREMENT_ITEM_SETTINGS_MISSING`.
- 3b. An item resolves neither a supplier price nor an item default price: the line save is rejected with `PROCUREMENT_PRICE_NOT_FOUND`.
**Postconditions.**
- One requisition exists in `Submitted` with 1 or more lines and an audit record naming the submitter and the line count.
**Requirements.** REQ-PRC-014, REQ-PRC-015

#### UC-PRC-02 — Approve a purchase requisition

**Primary actor.** Procurement manager
**Trigger.** A requisition in `Submitted` waits for the single approval step.
**Preconditions.**
- The requisition status is `Submitted`.
- The approver holds `procurement.requisition.approve` for the requisition legal entity and is not the creator.
**Main flow.**
1. The approver opens the submitted requisition and the line detail.
2. The system shows the requester, the line quantities, the estimated amount, and the pegged demand reference.
3. The approver approves the requisition.
4. The system records the decision on the open approval instance through `IApprovalWorkflow`, keeps its instance id and number on the requisition, and sets the status to `Approved`.
5. The system publishes `PurchaseRequisitionApproved`.
**Alternate flows.**
- 3a. The approver rejects with a reason: the system records the rejection on the open approval instance and the requisition returns to `Draft` with the reason stored and 0 approval instances stay open.
- 3b. A requisition created in `Draft`, including a planning suggestion, is submitted explicitly with `If-Match`; submission opens a new `purchase_requisition` approval instance with its instance id and number, a draft cannot be approved before submission, and resubmission moves it to `Submitted`.
- 1a. The approver attempts to approve or reject a requisition requested by the same user: the action is rejected with `WORKFLOW_SELF_APPROVAL_FORBIDDEN`.
- 1b. The caller lacks `procurement.requisition.approve` at the requisition legal entity: the action is rejected with `PLATFORM_PERMISSION_DENIED` or `PLATFORM_SCOPE_FORBIDDEN`.
**Postconditions.**
- The requisition status is `Approved` or `Draft` and the approval instance id, instance number, approver, decision, and UTC timestamp are stored.
**Requirements.** REQ-PRC-015, REQ-PRC-016, REQ-PRC-019

#### UC-PRC-03 — Run an RFQ and compare supplier quotations

**Primary actor.** Buyer
**Trigger.** An approved requisition line needs sourcing from 2 or more suppliers.
**Preconditions.**
- The requisition status is `Approved` and holds at least one line.
- The invited suppliers are active for the legal entity.
**Main flow.**
1. The buyer selects the approved requisition lines and at least one invited supplier.
2. The buyer sets the response deadline and issues the RFQ.
3. The system records each quotation with unit price, currency code, unit of measure, delivery date, and payment terms.
4. The system ranks the quotations at line level on landed unit price, delivery date, and payment terms.
5. The buyer selects the winning quotation per line as the source of a purchase order.
**Alternate flows.**
- 2a. The buyer issues an RFQ with 0 invited suppliers: the issue is rejected with `PROCUREMENT_RFQ_SUPPLIER_REQUIRED`.
- 3a. A quotation arrives after the stated deadline: it is rejected with `PROCUREMENT_RFQ_CLOSED` and stored in status `Rejected`.
- 4a. A quotation carries a currency other than the legal entity base currency: it is displayed with its own currency code, excluded from the ranking, and flagged `ACCOUNTING_CURRENCY_UNSUPPORTED`.
**Postconditions.**
- The RFQ is `Closed` at the deadline and the ranked comparison is stored with the selected quotation reference per line.
**Requirements.** REQ-PRC-012, REQ-PRC-013

#### UC-PRC-04 — Issue a purchase order to a supplier

**Primary actor.** Buyer
**Trigger.** An approved requisition or an approved quotation awaits a purchase order.
**Preconditions.**
- An approved requisition or an approved quotation exists for the same legal entity and supplier.
- The buyer holds `procurement.order.manage` and the supplier is active.
**Main flow.**
1. The buyer creates the purchase order in `Draft` from the approved requisition or the selected quotation.
2. The system resolves the item company settings, the purchasing unit of measure (`PurchasingUomCode` or the item base UOM), the unit price, and the tax code of each line. It converts the requested quantity into the purchasing unit of measure; unless the request supplies an explicit `unitPrice`, the unit price comes from `IPriceResolver.ResolvePurchase` and is converted consistently so quantity x unit price preserves the line total while storing source `supplier` or `item_default` and reference id, while an explicit price is converted consistently and stores source `manual`. When a line omits `taxCode`, the system resolves the settings purchasing tax code or default tax code; a supplied or resolved tax code must be active for the legal entity and otherwise rejects with `ACCOUNTING_TAX_CODE_NOT_FOUND`.
3. The system allocates the document number from the PO series of the legal entity (DEC-16).
4. The buyer confirms the supplier, payment terms, promised date, and currency.
5. The buyer submits the draft with `If-Match`: the system evaluates the configured threshold through `IApprovalWorkflow` and stores either `Approved` or `PendingApproval` with approval instance 1.
6. The approver approves a `PendingApproval` order through the approval action, storing the approver, decision, instance reference, and status `Approved`.
7. The buyer issues the `Approved` order with `If-Match`, moving it to `Issued`; the system publishes `PurchaseOrderIssued` and returns the purchase order number.
**Alternate flows.**
- 2a. An item holds no company settings for the legal entity: the save is rejected with `PROCUREMENT_ITEM_SETTINGS_MISSING` and no line is stored.
- 2b. A line resolves no price: the save is rejected with `PROCUREMENT_PRICE_NOT_FOUND` and no line is stored.
- 2c. The converted purchasing quantity rounds to zero or the resolved tax code is missing or inactive for the legal entity: the save is rejected with `PROCUREMENT_QUANTITY_INVALID` or `ACCOUNTING_TAX_CODE_NOT_FOUND` and no line is stored.
- 5a. Submitting an order below the threshold stores `Approved` without an approval instance; resubmitting after a rejection clears the reason and opens instance N+1.
- 6a. The purchase order creator attempts to approve it, even when another user submitted it: the approval step is rejected with `WORKFLOW_SELF_APPROVAL_FORBIDDEN` before the workflow is called.
- 6b. An approver rejects a `Submitted` or `PendingApproval` purchase order with a reason: the order returns to `Draft`, stores the reason on the order, and clears the current approval instance reference; resubmitting clears the reason and starts a new approval instance.
- 7a. Issuing is rejected unless the order is `Approved`, with `PROCUREMENT_PO_TRANSITION_INVALID`.
**Postconditions.**
- The purchase order exists in `Issued` with 1 or more lines, ordered quantities, the price source and reference per line, the approval instance reference and number, and a gapless document number.
**Requirements.** REQ-PRC-001, REQ-PRC-003, REQ-PRC-014, REQ-PRC-016

#### UC-PRC-05 — Amend an approved purchase order

**Primary actor.** Buyer
**Trigger.** A unit price, a line quantity, or a delivery date changes before full receipt.
**Preconditions.**
- The purchase order status is `Approved`, `Issued`, or `PartiallyReceived`.
- The buyer holds `procurement.po.amend`.
**Main flow.**
1. The buyer opens the purchase order and edits a line quantity, a unit price, or the promised date.
2. The system creates a new purchase order version and compares each line with the previous version; an amended unit price stores source `manual` with no price reference.
3. When the unit price or the quantity of any line increased, the system evaluates the configured threshold through `IApprovalWorkflow`; if approval is required it opens a new approval instance, stores the next instance number, and sets the order to `PendingApproval`; otherwise it retains the current status.
4. When approval is required, the approver approves the new version and the system sets it to `Approved` so the buyer can issue it again.
5. The system publishes `PurchaseOrderAmended`.
**Alternate flows.**
- 3a. Only decreases and promised-date changes exist: the system stores the new version in the current status and raises 0 approval requests.
- 1a. The purchase order status is `FullyReceived`, `Closed`, or otherwise not amendable: the amendment is rejected with `PROCUREMENT_PO_TRANSITION_INVALID`.
**Postconditions.**
- The new version is active, the previous version is read-only, and remaining quantity equals ordered minus received minus cancelled minus waived on every line.
**Requirements.** REQ-PRC-001, REQ-PRC-002, REQ-PRC-003

#### UC-PRC-06 — Request a goods receipt against a purchase order

**Primary actor.** Warehouse operator
**Trigger.** Goods arrive at the warehouse against an issued purchase order.
**Preconditions.**
- The purchase order line holds a remaining quantity greater than 0 and its status is `Issued` or `PartiallyReceived`.
- The operator is authorized for the receiving warehouse.
**Main flow.**
1. The operator selects the purchase order and the expected lines.
2. The system shows ordered, received, cancelled, waived, and remaining quantities for each line.
3. The operator enters the requested quantity and the warehouse; the storage location may be omitted to use the warehouse default.
4. The system validates the accepted quantity (requested quantity minus rejected quantity) against the remaining quantity with a tolerance of 0, including accepted quantities of open receipts.
5. The system stores the goods receipt in status `Open` before sending `PostGoodsReceipt` to Inventory with the stable receipt posting key and accepted and rejected line quantities.
6. On Inventory success the system sets the receipt to `Posted`, records the posting reference and posting date, and raises the purchase order received quantity by the accepted quantity; on failure the receipt stays `Open` for `POST /goods-receipts/{goodsReceiptId}/post`.
7. The system classifies the receipt as on-time, early, or late against the promised date of the line using the accepted quantity and receipt posting date.
**Alternate flows.**
- 3a. The operator omits a storage location: Inventory records the line against the warehouse default storage location.
- 4a. The accepted quantity exceeds the remaining quantity: the request is rejected with `PROCUREMENT_OVER_RECEIPT` and nothing is stored.
- 6a. The event reports accepted 90.000000 and rejected 10.000000 of a requested 100.000000: the received quantity rises by 90.000000, the receipt becomes `Posted`, and the rejected quantity is stored on the receipt line.
- 6b. Inventory rejects the stock posting: the receipt remains `Open` and a later `POST /goods-receipts/{goodsReceiptId}/post` replays the same posting key without double-posting or double-adding the received quantity.
**Postconditions.**
- Received quantity equals the sum of accepted quantities of the consumed events and the delivery performance counters for the supplier and the line are updated.
**Requirements.** REQ-PRC-004, REQ-PRC-005, REQ-PRC-017

#### UC-PRC-07 — Handle a three-way match exception on a supplier invoice

**Primary actor.** Accounts payable clerk
**Trigger.** A supplier invoice line differs from the purchase order and the accepted receipt beyond tolerance.
**Preconditions.**
- The purchase order line holds an accepted receipt quantity greater than 0.
- The supplier invoice is recorded in Accounting and not posted.
**Main flow.**
1. The clerk opens the match result of the supplier invoice.
2. The system shows per line the match result, the quantity variance, the price variance, and the amount variance, with the derived invoice status `matched`, `passed`, or `exception`.
3. The user holding `procurement.match.override` at the invoice legal entity selects the lines in status `exception` and calls `POST /api/v1/supplier-invoices/{supplierInvoiceId}/match-result/clear` with line ids and a per-line reason.
4. The system validates a non-empty reason for every line, stores the trimmed reason, the actor user id, and the UTC timestamp, and sets each cleared line to `passed`.
5. The system derives the match status again: `matched` when all lines are exact within tolerance, `passed` when a within-tolerance non-zero variance remains without an open exception, otherwise `exception`.
6. The invoice is returned to Accounting for posting; posting evaluates the persisted match and rejects any open exception.
**Alternate flows.**
- 2a. The variance sits inside the legal-entity tolerance: the line returns `passed` and the variance value is stored.
- 3a. The user holds no `procurement.match.override` permission at the invoice legal entity: the clearing is rejected with `PROCUREMENT_MATCH_OVERRIDE_FORBIDDEN` or `PLATFORM_SCOPE_FORBIDDEN`.
- 4a. The reason is empty: the clearing is rejected with `PROCUREMENT_MATCH_OVERRIDE_REASON_REQUIRED`.
- 6a. One line stays in `exception`: the invoice posting is rejected with `PROCUREMENT_MATCH_EXCEPTION_OPEN`; posting accepts no override reason.
**Postconditions.**
- No line stays in `exception` and each cleared line holds one reason, one actor, and one UTC timestamp.
**Requirements.** REQ-PRC-009, REQ-PRC-010, REQ-PRC-011, REQ-PRC-018

#### UC-PRC-08 — Return goods to a supplier

**Primary actor.** Buyer
**Trigger.** Received material fails inspection or a supplier recall arrives.
**Preconditions.**
- The purchase order line holds a received quantity greater than the quantity already returned.
- The buyer holds `procurement.return.create` and the goods sit in a storage location of the legal entity.
**Main flow.**
1. The buyer selects the purchase order line and the return quantity.
2. The system validates the quantity converted to the purchase order line unit of measure against received quantity minus returned quantity.
3. The buyer records the return reason, the source warehouse and storage location, and the lot or serial when the item is tracked.
4. The system creates the purchase return document in `Draft`, then sends `PostPurchaseReturnIssue` to Inventory; the stock issue posts valuation only with accounting marked `not_required` and writes no journal entry. The successful posting reference is stored on the Draft before the Accounting step.
5. The system stores the Inventory movement reference on the return document and publishes `PurchaseReturnPosted`.
6. Accounting posts one journal entry through `IPurchaseReturnCrediting.CreditReturn` inside one transaction: it credits Inventory once, debits AP with partner dimensions when a posted supplier invoice exists or GR/IR otherwise, reverses input tax to the tax code's routed account and writes negative input-tax transactions, and stores the journal reference; without a posted invoice it still persists the journal and tax reversal without changing AP.

**Alternate flows.**
- 2a. The return quantity exceeds received quantity minus returned quantity: the save is rejected with `PROCUREMENT_RETURN_EXCEEDS_RECEIVED`.
- 5a. Inventory rejects the issue: the request is rejected with the Inventory error code and the return document stays `Draft` without a posting reference; completing it again through `POST /purchase-returns/{id}/complete` resumes the issue and credit steps with the stable return keys, and a failure after a successful issue resumes at the Accounting credit only.
- 6a. No posted invoice exists: the return persists one GR/IR and input-tax reversal journal, a replay returns the original journal number, and no supplier balance changes.
- 6b. A stock issue previously posted its own inventory credit: that duplicate credit and the COGS classification are removed; inventory is credited once in the return journal entry and the stock issue writes no GL.
**Postconditions.**
- One return document exists in `Completed` with the Inventory movement references and the supplier credit journal reference, Accounting holds one journal and its negative tax transactions, and Procurement stores no stock quantity for it.
**Requirements.** REQ-PRC-008, REQ-ACC-027

#### UC-PRC-09 — Close a purchase order with waived outstanding quantity

**Primary actor.** Procurement manager
**Trigger.** The supplier confirms that the remaining quantity is not delivered.
**Preconditions.**
- The purchase order status is `PartiallyReceived` or `FullyReceived`.
- The manager holds `procurement.po.waive`.
**Main flow.**
1. The manager opens the purchase order and the remaining quantity of each line.
2. The system shows ordered, received, invoiced, cancelled, waived, and remaining quantities.
3. The manager waives the remaining quantity of the affected lines with a reason.
4. The system validates that received plus cancelled plus waived equals ordered on every line.
5. The system sets the status to `Closed` and publishes `PurchaseOrderClosed`.
**Alternate flows.**
- 3a. The user holds no `procurement.po.waive` permission: the waive is rejected with `PROCUREMENT_WAIVE_REQUIRED`.
- 4a. One line keeps a remaining quantity greater than 0: the closure is rejected with `PROCUREMENT_PO_NOT_CLOSABLE` and the status stays `PartiallyReceived`.
**Postconditions.**
- The purchase order is `Closed`, no line keeps a remaining quantity greater than 0, and each waive record stores the actor, the reason, and the UTC timestamp.
**Requirements.** REQ-PRC-006, REQ-PRC-007

#### 29.4 Functional requirements

#### REQ-PRC-001 — Purchase order transitions stay inside the §7.3 lifecycle

**Requirement.** The system shall reject any purchase order status transition outside the permitted set of §7.3 and keep the stored status unchanged on rejection.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A purchase order in `FullyReceived` with 0 remaining quantity rejects a transition to `Issued` with `PROCUREMENT_PO_TRANSITION_INVALID` and keeps the stored status `FullyReceived`.
- A purchase order in `Approved` transitions to `Issued` and stores the status `Issued` with the issue timestamp in UTC.
- A purchase order in `PendingApproval` or `Draft` cannot be issued and returns `PROCUREMENT_PO_TRANSITION_INVALID`.
**Source.** §7.3; IV-WF-01

#### REQ-PRC-002 — An amendment creates a version and increases reopen approval

**Requirement.** The system shall require `procurement.po.amend` for an amendment, create a new purchase order version on every amendment, and require re-approval of that version when the unit price or the quantity of any line increases and the configured threshold requires approval.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An amendment raising a line quantity from 10.000000 to 12.000000 when the legal-entity threshold is met stores version 2 in status `PendingApproval` with a new open approval instance and its instance number.
- An amendment lowering a unit price from 12.5000 to 12.0000 keeps the current status, stores version 3, and raises 0 approval instances.
- An amendment without `procurement.po.amend` is rejected with `PLATFORM_PERMISSION_DENIED` or `PLATFORM_SCOPE_FORBIDDEN`.
**Source.** §7.3; DEC-17; IV-WF-02

#### REQ-PRC-003 — Six quantities per line with a derived remaining quantity

**Requirement.** The system shall store ordered, received, invoiced, cancelled, waived, and remaining quantities separately on every purchase order line and derive remaining as ordered minus received minus cancelled minus waived.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A line with ordered 100.000000, received 40.000000, cancelled 10.000000, and waived 0 returns remaining 50.000000.
- The same line reports invoiced 25.000000 while remaining stays 50.000000.
- A line with ordered 8.000000, received 8.000000, cancelled 0, and waived 0 returns remaining 0.000000 and status `FullyReceived`.
**Source.** §7.3; DEC-14

#### REQ-PRC-004 — A receipt request is a request, never a received quantity

**Requirement.** The system shall treat a goods receipt request as a request only, store its optional rejected quantity, derive the accepted quantity as requested minus rejected, and take the received quantity of a purchase order line only from the accepted quantities of `GoodsReceiptPosted` events.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Creating a receipt request for 100.000000 with rejected 10.000000 leaves the received quantity at 0.000000 and stores the receipt `Open` until Inventory posts.
- Consuming `GoodsReceiptPosted` with accepted 90.000000 and rejected 10.000000 sets received to 90.000000 and remaining to 10.000000 on a line ordered 100.000000 and stores the receipt `Posted`.
**Source.** §7.2; §11.4; DEC-14; IV-INV-01

#### REQ-PRC-005 — Over-receipt is rejected with zero tolerance

**Requirement.** The system shall reject a goods receipt request whose accepted quantity (requested minus rejected) plus the received projection (purchase order received plus accepted quantities of other open receipts) exceeds the ordered quantity minus cancelled and waived quantities, with a tolerance of zero.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- On ordered 100.000000, received 90.000000, and cancelled 0, a request for 10.000001 with no rejected quantity is rejected with `PROCUREMENT_OVER_RECEIPT` and no request row is written.
- A request for 10.000000 with no rejected quantity on the same line is stored in status `Open` with requested quantity 10.000000.
**Source.** §7.3; DEC-14; DEC-29

#### REQ-PRC-006 — Cancelling a received line requires a waive

**Requirement.** The system shall reject cancelling a purchase order that holds receipts unless the caller holds `procurement.po.approve`, waive the remaining quantity on lines with a received quantity greater than zero, and cancel the remaining quantity on unreceived lines; an explicit waive applies only to `PartiallyReceived` or `FullyReceived` orders.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With ordered 50.000000 and received 20.000000, cancellation without `procurement.po.approve` is rejected with `PROCUREMENT_WAIVE_REQUIRED` and cancelled quantity stays 0.000000.
- The same cancellation with `procurement.po.approve` stores waived 30.000000 and cancelled 0.000000; an unreceived line is cancelled instead.
- An explicit waive on an `Issued` order is rejected with `PROCUREMENT_PO_TRANSITION_INVALID`.
**Source.** §7.3; IV-WF-04

#### REQ-PRC-007 — Closure requires a fully accounted quantity

**Requirement.** The system shall close a purchase order only when received plus cancelled plus waived equals ordered on every line.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A purchase order with ordered 100.000000, received 100.000000, cancelled 0, and waived 0 closes and stores status `Closed` with the UTC close timestamp.
- A purchase order whose single line keeps remaining 5.000000 rejects closure with `PROCUREMENT_PO_NOT_CLOSABLE` and keeps status `PartiallyReceived`.
**Source.** §7.3; IV-WF-01

#### REQ-PRC-008 — A return to supplier never writes stock

**Requirement.** The system shall create a purchase return document and an Inventory issue request for every return to supplier and store no stock quantity in any Procurement table.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A return of 5.000000 against a line with received 20.000000 creates 1 return document in status `Draft` and 1 `RequestIssue` call, and leaves every Procurement quantity column at 0.000000.
- A return of 20.000001 against the same received quantity is rejected with `PROCUREMENT_RETURN_EXCEEDS_RECEIVED`.
**Source.** §7.2; DEC-14; IV-INV-01

#### REQ-PRC-009 — Three-way match reports per-line variances with supplier and UOM ownership

**Requirement.** The system shall compare the purchase order line, the accepted receipt quantity, and the supplier invoice line at line level, require the referenced purchase order to belong to the invoice supplier, normalize invoice quantities into the purchase order line unit of measure and derive the unit price from the converted line total, reject over-invoicing, and report quantity variance, price variance, and amount variance for each line.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A line ordered 10.000000 at 12.5000, received 10.000000, and invoiced 10.000000 at 12.5000 returns result `matched` with quantity variance 0.000000, price variance 0.0000, and amount variance 0.0000.
- A line invoiced at 13.0000 against a unit price of 12.5000 for 10.000000 returns result `exception` with price variance 0.5000 and amount variance 5.0000.
- A supplier B invoice referencing a supplier A purchase order is rejected with `PROCUREMENT_SUPPLIER_ORDER_MISMATCH`.
- Fetching the match result of a draft supplier invoice evaluates the three-way match on demand and returns the per-line variances before posting; posting re-evaluates the persisted result.
- A supplier invoice in `DOZ` for 1.000000 against a purchase order line in `EA` at 12.0000 converts to 12.000000 `EA` at 1.0000 per `EA` and matches the line without over-invoicing.
**Source.** §7.4; IV-ACC-04

#### REQ-PRC-010 — Tolerances come from the legal entity with a zero default

**Requirement.** The system shall read the price tolerance and the quantity tolerance from the legal-entity configuration, apply a default of zero to both, and mark every line variance inside tolerance as passed; the match status is `matched` when every line is exact within tolerance, `passed` when any within-tolerance non-zero variance exists with no open exception, and `exception` when any line is open.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With a price tolerance of 0 and a quantity tolerance of 0, a unit price difference of 0.0001 produces result `exception`.
- With a price tolerance of 0.0100, a unit price difference of 0.0050 produces result `passed` with price variance 0.0050 stored.
- With every line exact within tolerance, including an invoice line using the purchase order price when the invoice line supplies no unit price, the result is `matched`.
**Source.** §7.4; DEC-06

#### REQ-PRC-011 — An exception is cleared only through the clear endpoint with permission and evidence

**Requirement.** The system shall clear three-way match exception lines only through `POST /api/v1/supplier-invoices/{supplierInvoiceId}/match-result/clear`, under `procurement.match.override` at the supplier invoice legal entity, requiring a non-empty reason per line, setting cleared lines to `passed`, and storing `overrideReason`, `overrideActorUserId`, and `overriddenAt` on the cleared match result line; accounting posting evaluates the persisted match and blocks open exceptions without accepting a posting-time override.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A clearing request from a user holding no `procurement.match.override` permission at the invoice legal entity is rejected with `PROCUREMENT_MATCH_OVERRIDE_FORBIDDEN` or `PLATFORM_SCOPE_FORBIDDEN` and the line stays `exception`.
- A clearing request with an empty reason is rejected with `PROCUREMENT_MATCH_OVERRIDE_REASON_REQUIRED`.
- A permitted clearing with a reason of 12 characters stores the reason, the actor id, the UTC timestamp, and sets the line to `passed`; if no open exception remains the derived invoice status is `passed`.
**Source.** §7.4; DEC-17; DEC-25; IV-WF-02

#### REQ-PRC-012 — An RFQ needs a supplier and a deadline

**Requirement.** The system shall require at least one invited supplier and a stated response deadline for an RFQ and reject a quotation that arrives after the deadline.

**Priority.** Later
**Verification.** Test
**Acceptance.**
- Creating an RFQ with 0 invited suppliers is rejected with `PROCUREMENT_RFQ_SUPPLIER_REQUIRED`.
- A quotation arriving 1 second after the deadline is rejected with `PROCUREMENT_RFQ_CLOSED`, and a quotation arriving at the deadline timestamp is stored in status `Received`.
**Source.** §7.1; §7.2; DEC-08; IV-ORG-01

#### REQ-PRC-013 — Quotation ranking is line level and currency explicit

**Requirement.** The system shall rank supplier quotations at line level on landed unit price excluding landed cost, delivery date, and payment terms and display the currency code and the unit of measure of every price.

**Priority.** Later
**Verification.** Demonstration
**Acceptance.**
- Two quotations for 10.000000 KG at 12.5000 EUR delivered 2027-01-10 and 12.3000 EUR delivered 2027-02-10 return rank 1 for the earlier delivery and rank 2 for the later delivery.
- Each compared price renders with its currency code `EUR` and unit of measure `KG`.
- A quotation priced in USD for a EUR legal entity is excluded from the ranking and flagged `ACCOUNTING_CURRENCY_UNSUPPORTED`.
**Source.** §7.2; DEC-07; DEC-09

#### REQ-PRC-014 — Every line resolves settings, purchasing UOM, tax default, and a price

**Requirement.** The system shall resolve the item company settings, the purchasing unit of measure, the tax code, and a supplier-specific or item-default purchase price for every purchase order line, convert the requested quantity and price consistently into the purchasing unit of measure without changing the line total, reject a line without a resolved price, store the price source and price reference, and allow an explicit request `unitPrice` stored with source `manual`. The purchasing unit of measure is `ItemCompanySettings.PurchasingUomCode`, falling back to the item base UOM. An omitted line tax code resolves to `ItemCompanySettings.PurchasingTaxCode`, then `DefaultTaxCode`, and every selected tax code must be active for the legal entity. Purchase requisitions shall resolve their estimated unit price through the same resolver instead of defaulting to zero.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A line for an item holding no company settings for the legal entity is rejected with `PROCUREMENT_ITEM_SETTINGS_MISSING`.
- A line for an item with supplier price 11.2500 EUR and item default 12.0000 EUR stores unit price 11.2500, price source `supplier`, and the supplier price reference id.
- A line for an item with item default price 12.0000 EUR and no supplier price stores unit price 12.0000 and price source `item_default`.
- A line supplying an explicit `unitPrice` stores price source `manual` and no price reference; a line with neither price is rejected with `PROCUREMENT_PRICE_NOT_FOUND` and no line is written.
- A purchase requisition line without an explicit price or supplied estimate resolves the item default price, and one with no price is rejected with `PROCUREMENT_PRICE_NOT_FOUND` instead of storing 0.0000.
- An item whose company settings set purchasing UOM `DOZ` and purchasing tax code `VAT11` stores a 1.000000 `EA` line as 1/12 `DOZ` with a unit price 12 times the base price, keeps quantity x unit price equal to the base line total, and stores `VAT11`; a later purchase order that omits the tax code resolves `PurchasingTaxCode` then `DefaultTaxCode`, and an inactive or unknown resolved code rejects with `ACCOUNTING_TAX_CODE_NOT_FOUND`.
**Source.** §5.3; DEC-05; DEC-07; REQ-PRC-015

#### REQ-PRC-015 — Planning suggestions arrive as drafts

**Requirement.** The system shall create a purchase requisition in `Draft` for each purchase suggestion delivered through `IPurchaseRequisitionSuggester`, retain the pegged demand reference on the requisition and its line, create 0 approval instances, and apply the supplied plan/line idempotency key so repeated delivery creates no duplicate requisition.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A suggestion for item A with quantity 250.000000, need date 2027-01-15, pegged demand `SO-2027-000041`, and a new idempotency key creates 1 requisition in `Draft` carrying the pegged demand reference and 0 approval instances.
- Retrying the same suggestion with the same idempotency key returns the original requisition and creates no second requisition.
**Source.** §7.2; DEC-19; IV-WF-01

#### REQ-PRC-016 — Approval is single step and recorded on the order

**Requirement.** The system shall apply the single-step approval model of DEC-17 to a purchase order, start orders in `Draft`, support explicit submit, approve, resubmit, and reject, store the current approval instance reference and persistent numeric instance number on the purchase order, move only `Approved` orders to `Issued`, and return a rejected `Submitted` or `PendingApproval` purchase order to `Draft` with the rejection reason stored while clearing the current approval instance reference.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Submitting a draft order below the threshold stores `Approved`; at or above the threshold it opens approval instance 1 and stores `PendingApproval` with the instance reference and number 1.
- Approving a `PendingApproval` purchase order through the approval action stores the approval instance id, the approver id, and status `Approved`.
- Issuing is allowed only from `Approved` and moves the order to `Issued`; the order creator cannot approve the own order even when another user submitted it and receives `WORKFLOW_SELF_APPROVAL_FORBIDDEN` before the workflow is called.
- A rejection stores status `Draft` with the rejection reason and no current approval instance, keeps the last instance number, and a resubmission clears the reason and creates approval instance 2.
**Source.** §7.3; DEC-17; IV-WF-03

#### REQ-PRC-017 — Delivery performance is measured against the promised date

**Requirement.** The system shall compute supplier delivery performance per supplier and per purchase order line from the promised date against the receipt posting business date using receipt lines with an accepted quantity greater than zero, and classify each receipt as on-time, early, or late.

**Priority.** Later
**Verification.** Test
**Acceptance.**
- A receipt posted on 2027-01-15 against a promised date of 2027-01-15 adds 1 to on-time and 0 to early and 0 to late.
- A receipt posted on 2027-01-12 against a promised date of 2027-01-15 adds 1 to early, and a receipt posted on 2027-01-18 adds 1 to late.
**Source.** §7.3; DEC-08; DEC-14

#### REQ-PRC-018 — The match result is a read contract for Accounting

**Requirement.** The system shall expose `GetMatchResult(supplierInvoiceId)` as a read contract over the persisted per-line match result, evaluate the match from the supplier invoice lines and referenced purchase order or receipt before posting, reject any open exception with `PROCUREMENT_MATCH_EXCEPTION_OPEN` unless it was previously cleared through the Procurement clear endpoint under `procurement.match.override` with a reason, and store the match reference on the posted journal entry.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- `GetMatchResult` for a supplier invoice with 3 matched lines returns result `matched`, 3 line results, and amount variance total 0.0000.
- Posting a supplier invoice whose price variance exceeds tolerance without previously clearing the exception returns `PROCUREMENT_MATCH_EXCEPTION_OPEN`, writes 0 journal entries, and keeps the exception line; clearing through the clear endpoint with `procurement.match.override` and a reason stores the override evidence on the line, then posting once stores the match reference on the journal entry, and a replay does not duplicate the posting.
**Source.** §7.4; §11.4; DEC-15; IV-ACC-04

#### REQ-PRC-019 — Purchase requisition approval uses the approval workflow and approval permission

**Requirement.** The system shall route purchase requisition submission, approval, and rejection through `IApprovalWorkflow` for document type `purchase_requisition`, require `procurement.requisition.approve` at the requisition legal entity for approve and reject, reject requester self-approval with `WORKFLOW_SELF_APPROVAL_FORBIDDEN`, store the opened approval instance id and persistent numeric instance number on the requisition, and never fabricate an instance id.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Creating a purchase requisition opens a `purchase_requisition` approval instance and stores its instance id and instance number; explicit submit of a draft opens a real instance on the workflow and persists its id and number.
- Approving a submitted requisition with `procurement.requisition.approve` records the approval on the open instance and stores status `Approved`; rejecting it records the rejection and returns status `Draft` with the rejection reason.
- A caller without `procurement.requisition.approve` or outside the legal entity scope receives `PLATFORM_PERMISSION_DENIED` or `PLATFORM_SCOPE_FORBIDDEN`; the requester cannot approve or reject the own requisition and receives `WORKFLOW_SELF_APPROVAL_FORBIDDEN`.
**Source.** §7.2; DEC-17; REQ-PRC-016

#### 29.5 Module invariants

- No purchase order exists without an approved purchase requisition or an approved supplier quotation as its source demand, and the source reference is stored on the purchase order header.
- No goods receipt request exists without a purchase order line, and no received quantity changes outside a consumed `GoodsReceiptPosted` event.
- No Procurement document writes a stock quantity, a stock ledger entry, a valuation amount, or a journal entry; every stock effect travels to Inventory as a request.
- A cancelled purchase order line is never reopened; a changed requirement produces a new line in a new purchase order version.
- One purchase order belongs to exactly one legal entity and one supplier, and every line states the item, the quantity, the purchase unit of measure, the tax code, and the unit price with its currency code.
- A supplier invoice match references a purchase order belonging to the invoice supplier, and all matched quantities and prices are normalized to the purchase order line unit of measure.

#### 29.6 Published integration events

| Event or contract | Direction | Counterpart | Payload essential fields |
| --- | --- | --- | --- |
| `PurchaseRequisitionApproved` | Published | Manufacturing; Reporting | eventId, tenantId, occurredAt, requisitionId, legalEntityId, peggedDemandRef, lines with itemId, quantity, unitOfMeasure, needDate |
| `PurchaseOrderIssued` | Published | Reporting; Accounting | eventId, tenantId, occurredAt, purchaseOrderId, version, supplierId, legalEntityId, currency, lines with itemId, orderedQty, unitPrice, promisedDate |
| `PurchaseOrderAmended` | Published | Reporting | eventId, tenantId, occurredAt, purchaseOrderId, version, changedLines with previous and new quantity, unitPrice, promisedDate |
| `PurchaseOrderClosed` | Published | Reporting | eventId, tenantId, occurredAt, purchaseOrderId, closedAt, totals ordered, received, cancelled, waived |
| `PurchaseReturnCreated` | Published | Reporting; Accounting | eventId, tenantId, occurredAt, returnId, purchaseOrderId, lineId, quantity, reasonCode, inventoryMovementRefs |
| `GoodsReceiptRequested` | Published | Inventory | eventId, tenantId, occurredAt, requestId, purchaseOrderLineId, requestedQty, warehouseId, storageLocationId, requestedBy |
| `GetMatchResult(documentId)` | Published | Accounting | documentId, per-line matchResult, quantityVariance, priceVariance, amountVariance, toleranceSource, overrideActor |

#### 29.7 Consumed contracts and events

| Event or contract | Direction | Counterpart | Payload essential fields |
| --- | --- | --- | --- |
| `PostGoodsReceiptRequest` | Consumed | Inventory | requestId, purchaseOrderLineId, requestedQty, warehouseId, storageLocationId, expectedLotRequired, idempotencyKey |
| `RequestIssue` | Consumed | Inventory | returnId, purchaseOrderLineId, quantity, storageLocationId, reasonCode, idempotencyKey |
| `GoodsReceiptPosted` | Consumed | Inventory | eventId, tenantId, occurredAt, requestId, purchaseOrderLineId, acceptedQty, rejectedQty, businessDate, movementRefs |
| `IPurchaseRequisitionSuggester` | Consumed | Manufacturing | tenantId, legalEntityId, requestedByUserId, materialPlanId, planningRunKey, suggestions with plannedOrderId, itemId, quantity, uom, needDate, peggedDemandDocument, idempotencyKey |
| `SupplierInvoicePosted` | Consumed | Accounting | eventId, tenantId, occurredAt, supplierInvoiceId, purchaseOrderId, currency, lines with itemId, invoicedQty, unitPrice, taxCode |
## 30. Manufacturing

Manufacturing owns the versioned definitions that describe how an item is made, the material plan that decides what to make or buy, and the production orders that execute the plan. It records production intent and actuals — definition revisions, releases, operation progress, consumption, output, scrap, rework, and cost facts — while Inventory posts every stock movement and Accounting posts every cost. Capacity planning, standard cost, and multi-level cost roll-up are outside the MVP scope of this clause.

#### 30.1 Purpose and scope

This clause defines the requirements for process formulas, discrete bills of material and routings, material planning (MRP), and the shared production-order lifecycle from creation through release, execution, completion, close, rework, and cancellation. It covers the facts Manufacturing owns and the contracts through which it requests stock effects and cost postings, and it cites §8 and §15.2 for the domain model and ownership boundaries. Inventory quantity authority (DEC-14), valuation (DEC-09), the quality gate (DEC-13), and production costing (DEC-20) apply to every requirement in this clause.

#### 30.2 Actors

| Actor | Description |
|---|---|
| Production engineer | Creates, updates, and activates formula, BOM, and routing revisions. |
| Production planner | Runs material planning, creates and releases production orders, confirms or ignores planned orders, completes and cancels orders. |
| Shop-floor operator | Reports operation progress, material consumption, production output, and scrap against a released order. |
| Shop-floor supervisor | Confirms material issue requests against stock availability and storage location. |
| Cost accountant | Closes completed orders, reviews production-cost facts, and resolves WIP variance postings. |
| Quality inspector | Opens on-demand inspections for production output; the quality manager records dispositions. |
| Material planning job | Scheduled system actor that executes a planning run idempotently by horizon and run key. |
| Inventory module | System actor that posts reservations, material issues, and production output receipts. |
| Quality module | System actor that answers `RequiresInspection` and records `ApplyDisposition` decisions. |
| Accounting module | System actor that posts production cost facts and residual WIP variance. |
| Master Data module | System actor that supplies item, tracking policy, UOM, and conversion data. |

#### 30.3 Use cases

#### UC-MFD-01 — Manage a formula revision (process)

**Primary actor.** Production engineer
**Trigger.** A new or changed process formula is needed for a manufactured item.
**Preconditions.**
- The item exists with item type `Semi-finished` or `Finished good` and the actor holds `manufacturing.formula.manage` for the legal entity.
**Main flow.**
1. The engineer selects the item and creates a draft formula revision with a revision code and effective date.
2. The engineer adds input lines with item, quantity, UOM, and tolerance and output lines with item, planned yield percentage, and co-product or by-product designation.
3. The engineer adds process operations with work center, sequence, and expected duration.
4. The system validates that output yield percentages total 100.0000 and that every input UOM converts to the item base UOM.
5. The engineer activates the revision.
6. The system deactivates the previously active formula revision and publishes the revision state change.
**Alternate flows.**
- 4a. Output percentages total 99.5000 %: the save is rejected with `MANUFACTURING_YIELD_INVALID` and the revision stays `Draft`.
- 4b. An input UOM has no conversion to the item base UOM: the save is rejected with `MANUFACTURING_UOM_CONVERSION_MISSING` and no line is stored.
- 5a. The actor lacks `manufacturing.formula.manage`: activation is rejected with `PLATFORM_SCOPE_FORBIDDEN` and the revision stays `Draft`.
**Postconditions.**
- Exactly one active formula revision exists for the item and every earlier revision is `Inactive`.
**Requirements.** REQ-MFD-002, REQ-MFD-004

#### UC-MFD-02 — Manage a BOM revision (discrete)

**Primary actor.** Production engineer
**Trigger.** A component structure is created or changed for an assembled item.
**Preconditions.**
- The item exists with item type `Semi-finished` or `Finished good` and the actor holds `manufacturing.bom.manage` for the legal entity.
**Main flow.**
1. The engineer selects the parent item and creates a draft BOM revision with a revision code and effective date.
2. The engineer adds component lines with item, quantity per parent unit, UOM, scrap factor, and issue policy.
3. The system validates that no line references the parent item and that each UOM converts to the component base UOM.
4. The engineer activates the revision.
5. The system deactivates the previous active BOM revision for the item.
6. The system exposes the new revision to production-order creation and release.
**Alternate flows.**
- 3a. A line references the parent item itself: the save is rejected with `MANUFACTURING_BOM_CYCLE_INVALID` and no line is stored.
- 4a. The revision is already `Active`: the activation is rejected with `MANUFACTURING_REVISION_ALREADY_ACTIVE` and 0 changes are made.
**Postconditions.**
- Exactly one active BOM revision exists for the item, and its component quantities and scrap factors are available to requirement generation.
**Requirements.** REQ-MFD-002, REQ-MFD-010

#### UC-MFD-03 — Manage a routing revision

**Primary actor.** Production engineer
**Trigger.** Operations, work centers, or expected durations change for a manufactured item.
**Preconditions.**
- The item exists, at least one active work center exists for the facility, and the actor holds `manufacturing.routing.manage`.
**Main flow.**
1. The engineer creates a draft routing revision for the item and facility.
2. The engineer adds operations with sequence, work center, setup time, run time per unit, and instructions.
3. The system validates unique sequences and that every work center is active and belongs to the facility's legal entity.
4. The engineer sets the effective-dated work-center rates and overhead percentage to apply.
5. The engineer activates the routing revision.
6. The system deactivates the previous active routing revision and makes the new revision selectable at release.
**Alternate flows.**
- 3a. Two operations share sequence 20: the save is rejected with `MANUFACTURING_ROUTING_SEQUENCE_DUPLICATE` and no operation is stored.
- 3b. A work center belongs to another legal entity: the save is rejected with `MANUFACTURING_WORK_CENTER_SCOPE_INVALID` and no operation is stored.
**Postconditions.**
- Exactly one active routing revision exists for the item and facility, with effective-dated rates recorded against its work centers.
**Requirements.** REQ-MFD-002, REQ-MFD-021

#### UC-MFD-04 — Run material planning (MRP)

**Primary actor.** Production planner
**Trigger.** The planner starts a planning run for a legal entity.
**Preconditions.**
- The horizon defaults to 90 days when omitted, and the actor holds `manufacturing.planning.run` for the legal entity.
**Main flow.**
1. The planner selects the legal entity, optional horizon, run key, and optional additional demand and supply lines.
2. The system collects confirmed and partially delivered sales order lines with required dates and pegged order references, open production orders, open purchase order lines in `Issued` or `PartiallyReceived` status with remaining ordered minus received, cancelled, and waived quantities, and stock availability. Request demand and supply lines are added to these collected inputs.
3. The system nets requirements in weekly buckets and recursively explodes make items through their active formula or BOM revision.
4. The system stores planned orders with item, quantity, UOM, need date, pegged demand document, action `produce`, `purchase`, or `none`, status `planned`, and the active definition revision references for make items. A run creates 0 production orders.
5. The system saves the plan with its bucket lines and demand and supply pegs, then sends buy-item planned orders to Procurement through `IPurchaseRequisitionSuggester` using deterministic plan/line idempotency keys.
6. Procurement creates `Draft` requisitions with the pegged demand reference and 0 approval instances.
7. The planner reviews the planned orders and confirms or ignores each one explicitly.
8. Confirming a planned order creates exactly 1 `Draft` production order with the pinned definition revisions and planned dates and marks the planned order `Confirmed`; ignoring marks it `Ignored`. Both decisions are idempotent.
9. The planner lists saved material plan summaries filtered by optional `legalEntityId` and `status`, paginated by cursor and limit, without weekly bucket lines.
**Alternate flows.**
- 1a. The run key already exists with a different horizon: the run is rejected with `MANUFACTURING_PLANNING_RUN_CONFLICT` and 0 planned orders are written.
- 3a. An item has no active formula or BOM: the run reports warning `MANUFACTURING_REVISION_NOT_ACTIVE` for that item and creates 0 planned orders for it.
- 3b. A make item's definition names no facility: the run reports warning `MANUFACTURING_FACILITY_MISSING` for that item and creates 0 planned orders for it.
- 3c. The active definition graph contains a cycle: the run reports warning `MANUFACTURING_BOM_CYCLE_INVALID` and does not loop forever.
- 5a. The purchase-suggestion call fails: the saved plan is kept with `purchaseSuggestionStatus` `failed` and the failure code and message; the planner retries with `POST /material-plans/{materialPlanId}/purchase-suggestions`, which is idempotent per plan line.
- 7a. The planner ignores a planned order: its status becomes `Ignored` and 0 production orders are created.
- 9a. A page limit above 200 is rejected with `PLATFORM_PAGE_SIZE_EXCEEDED`.
- 1b. The actor lacks `manufacturing.planning.run` or holds it outside the legal entity: creating a plan, retrying suggestions, confirming, or ignoring a planned order is rejected with `PLATFORM_PERMISSION_DENIED` or `PLATFORM_SCOPE_FORBIDDEN` and 0 orders or suggestions change.
**Postconditions.**
- A planning run exists with its planned orders, bucket lines carrying demand and supply pegs, and any warnings; no production order, purchase order, reservation, or stock movement has been written by the run itself.
**Requirements.** REQ-MFD-011, REQ-MFD-012, REQ-MFD-013, REQ-MFD-014

#### UC-MFD-05 — Create a production order

**Primary actor.** Production planner
**Trigger.** A confirmed planned order or a manual production request needs execution.
**Preconditions.**
- An active formula revision, or an active BOM revision and routing revision, exists for the item and the actor holds `manufacturing.order.create`.
**Main flow.**
1. The planner selects the item, production model, facility, and planned quantity with UOM.
2. The planner explicitly supplies `definitionRevisionIds` selecting `formulaRevisionId` for a process model or `bomRevisionId` and `routingRevisionId` for a discrete model.
3. The system validates that every selected revision is active for the item and scope.
4. The system creates the order in `Draft` with planned start and planned finish.
5. The planner saves the order and the system records planned quantity, 0.000000 actual output, 0.000000 scrap, and 0.000000 loss.
6. The planner moves the order from `Draft` to `Planned` with `POST /production-orders/{productionOrderId}/plan` before release.
**Alternate flows.**
- 1a. Planned quantity is 0.000000: creation is rejected with `MANUFACTURING_PLANNED_QUANTITY_INVALID` and no order is stored.
- 1b. The facility is inactive or belongs to another legal entity: creation is rejected with `PLATFORM_SETTING_VALUE_INVALID` and no order is stored.
- 2a. The planner selects a revision that is not active: the order is rejected with `MANUFACTURING_REVISION_NOT_ACTIVE` and no order is stored.
**Postconditions.**
- A `Draft` production order exists with explicit `definitionRevisionIds` references and separate planned, output, scrap, and loss quantities.
**Requirements.** REQ-MFD-002, REQ-MFD-015

#### UC-MFD-06 — Release a production order

**Primary actor.** Production planner
**Trigger.** The planner releases a `Planned` order for execution.
**Preconditions.**
- The order is `Planned` and the actor holds `manufacturing.order.release`.
**Main flow.**
1. The planner selects a `Planned` order and requests release.
2. The system validates the definition revision, facility scope, dates, material requirements, and actor authorization.
3. The system generates material requirements from the pinned revision and the planned quantity, or uses the parent-lot requirement for a rework order.
4. The system reserves every material requirement through Inventory `ReserveMany` at the item's default warehouse and storage location (or the legal entity/facility default) and stores each reservation identifier on its material line.
5. The system pins the revision identifiers and changes the status to `Released`.
6. The system publishes `ProductionOrderReleased` with the legal entity, order reference, material requirements and reservation identifiers, and occurred-at UTC.
**Alternate flows.**
- 1a. The order is `Draft`: release is rejected with `MANUFACTURING_ORDER_STATE_INVALID` until it is planned.
- 2a. Any validation check fails: release is rejected with `MANUFACTURING_RELEASE_VALIDATION_FAILED`, every failed check is listed, and the status stays `Planned`.
- 4a. Any material reservation fails or stock is insufficient: every created reservation is released, the release is rejected with `MANUFACTURING_RELEASE_VALIDATION_FAILED` listing each failing material line and shortage, and the status stays `Planned` with no material lines stored.
- 5a. The selected revision became inactive between selection and commit: release fails with `MANUFACTURING_REVISION_NOT_ACTIVE` and 0 state changes are written.
**Postconditions.**
- The order is `Released` with generated material requirements carrying reservation identifiers, pinned revision identifiers, and exactly one published event.
**Requirements.** REQ-MFD-001, REQ-MFD-002, REQ-MFD-003, REQ-MFD-010, REQ-MFD-022

#### UC-MFD-07 — Issue material to a production order

**Primary actor.** Shop-floor supervisor
**Trigger.** A released order needs component material for execution.
**Preconditions.**
- The order is `Released` or `In Progress`, stock exists at a storage location, and the actor holds `manufacturing.material.request`.
**Main flow.**
1. The supervisor selects the order and the material requirement lines.
2. The system shows the requested quantity, the line's active reservation, and the eligible available quantity per stock key.
3. The supervisor confirms the quantity, warehouse, and storage location; consumption above the planned requirement requires `manufacturing.consumption.override` and a non-empty reason.
4. The system calls Inventory `RequestMaterialIssue` with the material line's reservation identifier so Inventory consumes the reservation atomically with the issue and waits for the posting result.
5. Inventory returns the movement references and the order's issued and consumed quantity projections are updated.
**Alternate flows.**
- 1a. The order is `OnHold`: the issue is rejected with `MANUFACTURING_ORDER_STATE_INVALID` and no material is issued.
- 3a. The requested quantity exceeds the eligible available quantity: Inventory rejects with `INVENTORY_INSUFFICIENT_AVAILABLE`, issued quantity stays 0.000000, and the order is unchanged.
- 3b. The requested quantity exceeds the planned requirement and the supervisor lacks `manufacturing.consumption.override`: the request is rejected with `MANUFACTURING_OVERRIDE_FORBIDDEN` and no issue is requested.
- 3c. The requested quantity exceeds the planned requirement with the permission but without a reason: the request is rejected with `MANUFACTURING_CONSUMPTION_REASON_REQUIRED` and no issue is requested.
**Postconditions.**
- Inventory movements exist for every issued line, the matching reservations are consumed atomically, and Manufacturing stores the movement references without writing any stock quantity.
**Requirements.** REQ-MFD-008, REQ-MFD-009

#### UC-MFD-08 — Report operation progress

**Primary actor.** Shop-floor operator
**Trigger.** An operation starts, completes, or reports rejected units.
**Preconditions.**
- The order is `Released` or `In Progress`, a routing revision exists, and the actor holds `manufacturing.progress.record`.
**Main flow.**
1. The operator selects the order and the operation sequence.
2. The operator enters the started, completed, and rejected quantities; started is prefilled with the operation's stored started quantity when greater than zero, otherwise its planned quantity, and may be omitted to retain the stored started quantity.
3. The system validates that started quantity is at least completed quantity plus rejected quantity for the operation and that started, completed, and rejected quantities do not decrease from the stored operation values.
4. The system stores the progress record with the work-center rate in force on the report date.
5. The system updates the operation status and moves the order to `In Progress`.
6. The system publishes `ProductionReportRecorded` with the report reference and occurred-at UTC.
**Alternate flows.**
- 1a. The order is `OnHold`: reporting is rejected with `MANUFACTURING_ORDER_STATE_INVALID` and the operation is unchanged.
- 3a. Started 90.000000 against completed 60.000000 and rejected 40.000000: the report is rejected with `MANUFACTURING_OPERATION_QUANTITY_INVALID` and no record is stored.
- 3b. A later report omits started after 100.000000 was stored: the stored started quantity is retained; a report decreasing started below 100.000000 is rejected with `MANUFACTURING_OPERATION_QUANTITY_INVALID`.
**Postconditions.**
- The operation progress is stored with the applied rate values and one event is published.
**Requirements.** REQ-MFD-006, REQ-MFD-021, REQ-MFD-022

#### UC-MFD-09 — Record consumption, output, and scrap

**Primary actor.** Shop-floor operator
**Trigger.** Material is consumed, output is produced, or units are scrapped during execution.
**Preconditions.**
- The order is `In Progress`, the actor holds `manufacturing.consumption.record`, and the required material is issued.
**Main flow.**
1. The operator selects the order, the operation, and the component or output lines.
2. The operator enters consumed quantities with an operation sequence, one output entry per output line (main, co-product, or by-product) with its item, UOM, quantity, lot or serial identifier or code (`lotCode` or `serialCode`), or the scrap quantity with a reason code.
3. The system validates the UOM, quantity precision, operation sequence ownership, over-consumption permission and reason, output-line ownership and planned yield, and the presence of a scrap or loss reason, resolves any lot or serial code to a stored record (creating a new output lot or serial record when its code is absent), and populates the order's `outputLotId` from its first reported output lot.
4. The system records consumption, output, and scrap as separate facts with operation references; components flagged `backflush` are issued and consumed automatically when their associated output is reported against their active reservation or default warehouse location.
5. The system stores labor and machine minutes, the applied work-center rate values, and the overhead percentage on the production report.
6. The system requests output receipt from Inventory; production output posts in `available` because `RequiresInspection` returns false for production output.
7. The system publishes `MaterialConsumed`, `ProductionOutputRecorded`, or `ScrapRecorded` for the recorded fact and publishes `ProductionReportRecorded` with the applied rates.
**Alternate flows.**
- 2a. Scrap is recorded without a reason code: the report is rejected with `MANUFACTURING_SCRAP_REASON_REQUIRED` and no record is written.
- 2b. Consumption exceeds the planned quantity and the operator lacks `manufacturing.consumption.override`: the report is rejected with `MANUFACTURING_OVERRIDE_FORBIDDEN` and no consumption is recorded.
- 2c. A consumption lot or serial code does not resolve: the report is rejected with `INVENTORY_LOT_NOT_FOUND` or `INVENTORY_SERIAL_NOT_FOUND` and no output is recorded.
- 6a. A production-output inspection is opened on demand and pins the active plan revision; the output was already posted as available and any subsequent quality hold or release uses Inventory `ApplyDisposition`.
**Postconditions.**
- Consumption, output, and scrap facts exist with operation references, backflush consumption is posted through Inventory, the first reported output lot is stored as `outputLotId`, and output stock exists only through an Inventory posting.
**Requirements.** REQ-MFD-005, REQ-MFD-007, REQ-MFD-008, REQ-MFD-015, REQ-MFD-018, REQ-MFD-021, REQ-MFD-022

#### UC-MFD-10 — Complete a production order

**Primary actor.** Production planner
**Trigger.** The shop floor reports that all operations have finished.
**Preconditions.**
- The order is `In Progress` and the actor holds `manufacturing.order.complete`.
**Main flow.**
1. The planner selects the order and requests completion.
2. The system checks that every planned output quantity is received, every material requirement has a consumption record, and no quality-held or blocked stock remains on the order's own output lots; other lots of the same item do not block completion.
3. The system checks that every quantity difference between consumption and good output is explained by scrap or loss records.
4. The system computes yield as actual output divided by planned quantity to four decimals.
5. The system sets the status to `Completed` and publishes `ProductionOrderCompleted`.
**Alternate flows.**
- 1a. The order is `OnHold`: completion is rejected with `MANUFACTURING_ORDER_STATE_INVALID` and the status stays `OnHold`.
- 2a. One output line of 40.000000 EA is not received: completion is rejected with `MANUFACTURING_COMPLETION_INCOMPLETE` and the status stays `In Progress`.
- 3a. Consumption exceeds output plus scrap plus loss by 8.000000 EA with no loss record: completion is rejected with `MANUFACTURING_SCRAP_REASON_REQUIRED` and the status stays `In Progress`.
**Postconditions.**
- The order is `Completed` with a stored yield value and one published completion event.
**Requirements.** REQ-MFD-007, REQ-MFD-015, REQ-MFD-016

#### UC-MFD-11 — Close a production order with variance

**Primary actor.** Cost accountant
**Trigger.** A `Completed` order is ready for cost settlement.
**Preconditions.**
- The order is `Completed`, the actor holds `manufacturing.order.close`, and the legal entity has an open fiscal period.
**Main flow.**
1. The accountant selects the completed order and requests close.
2. The system reads material value from Inventory valuation and labor and machine cost from the stored production-report rates.
3. The system applies the overhead percentage to labor and machine cost and computes the WIP value of the order.
4. The system ensures each production report's conversion cost is posted to WIP under `manufacturing.wip_absorption` with idempotency key `manufacturing:wip-absorption:<reportId>`, then sends the residual WIP variance to Accounting with idempotency key `manufacturing:ProductionOrder:<orderId>:<version>`.
5. Accounting posts any missing report absorption and the variance entry and returns the posting reference; the system captures and stores that reference.
6. The system sets the status to `Closed`, stores the posting reference on the order, and publishes `ProductionCostFactsReady` and `ProductionOrderClosed` with the posting reference.
**Alternate flows.**
- 4a. Accounting rejects the posting with `ACCOUNTING_PERIOD_CLOSED`: the order stays `Completed`, no posting reference is stored, the failure is recorded in the audit trail for retry, and the close fails with `ACCOUNTING_PERIOD_CLOSED`.
- 5a. The close request is retried for the same order version: each absorption key and the variance key return their original entry and 0 additional entries are created.
**Postconditions.**
- The order is `Closed`, every report conversion cost is absorbed to WIP once, the residual WIP is posted to the variance account configured for the legal entity, the posting reference is stored on the order and both events, and both events are published once.
**Requirements.** REQ-MFD-017, REQ-MFD-018, REQ-MFD-022

#### UC-MFD-12 — Create a rework order

**Primary actor.** Production planner
**Trigger.** Output fails inspection or requires re-processing.
**Preconditions.**
- The parent order is `In Progress` or `Completed`, the parent output lot exists, and the actor holds `manufacturing.order.create`.
**Main flow.**
1. The planner selects the parent order and its output lot.
2. The planner enters the rework quantity and optionally `operationSequences`, a non-empty subset of the parent's materialized operation sequences; an omitted value defaults to all parent operations. `outputLotId` is optional at creation.
3. The system validates that the selected lot is an output of the parent order and that the selected sequences belong to the parent, creates a child order in `Draft` that references the parent order, parent lot, and selected operation sequences, and creates a material requirement for the parent-lot quantity.
4. The planner releases the child order; release materializes only the selected operation sequences, reserves the parent-lot requirement through Inventory, and stores the reservation identifier on the material line.
5. The planner issues and consumes the parent lot and reports the child output; the system records the new output lot as the child's `outputLotId` and passes the parent lot into the output movement so Inventory records the parent-lot output genealogy.
**Alternate flows.**
- 1a. The selected lot is not an output of the parent order: creation is rejected with `MANUFACTURING_REWORK_LOT_INVALID` and no child order is stored.
- 2a. `operationSequences` is empty or names a sequence absent from the parent order: creation is rejected with `PLATFORM_SETTING_VALUE_INVALID` and no child order is stored.
- 4a. The parent lot holds less than the rework quantity: release is rejected with `MANUFACTURING_RELEASE_VALIDATION_FAILED` listing the shortage, the child stays `Planned`, and 0.000000 consumption is recorded.
- 5a. The child output is reported without an explicit output lot: the stored `outputLotId` remains null until a lot is reported, and the parent-lot quantity is still linked into output genealogy.
**Postconditions.**
- A child order exists with parent references, selected operation sequences, and a parent-lot material requirement; release materializes only those operations; the parent lot is reduced only by consumed quantity, the child output is a new lot, and Inventory links the consumed parent-lot quantities to the output lot.
**Requirements.** REQ-MFD-019

#### UC-MFD-13 — Cancel a production order

**Primary actor.** Production planner
**Trigger.** The order is no longer needed.
**Preconditions.**
- The order is `Draft`, `Planned`, `Released`, or `OnHold`, and the actor holds `manufacturing.order.cancel`.
**Main flow.**
1. The planner selects the order and requests cancellation with a reason.
2. The system checks that the order has no consumption record and no output record.
3. The system calls Inventory `ReleaseReservation` for every open reservation.
4. The system sets the status to `Cancelled` and stores the cancellation reason.
5. The system publishes `ProductionOrderCancelled`.
**Alternate flows.**
- 2a. The order has 1.000000 EA consumed: cancellation is rejected with `MANUFACTURING_CANCELLATION_NOT_PERMITTED` and the status is unchanged.
- 3a. One reservation release fails with `INVENTORY_CONCURRENCY_CONFLICT`: the cancellation is rolled back and the order keeps its prior status.
**Postconditions.**
- The order is `Cancelled`, every open reservation is released, 0 material requirements remain open, and one event is published.
**Requirements.** REQ-MFD-020, REQ-MFD-022

#### UC-MFD-14 — Hold and resume a production order

**Primary actor.** Production planner
**Trigger.** Production must pause or restart without cancelling the order.
**Preconditions.**
- To hold, the order is `Released` or `In Progress`; to resume, it is `OnHold`; and the actor holds `manufacturing.order.manage` at the order's legal entity.
**Main flow.**
1. The planner selects a `Released` or `In Progress` order and requests `POST /production-orders/{productionOrderId}/hold` with an optional reason.
2. The order becomes `OnHold` with the stored hold reason, version incremented, and `ProductionOrderHeld` published.
3. Reporting, material issue, and completion reject with `MANUFACTURING_ORDER_STATE_INVALID`; cancellation remains available.
4. The planner requests `POST /production-orders/{productionOrderId}/resume`; the order becomes `In Progress`, clears the hold reason, increments the version, and publishes `ProductionOrderResumed`.
**Alternate flows.**
- 1a. The order is in any other status: hold or resume is rejected with `MANUFACTURING_ORDER_STATE_INVALID` and the order is unchanged.
- 1b. The actor lacks `manufacturing.order.manage` at the legal entity: the request is rejected with `PLATFORM_PERMISSION_DENIED` or `PLATFORM_SCOPE_FORBIDDEN`.
- 1c. The `If-Match` version is stale: the request is rejected with `PLATFORM_CONCURRENCY_CONFLICT` and 0 changes are stored.
**Postconditions.**
- The order is `OnHold` or `In Progress` with its version incremented and the matching event published; audits record the prior and new status and hold reason.
**Requirements.** REQ-MFD-020, REQ-MFD-022, REQ-MFD-023

#### 30.4 Functional requirements

#### REQ-MFD-001 — A released order pins immutable definition revisions

**Requirement.** The system shall pin the formula revision identifier, or the BOM and routing revision identifiers, on the production order at release, return them in the `definitionRevisionIds` shape (`formulaRevisionId` for a process model, `bomRevisionId` and `routingRevisionId` for a discrete model), and treat those revisions as immutable, rejecting any later edit with `MANUFACTURING_REVISION_LOCKED`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- After releasing order PO-100 for 500.000000 EA, editing the referenced formula revision's line quantity is rejected with `MANUFACTURING_REVISION_LOCKED` and the stored revision content is unchanged.
- Creating formula revision F-3 after the release leaves order PO-100 pinned to revision F-2.
- A released discrete order returns `definitionRevisionIds` with `bomRevisionId` B-1 and `routingRevisionId` R-4 in its read response.
**Source.** §8.3; §8.5; DEC-18; IV-MFG-01

#### REQ-MFD-002 — One active revision and explicit revision selection

**Requirement.** The system shall allow production definitions only for items of type `semi_finished` or `finished_good`, permit at most one active revision per item and definition type, deactivate the previous active revision when another is activated, and reject creation or release that names no active revision with `MANUFACTURING_REVISION_NOT_ACTIVE`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Creating a production definition for a raw-material item is rejected with `MANUFACTURING_TYPE_MISMATCH` and stores no definition.
- Activating formula revision F-3 for item FG-100 leaves F-2 `Inactive` and stores 1 active formula revision for the item.
- Releasing an order that names BOM revision B-1 in status `Inactive` is rejected with `MANUFACTURING_REVISION_NOT_ACTIVE` and the order stays `Planned`.
- Creating an order without `definitionRevisionIds`, or releasing one without an active revision, is rejected with `MANUFACTURING_REVISION_NOT_ACTIVE` and 0 state changes are written.
**Source.** §8.2; §8.3; DEC-18; IV-MFG-01

#### REQ-MFD-003 — Release validates definition, scope, dates, requirements, and authorization

**Requirement.** The system shall validate, before release, that the named definition revision exists and is active, the facility belongs to the order's legal entity, planned start is not later than planned finish, material requirements exist, and the actor holds `manufacturing.order.release`, reserve every material requirement through Inventory `ReserveMany` and store the reservation identifiers on the material lines, and when any check or reservation fails release created reservations and return `MANUFACTURING_RELEASE_VALIDATION_FAILED` with every failed check or shortage and no order state changes.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An order with planned start 2027-03-10 and planned finish 2027-03-08 is rejected with `MANUFACTURING_RELEASE_VALIDATION_FAILED` listing check `dates`.
- An order whose facility belongs to another legal entity is rejected with `MANUFACTURING_RELEASE_VALIDATION_FAILED` listing check `facility`.
- A release request from a user without `manufacturing.order.release` is rejected with `MANUFACTURING_RELEASE_VALIDATION_FAILED` listing check `authorization`.
- Releasing an order whose material requirement needs 10.000000 EA with 4.000000 EA available is rejected with `MANUFACTURING_RELEASE_VALIDATION_FAILED` naming the material line, shortage 6.000000 EA, and the order stays `Planned` with 0 reservations.
**Source.** §8.5; §16.1; DEC-03; IV-ORG-03

#### REQ-MFD-004 — Co-products and yield percentages are valid only for process orders

**Requirement.** The system shall permit co-product and by-product output lines only on process orders and require the planned yield percentages of all output lines of an order to total 100.0000, rejecting a non-conforming output set with `MANUFACTURING_YIELD_INVALID`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A process order with output lines at 70.0000 %, 20.0000 %, and 10.0000 % stores a total planned yield of 100.0000 % and is saved.
- Output lines totalling 99.5000 % are rejected with `MANUFACTURING_YIELD_INVALID` and no order is saved.
- A co-product line added to a discrete production order is rejected with `MANUFACTURING_OUTPUT_MODEL_INVALID`.
**Source.** §8.2; §8.4; IV-MFG-04

#### REQ-MFD-005 — Production output is not held automatically for inspection

**Requirement.** The system shall not automatically hold production output for inspection: `RequiresInspection` returns false for source type production output, Inventory posts the received output in `available`, and no inspection is opened automatically. When an active production-output plan exists, an authorized user may still open a production-output inspection on demand against a quality-held output event or legacy source reference.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With an active inspection plan for item FG-200 and source type production output, output of 120.000000 EA is posted to `available` and 0.000000 EA enters `quality_hold`.
- No inspection is created automatically for the production output; an authorized user can open one on demand and it pins the active plan revision.
- A production-output inspection opened for a legacy non-GUID reference requires a source document, an owned lot, and a positive quantity.
**Source.** §8.6; §10.2; DEC-13; IV-MFG-03

#### REQ-MFD-006 — Operation quantities are internally consistent

**Requirement.** The system shall reject any operation progress report whose started quantity is less than the completed quantity plus the rejected quantity for the same operation, or whose started, completed, or rejected quantities decrease from the stored operation values or exceed the planned quantity, with `MANUFACTURING_OPERATION_QUANTITY_INVALID`; an omitted started quantity retains the stored started quantity.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With started 100.000000, completed 70.000000, and rejected 30.000000, a report setting started to 90.000000 is rejected with `MANUFACTURING_OPERATION_QUANTITY_INVALID`.
- Reporting completed 60.000000 and rejected 40.000000 against started 100.000000 succeeds and leaves 0.000000 remaining at the operation.
- Reporting rejected 45.000000 after completed 60.000000 against started 100.000000 is rejected with the same code and 0 progress changes are stored.
- After started 100.000000 is stored, a second report omitting started retains 100.000000 and succeeds when completed is 80.000000; a second report setting started to 90.000000 is rejected with the same code and 0 progress changes are stored.
- A progress report may carry actual labor and machine minutes; supplied actuals are stored as the report's minutes and costed at the work-center rates, while omitted minutes fall back to the planned setup plus run-time estimate for the completed delta. Actual minutes without progress facts are rejected.
- Cumulative reported output for an output item must not exceed the planned quantity (discrete) or the planned-percentage share of it (process); exceeding output is rejected with `MANUFACTURING_OPERATION_QUANTITY_INVALID` and no output is posted.
**Source.** §8.3; §8.4; IV-MFG-02

#### REQ-MFD-007 — Scrap and loss are explicit, reasoned records

**Requirement.** The system shall require every quantity difference between material consumed and good output to be explained by scrap or loss records that carry a quantity, a reason code, and an operation reference, rejecting an unexplained difference at completion with `MANUFACTURING_SCRAP_REASON_REQUIRED`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A scrap record of 5.000000 EA with reason `MATERIAL_DEFECT` and operation sequence 30 is stored and adds 5.000000 EA to the order's scrap quantity.
- A completion attempt with consumption 100.000000 EA and output 92.000000 EA with no scrap or loss records is rejected with `MANUFACTURING_SCRAP_REASON_REQUIRED`.
- Adding a loss record of 8.000000 EA with reason `PROCESS_LOSS` allows the same completion.
- A scrap report without a reason code is rejected with `MANUFACTURING_SCRAP_REASON_REQUIRED` and no record is written.
**Source.** §8.4; IV-MFG-04

#### REQ-MFD-008 — Over-consumption requires permission, a reason, and separate storage

**Requirement.** The system shall permit consumption above the planned quantity only when the actor holds `manufacturing.consumption.override` and supplies a reason, and store the over-consumption quantity separately from the planned quantity.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With a planned component quantity of 50.000000 kg, a consumption of 55.000000 kg by a user holding the permission with reason `YIELD_LOSS` stores planned 50.000000 kg and over-consumption 5.000000 kg.
- The same consumption by a user without `manufacturing.consumption.override` is rejected with `MANUFACTURING_OVERRIDE_FORBIDDEN` and 0.000000 kg is consumed.
- A consumption of 55.000000 kg with the permission and no reason is rejected with `MANUFACTURING_CONSUMPTION_REASON_REQUIRED` and 0.000000 kg is consumed.
**Source.** §8.4; DEC-03; IV-MFG-02

#### REQ-MFD-009 — Material issue is a request; Manufacturing never writes stock

**Requirement.** The system shall request every material issue from Inventory through the `RequestMaterialIssue` contract, include the material line's reservation identifier when present so Inventory consumes that reservation atomically with the issue, and never write a stock quantity, stock status, or stock movement in the Manufacturing schema.

**Priority.** MVP
**Verification.** Inspection
**Acceptance.**
- An issue request of 20.000000 EA on order PO-100 sends 1 `RequestMaterialIssue` call with order ID, item, quantity, warehouse, and storage location, and the manufacturing schema stores 0 authoritative stock quantity columns.
- When Inventory rejects the request with `INVENTORY_INSUFFICIENT_AVAILABLE`, the order's issued quantity stays 0.000000 and the Inventory code is shown on the request.
- Schema inspection shows no stock balance or stock status table in the `manufacturing` schema.
**Source.** §8.6; §13.2 rule 5; DEC-14; IV-INV-01

#### REQ-MFD-010 — Material requirements are generated from the pinned revision

**Requirement.** The system shall generate material requirements at release from the pinned revision, scaled to the planned order quantity, with each BOM scrap factor applied and each quantity rounded half-up to six decimals.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Releasing an order for 250.000000 EA of FG-100 with a BOM line of 2.000000 EA per unit and scrap factor 2.0000 % generates a requirement of 510.000000 EA.
- A scaled requirement of 0.1234565 kg is stored as 0.123457 kg.
- Material requirements for order PO-100 stay at 510.000000 EA after a new BOM revision B-3 becomes active.
**Source.** §8.3; §8.4; DEC-06; IV-MFG-01

#### REQ-MFD-011 — Material planning nets demand and supply in weekly buckets

**Requirement.** The system shall run material planning over a default horizon of 90 days when no horizon is supplied, in weekly time buckets, collecting confirmed and partially delivered sales order lines with required dates and pegged order references, open production orders, open purchase order remaining quantities for `Issued` and `PartiallyReceived` orders (ordered minus received, cancelled, and waived), and stock availability, adding optional request demand and supply lines, recursively exploding make items through active formula or BOM revisions, and emitting planned orders that each carry a pegged demand document. An item whose formula or BOM revision is not active produces warning `MANUFACTURING_REVISION_NOT_ACTIVE` and no planned order for that item.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A run over 2027-01-01 to 2027-03-31 creates 13 weekly buckets starting 2027-01-04.
- A run with omitted horizon defaults to 90 days and complete weekly buckets.
- A demand of 100.000000 EA for FG-100 in the week starting 2027-01-18 with projected stock 40.000000 EA and no open supply creates a planned order for 60.000000 EA pegged to that demand line.
- An open purchase order of 25.000000 EA due in the week starting 2027-01-11 reduces the net requirement in the week starting 2027-01-18 by 25.000000 EA.
- A make item with no active formula or BOM revision yields `MANUFACTURING_REVISION_NOT_ACTIVE` in `warningCodes`, 0 planned orders, and no exploded component demand.
- Open production order material demand nets quantities already reserved for that material exactly once: availability is already net of reservations, so the remaining-to-issue quantity enters demand only reduced by the reservation's remaining quantity.
**Source.** §8.1; §15.2; DEC-19

#### REQ-MFD-012 — A planning run is idempotent per horizon and run key

**Requirement.** The system shall make a planning run idempotent per horizon and run key, so that replaying the same pair creates no duplicate planned orders, and reject a run key reused with a different horizon with `MANUFACTURING_PLANNING_RUN_CONFLICT`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Replaying run key `MRP-2027-W01` over 2027-01-01 to 2027-03-31 twice leaves the planned-order count unchanged and returns the same run identifier.
- Reusing run key `MRP-2027-W01` with horizon 2027-04-01 to 2027-06-29 is rejected with `MANUFACTURING_PLANNING_RUN_CONFLICT` and creates 0 planned orders.
**Source.** §8.1; DEC-19; DEC-26

#### REQ-MFD-013 — Planning suggests purchases and creates planned orders

**Requirement.** The system shall create a planned order with action `produce` for each make-item shortage and action `purchase` for each buy-item shortage, without writing a purchase order, stock movement, or reservation. After saving a plan, Manufacturing shall submit buy-item planned orders to Procurement through `IPurchaseRequisitionSuggester` with deterministic plan/line idempotency keys, and Procurement shall create `Draft` requisitions carrying the pegged demand reference and 0 approval instances. If that call fails, the plan remains saved with `purchaseSuggestionStatus` `failed`, failure code, and message, and `POST /material-plans/{materialPlanId}/purchase-suggestions` retries idempotently. Manufacturing also publishes `PurchaseRequisitionSuggested` for reporting and webhooks.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A net requirement of 60.000000 EA of purchased item RM-10 creates 1 planned order with action `purchase`, creates 0 purchase orders, and publishes 1 `PurchaseRequisitionSuggested` event.
- A successful suggestion creates 1 `Draft` requisition carrying the pegged demand reference and 0 approval instances; retrying creates 0 additional requisitions.
- When the Procurement suggestion call fails, the saved plan keeps its planned orders and reports `purchaseSuggestionStatus` `failed`; a successful retry updates the status to `completed` with 0 duplicate requisitions.
- A net requirement of 60.000000 EA of made item FG-100 creates 1 planned order with action `produce` with the active definition revision references and writes 0 stock movements.
**Source.** §8.1; §13.2 rule 11; DEC-19

#### REQ-MFD-014 — Planned orders carry a demand peg and require an explicit decision

**Requirement.** The system shall store item, quantity, UOM, need date, pegged demand document, action `produce`, `purchase`, or `none`, status `planned`, `confirmed`, or `ignored`, and the active definition revision references for make items on every planned order, and require an explicit confirm or ignore decision from a planner before any planned order becomes a production order. Confirming a `produce` planned order shall create exactly 1 `Draft` production order with the pinned revision references and planned dates and mark the planned order `Confirmed`; ignoring shall mark it `Ignored`; both operations shall be idempotent.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A planned order reads back with item FG-100, quantity 60.000000 EA, UOM `EA`, need date 2027-01-18, pegged demand `SO-2027-000041`, action `produce`, status `planned`, and `definitionRevisionIds`.
- A planning run that creates 12 planned orders creates 0 production orders until a planner decides on them.
- Confirming one planned order creates exactly 1 production order in `Draft` with the planned order's definition revisions and planned dates and marks the planned order `Confirmed`; repeating the confirm returns the same production order id and creates 0 additional orders.
- Ignoring one planned order marks it `Ignored` and creates 0 production orders; repeating the ignore is idempotent.
- Confirming a `purchase` planned order is rejected with `MANUFACTURING_PLANNED_ORDER_ACTION_INVALID`.
**Source.** §8.1; DEC-19

#### REQ-MFD-015 — Planned, output, scrap, and loss quantities are separate and yield is computed

**Requirement.** The system shall store planned quantity, actual output, scrap quantity, and loss quantity as separate fields on a production order, start manually created production orders and confirmed planned orders in `Draft`, allow `POST /production-orders/{productionOrderId}/plan` to move `Draft` to `Planned`, require `Planned` before release to `Released`, and compute yield as actual output divided by planned quantity, rounded half-up to four decimals.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An order with planned 500.000000 EA, output 460.000000 EA, scrap 25.000000 EA, and loss 15.000000 EA reports yield `0.9200`.
- An order with planned quantity 0.000000 is rejected at creation with `MANUFACTURING_PLANNED_QUANTITY_INVALID`.
- A manually created production order starts in `Draft`; calling `/plan` moves it to `Planned`; `/release` then moves it to `Released`.
- Releasing a `Draft` order is rejected with `MANUFACTURING_ORDER_STATE_INVALID`.
- A production order create request returns `definitionRevisionIds` matching its selected formula revision or BOM and routing revisions.
- Output of 333.333333 EA against planned 1,000.000000 EA stores yield `0.3333`.
**Source.** §8.4; DEC-06; IV-MFG-02; IV-MFG-04

#### REQ-MFD-016 — Completion requires all output and all consumption

**Requirement.** The system shall reject completion while any output quantity is not received or any material requirement lacks a consumption record, with `MANUFACTURING_COMPLETION_INCOMPLETE`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An order with 40.000000 EA of planned output not yet recorded is rejected with `MANUFACTURING_COMPLETION_INCOMPLETE` and the status stays `In Progress`.
- An order with 2 of 3 material requirement lines consumed is rejected with `MANUFACTURING_COMPLETION_INCOMPLETE` and the response names the missing line.
- With all output received and all 3 lines consumed, completion sets the status to `Completed` and leaves 0 open lines.
**Source.** §8.5; IV-MFG-05

#### REQ-MFD-017 — Closing posts residual WIP to the variance account

**Requirement.** The system shall post the residual WIP value of a completed order to the variance account configured for its legal entity through the Accounting `PostOperationalEvent` contract, using the idempotency key `manufacturing:ProductionOrder:<orderId>:<version>`, store the returned posting reference on the order and on `ProductionCostFactsReady` and `ProductionOrderClosed`, and keep the order `Completed` with no posting reference when Accounting rejects.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Closing order PO-100 at version 7 with residual WIP 12,500.0000 USD posts 1 entry with a 12,500.0000 USD debit to the variance account and a 12,500.0000 USD credit to the WIP account.
- A retry of the close request for order PO-100 version 7 returns posting reference `MJ-2027-000123` and creates 0 additional entries.
- When Accounting rejects the posting with `ACCOUNTING_PERIOD_CLOSED`, the order stays `Completed`, no posting reference is stored, the failure is recorded for retry, and the close fails with `ACCOUNTING_PERIOD_CLOSED`.
**Source.** §8.7; §11.4; DEC-15; DEC-20; IV-ACC-06

#### REQ-MFD-018 — Production cost facts compose material, labor, machine, and overhead

**Requirement.** The system shall compute the WIP value of a production order as material consumed at the Inventory valuation plus labor and machine time valued at the recorded work-center rates plus an overhead percentage applied to that labor and machine cost.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An order with material 1,000.0000 USD, labor 200.0000 USD, machine 300.0000 USD, and overhead 10.0000 % reports WIP of 1,550.0000 USD.
- An order with labor 0.0000 USD and machine 0.0000 USD reports overhead of 0.0000 USD and WIP equal to its material value of 1,000.0000 USD.
- A report of 4.0000 labor hours at 50.00000000 USD per hour stores labor cost 200.0000 USD.
- A production report with nonzero labor, machine, or overhead posts its conversion cost to WIP under `manufacturing.wip_absorption` once with idempotency key `manufacturing:wip-absorption:<reportId>`.
**Source.** §8.7; DEC-20

#### REQ-MFD-019 — Rework is a child order with a new output lot

**Requirement.** The system shall create a rework order as a child that requires the parent production order and parent lot reference, accepts optional `operationSequences` as a non-empty subset of the parent's materialized operations with omitted defaulting to all, stores the selected sequences on the child, materializes only those operations at release, creates a material requirement for the parent lot, accepts creation without `outputLotId`, propagates the consumed parent-lot quantities into the child's output genealogy through Inventory, and records the child's new output lot as its `outputLotId` when the child output is reported.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A rework order created from parent PO-100 and parent lot LOT-FG-900 with no `outputLotId` stores the parent references, starts in `Draft`, and leaves `outputLotId` null.
- Consuming 10.000000 EA from parent lot LOT-FG-900 and reporting 10.000000 EA of child output records lot LOT-FG-901 as `outputLotId` and leaves LOT-FG-900 at 90.000000 EA.
- A rework order whose parent lot is not an output of the parent order is rejected with `MANUFACTURING_REWORK_LOT_INVALID`.
- A rework order carries a material requirement for the parent lot, and reporting its output sends the parent lot identifier into the Inventory output posting so the output-lot genealogy link records the parent-lot quantity.
- A rework order created with `operationSequences` `[20]` from a parent with operations 10, 20, and 30 stores only sequence 20 on the child; releasing the child materializes operation 20 alone. An empty list or unknown sequence is rejected with `PLATFORM_SETTING_VALUE_INVALID` and stores 0 child orders.
**Source.** §8.4; §15.5; IV-MFG-02

#### REQ-MFD-020 — Cancellation is permitted only before consumption and output

**Requirement.** The system shall permit cancellation only while the order has no consumption record and no output record, reject any other cancellation with `MANUFACTURING_CANCELLATION_NOT_PERMITTED`, and release every open reservation through Inventory on cancellation. Cancellation remains permitted from `OnHold` while no consumption or output has been recorded.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Cancelling a `Released` order with 0.000000 consumption and 0.000000 output sets the status to `Cancelled` and sends `ReleaseReservation` for its 3 open reservations.
- Cancelling an order with 1.000000 EA consumed is rejected with `MANUFACTURING_CANCELLATION_NOT_PERMITTED` and the status stays `In Progress`.
- Cancelling an `OnHold` order with no consumption or output succeeds and releases its open reservations.
- A cancellation whose reservation release fails rolls back and leaves 3 open reservations.
**Source.** §8.5; IV-WF-04

#### REQ-MFD-021 — Work-center rates and overhead are effective-dated and stored on reports

**Requirement.** The system shall store work-center rates and the overhead percentage as effective-dated configuration per legal entity and facility, and store on each production report the rate values that the report applied.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A work-center rate of 45.00000000 USD per hour effective 2027-01-01 applies to a report recorded on 2027-01-31, and the report stores 45.00000000.
- A new rate of 48.00000000 USD per hour effective 2027-02-01 applies to a report recorded on 2027-02-01, and the report stores 48.00000000.
- An overhead change from 8.0000 % to 10.0000 % effective 2027-03-01 leaves a report recorded on 2027-02-28 at 8.0000 %.
**Source.** §8.7; DEC-08; DEC-20

#### REQ-MFD-022 — Every order transition and production report publishes an event

**Requirement.** The system shall publish an integration event for every production-order state transition and every production report, carrying the event ID, tenant, legal entity, production order reference, and occurred-at timestamp in UTC.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Releasing order PO-100 publishes 1 `ProductionOrderReleased` event whose `event_id` is a UUID, `legal_entity_id` is set, `production_order_id` is PO-100, and `occurred_at` ends with `Z`.
- Recording 1 production report of 25.000000 EA publishes 1 `ProductionReportRecorded` event with the report reference and occurred-at UTC.
- Holding and resuming an order publish `ProductionOrderHeld` and `ProductionOrderResumed` once each with the order reference and version.
- A repeated release request for an already released order publishes 0 additional events.
**Source.** §14; DEC-30

#### REQ-MFD-023 — Hold and resume preserve order state and block execution

**Requirement.** The system shall allow `Released` or `InProgress` orders to move to `OnHold` with an optional stored hold reason and `OnHold` orders to resume to `InProgress`, using optimistic concurrency, auditing each transition, rejecting any other source status with `MANUFACTURING_ORDER_STATE_INVALID`, and rejecting reporting, material issue, and completion while `OnHold` with the same code.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Holding a `Released` order stores `OnHold`, the supplied hold reason, increments the version, writes an audit record, and publishes `ProductionOrderHeld`; reporting, material issue, and completion are then rejected with `MANUFACTURING_ORDER_STATE_INVALID`.
- Resuming that order stores `InProgress`, clears the hold reason, increments the version, writes an audit record, and publishes `ProductionOrderResumed`; reporting and completion are accepted again.
- Cancelling an `OnHold` order with no consumption or output succeeds and releases its open reservations.
- Holding a `Draft` order or resuming an `InProgress` order is rejected with `MANUFACTURING_ORDER_STATE_INVALID` and 0 state changes are written.
**Source.** §8.5; IV-WF-04

#### 30.5 Module invariants

- A released production order never changes its pinned formula, BOM, or routing revision; a new revision applies only to orders released after its activation.
- Consumption and output quantities are stored in the order's unit of measure with six decimal places.
- Scrap and loss exist only as records with a reason code and an operation reference; a quantity delta is never accepted as scrap.
- Production output is not held automatically for inspection; on-demand inspections do not block output posting, and any quality hold or release uses Inventory `ApplyDisposition`.
- No order closes while a material requirement lacks a consumption record or an output line is unreceived.
- The work-center rate and overhead percentage stored on a production report are the effective-dated values for that report's business date and never change after the report is stored.

#### 30.6 Published integration events

| Event or contract | Direction | Counterpart | Payload essential fields |
|---|---|---|---|
| `MaterialPlanCompleted` | Published | Reporting | eventId, tenantId, occurredAt, planId, legalEntityId, runKey, horizonStart, horizonEnd, bucketCount, plannedOrderCount, purchaseSuggestionCount, warningCodes, plannedOrders with plannedOrderId, itemId, quantity, uom, needDate, peggedDemandDocument, action, status, definitionRevisionIds |
| `ProductionOrderCreated` | Published | Reporting | eventId, tenantId, occurredAt, productionOrderId, orderNumber, legalEntityId, facilityId, outputItemId, plannedQuantity, uom, productionModel, definitionId, definitionRevisionId, revisionCode, definitionRevisionIds |
| `ProductionOrderPlanned` | Published | Reporting | eventId, tenantId, occurredAt, productionOrderId, orderNumber, legalEntityId, facilityId, outputItemId, plannedQuantity, uom, productionModel, definitionRevisionIds, version |
| `ProductionOrderReleased` | Published | Reporting | eventId, tenantId, legalEntityId, productionOrderId, itemId, plannedQuantity, uom, plannedStart, plannedFinish, definitionRevisionIds, materials with reservationId, occurredAt |
| `ProductionOrderCompleted` | Published | Reporting | eventId, tenantId, legalEntityId, productionOrderId, outputQuantity, scrapQuantity, lossQuantity, yield, uom, occurredAt |
| `ProductionOrderClosed` | Published | Reporting | eventId, tenantId, legalEntityId, productionOrderId, wipValue, varianceValue, currency, postingReference, occurredAt |
| `ProductionOrderCancelled` | Published | Reporting | eventId, tenantId, legalEntityId, productionOrderId, cancellationReason, releasedReservationIds, occurredAt |
| `ProductionOrderHeld` | Published | Reporting | eventId, tenantId, occurredAt, productionOrderId, orderNumber, legalEntityId, previousStatus, status, reason, version |
| `ProductionOrderResumed` | Published | Reporting | eventId, tenantId, occurredAt, productionOrderId, orderNumber, legalEntityId, previousStatus, status, version |
| `ProductionReportRecorded` | Published | Reporting | eventId, tenantId, legalEntityId, productionOrderId, reportId, operationSequence, startedQuantity, completedQuantity, rejectedQuantity, workCenterId, appliedRates, consumptions, outputs, scrap, occurredAt |
| `ProductionOutputRecorded` | Published | Quality; Reporting | eventId, tenantId, legalEntityId, productionOrderId, outputRecordId, itemId, lotId, serialId, quantity, uom, qualityStatus, occurredAt |
| `MaterialConsumed` | Published | Reporting | eventId, tenantId, legalEntityId, productionOrderId, consumptionId, itemId, lotId, quantity, uom, operationSequence, valuationAmount, currency, occurredAt |
| `ScrapRecorded` | Published | Reporting | eventId, tenantId, legalEntityId, productionOrderId, scrapId, itemId, quantity, uom, reasonCode, operationSequence, occurredAt |
| `PurchaseRequisitionSuggested` | Published | Reporting; webhook subscribers | eventId, tenantId, occurredAt, legalEntityId, materialPlanId, suggestionId, plannedOrderId, itemId, quantity, uom, needDate, sourceDemandReference, planningRunKey |
| `ProductionCostFactsReady` | Published | Reporting | eventId, tenantId, legalEntityId, productionOrderId, orderVersion, materialValue, laborValue, machineValue, overheadValue, wipValue, currency, postingReference, occurredAt |

#### 30.7 Consumed contracts and events

| Contract | Counterpart | Purpose |
|---|---|---|
| `ISalesDemandReader` | Sales | Read confirmed and partially delivered sales order lines with required dates and pegged order references for material planning. |
| `IProcurementSupplyReader` | Procurement | Read open purchase order lines in `Issued` or `PartiallyReceived` status with remaining quantities and promised dates for material planning. |
| `IStockAvailabilityReader` | Inventory | Read available stock by legal entity and item for projected stock in material planning. |
| `IPurchaseRequisitionSuggester` | Procurement | Submit buy-item planned orders with deterministic plan/line idempotency keys and create `Draft` requisitions with pegged demand references and 0 approval instances. |
| `RequestReservation` | Inventory | Reserve component stock for a released order and return reservation identifiers. |
| `RequestMaterialIssue` | Inventory | Issue components to the order and return stock movement references. |
| `PostProductionOutput` | Inventory | Receive output into a warehouse location with lot, serial, and quality status, and return stock movement references. |
| `ReleaseReservation` | Inventory | Release open reservations when an order is cancelled or a requirement is withdrawn. |
| `RequiresInspection` | Quality | Determine whether a receipt source automatically requires inspection; returns false for production output and inactive plans. |
| `ApplyDisposition` | Quality | Read the disposition decision that releases or rejects output held for inspection before the order proceeds to completion. |
| `PostOperationalEvent` | Accounting | Post production cost facts and the residual WIP variance inside the source transaction with the order-version idempotency key. |
| `GetItem` | Master Data | Resolve item type, tracking policy, base UOM, and item status for requirement generation and output recording. |
| `ConvertQuantity` | Master Data | Convert a quantity between the item, component, and order UOMs used by requirements, consumption, and output. |
## 31. Sales

Sales owns commercial commitments: quotations, sales orders, price determination, credit evaluation against Accounting receivables exposure, reservation and delivery requests placed with Inventory, customer invoice requests placed with Accounting, and sales returns. It stores no stock quantity and no receivable balance of its own; every quantity it displays is a projection of Inventory postings and every monetary commitment is a reference to an Accounting posting.

#### 31.1 Purpose and scope

This clause specifies the commercial order-to-cash commitments of the platform, from quotation to customer invoice request, including sales returns authorized against delivered goods. Pricing, discount authority, credit control, reservation sequencing, and delivery quantity control are owned here.

Stock on hand, stock status, and lot identity remain Inventory facts per §6.2 and DEC-11; receivables, credit exposure, tax computation, and invoices remain Accounting facts per §11. Sales asks those modules through the contracts in §31.7 and reacts to their events in §31.6. Sales never writes stock, never posts a journal entry, and never authorizes a financial document on Accounting's behalf.

#### 31.2 Actors

| Actor | Description |
| --- | --- |
| Sales representative | Creates and maintains quotations and sales orders for assigned customers within the scope of their role assignment. |
| Sales manager | Holds `sales.discount.override` and `sales.credit.override` for the legal entities in scope; approves above-maximum discounts and credit-blocked confirmations. |
| Credit controller | Holds the override permission for credit decisions and answers blocked confirmations; reads exposure from Accounting through Sales. |
| Warehouse operator | Confirms delivery requests handed to Inventory and executes the physical issue; acts as the Inventory actor, not a Sales actor. |
| Quality manager | Applies the disposition that releases or rejects returned goods held in `quality_hold`; acts through Quality under DEC-13. |
| Financial controller | Reviews invoiced quantities and amounts returned from the Accounting customer-invoice contract; performs no Sales write. |
| Inventory module | System actor evaluating eligibility, reserving, releasing, and posting goods issue on request. |
| Accounting module | System actor answering `GetCreditExposure` and issuing customer invoices through `RequestInvoice`. |
| Master Data module | System actor supplying items, business partners, price lists, payment terms, and tax registrations. |
| Quality module | System actor answering `RequiresInspection` and applying dispositions to returned stock. |

#### 31.3 Use cases

#### UC-SLS-01 — Create a quotation

**Primary actor.** Sales representative
**Trigger.** A customer requests prices for a set of items and quantities.
**Preconditions.**
- The customer is active in the legal entity and the representative is authorized for that legal entity and customer.
- Each requested item has an active price list entry or item base sales price, unless the line supplies an explicit `unitPrice`.

**Main flow.**
1. The representative selects the customer, the legal entity, the quotation date, and the requested delivery date.
2. The representative adds item lines with quantity, unit of measure, and optional requested discount percentage.
3. The system resolves the item's base unit of measure, converts quantity and unit price to it, and rejects an invalid conversion with `MASTERDATA_CONVERSION_NOT_FOUND` or `SALES_QUANTITY_INVALID` and a price outside the legal entity base currency with `ACCOUNTING_CURRENCY_UNSUPPORTED`.
4. For each line, an explicit `unitPrice` is stored with source `manual`; when `unitPrice` is omitted the system resolves the price through `IPriceResolver.ResolveSales` for the customer, item, quotation date, and base unit, falls back from the customer price list to the item base sales price, stores `priceSource` and `priceReferenceId`, and rejects missing item settings with `MASTERDATA_ITEM_SETTINGS_MISSING` or a missing price with `SALES_PRICE_NOT_FOUND`.
5. The system computes line amounts and the quotation total in the legal entity base currency.
6. The system sets the validity end date from the configured validity period and stores the quotation in status `Draft`.
7. The representative issues the draft through `POST /api/v1/quotations/{quotationId}/issue`, which validates a non-zero validity period and at least one priced line, moves the quotation to `Confirmed`, increments its version, and writes the audit and outbox records in the same transaction.
8. When the customer accepts a `Confirmed` quotation, the system records the acceptance and publishes `QuotationAccepted` with the quotation reference, customer, total amount, and currency; acceptance of a draft quotation is rejected with `SALES_QUOTATION_TRANSITION_INVALID`.

**Alternate flows.**
- 3a. No price list entry and no base price exist for a line: the line is rejected with `SALES_PRICE_NOT_FOUND` and the quotation cannot be submitted.
- 3a. The line unit of measure has no conversion to the item base unit: the line is rejected with `MASTERDATA_CONVERSION_NOT_FOUND`.
- 3b. The converted quantity is not greater than zero: the line is rejected with `SALES_QUANTITY_INVALID`.
- 3c. The requested discount exceeds the configured maximum percentage and the representative lacks `sales.discount.override`: the line is rejected until the discount is reduced or a manager applies the override with a reason.
- 4a. A line omits `unitPrice` and the item has no company settings in the legal entity: creation is rejected with `MASTERDATA_ITEM_SETTINGS_MISSING`.
- 6a. The configured validity period is 0: the quotation remains `Draft`; issuing it is rejected with `SALES_QUOTATION_EXPIRED`.
- 7a. No line carries a price greater than zero: issuing the quotation is rejected with `SALES_PRICE_NOT_FOUND`.
- 7b. A quotation already in `Confirmed` remains reachable: issuing it again is idempotent, while issuing an `Accepted` quotation is rejected with `SALES_QUOTATION_TRANSITION_INVALID`.
- 8a. Acceptance is attempted on a `Draft` quotation: it is rejected with `SALES_QUOTATION_TRANSITION_INVALID` and the quotation remains `Draft`.

**Postconditions.**
- A quotation exists with status `Draft`, `Confirmed`, or `Accepted`, each line carrying its price, price source, price reference, currency, and unit of measure.

**Requirements.** REQ-SLS-002, REQ-SLS-003, REQ-SLS-014, REQ-SLS-015

#### UC-SLS-02 — Confirm a sales order

**Primary actor.** Sales representative
**Trigger.** A customer accepts a quotation or places a direct order.
**Preconditions.**
- The order exists in status `Draft` and every line has a resolved price.
- The representative is authorized for the order's legal entity.
- The actor holds `sales.order.manage` at the order's legal entity; `sales.credit.override` alone does not authorize confirmation.

**Main flow.**
1. The representative opens the draft order, optionally converted from an accepted quotation. A quotation-derived order derives every line price from the accepted quotation, rejects order-line discounts with `SALES_DISCOUNT_INVALID`, and validates total parity with `SALES_QUOTATION_MISMATCH`; a manual order resolves omitted unit prices through `IPriceResolver.ResolveSales` or keeps explicit `manual` prices.
2. The representative submits the order for confirmation, optionally supplying `overrideReason` of at most 500 characters.
3. The system requires `sales.order.manage` at the order's legal entity for every confirmation, reads `GetItem` and `GetBusinessPartner`, and validates that each line's item has company settings in the order's legal entity and that the customer is active in that entity.
4. The system runs the credit check against Accounting exposure including open confirmed sales-order commitments and consults `sales.credit.override` only when that check blocks the order.
5. The system applies the confirmed state to the order, stores the price source and reference, currency, quantity, and base unit of measure per line, stores the override actor and reason when a blocked confirmation is overridden, and publishes `SalesOrderConfirmed`.
6. The system presents the confirmed order with its order number from the document series.

**Alternate flows.**
- 1a. The order's source quotation passed its validity end date: confirmation is rejected with `SALES_QUOTATION_EXPIRED`.
- 3a. A line's item has no company settings in the legal entity, or the customer is inactive: confirmation is rejected with `SALES_CUSTOMER_INELIGIBLE` and the order stays `Draft`.
- 4a. Accounting reports exposure above the limit, including a configured zero limit with positive exposure: confirmation is blocked with `SALES_CREDIT_BLOCKED` unless the caller holds `sales.credit.override` and supplies a non-empty `overrideReason` on the confirmation request; a missing or empty reason on a blocked confirmation rejects with `SALES_CREDIT_BLOCKED`, and an override reason longer than 500 characters is rejected with `PLATFORM_SETTING_VALUE_INVALID`. An actor without `sales.order.manage` is rejected with `PLATFORM_PERMISSION_DENIED` for both blocked and non-blocked orders even when holding `sales.credit.override` or supplying a reason.

**Postconditions.**
- The order is `Confirmed`, `SalesOrderConfirmed` is published in the same transaction, and the order's line prices are frozen against later catalogue changes.

**Requirements.** REQ-SLS-001, REQ-SLS-004, REQ-SLS-013, REQ-SLS-014, REQ-SLS-015, REQ-SLS-016

#### UC-SLS-03 — Run the credit check at confirmation

**Primary actor.** Credit controller
**Trigger.** Order confirmation requires a credit decision.
**Preconditions.**
- The order is `Draft` and the customer holds a credit limit for the legal entity.
- Accounting is reachable for the synchronous contract.

**Main flow.**
1. The system calls Accounting `GetCreditExposure(customerId, legalEntityId)` with the correlation identifier of the confirmation attempt.
2. Accounting returns net Accounts Receivable exposure plus open confirmed sales-order commitments obtained through `ISalesOrderCommitmentReader`.
3. The system compares exposure plus the candidate order total against the customer's credit limit for that legal entity, treating a configured limit of 0 as zero rather than unlimited.
4. The system records the exposure value, the limit, the comparison result, and the observation timestamp on the confirmation attempt.
5. The system permits confirmation when exposure plus the order total is at or below the limit.

**Alternate flows.**
- 1a. Accounting is unavailable or returns an error: confirmation is blocked with `SALES_CREDIT_CHECK_UNAVAILABLE` and no cached exposure is used.
- 3a. Exposure plus the order total exceeds the limit, or the limit is 0 and exposure plus the order total is positive: confirmation is blocked with `SALES_CREDIT_BLOCKED`.
- 3b. Exposure exceeds the limit and the caller holds `sales.credit.override`: the caller supplies a non-empty `overrideReason` on the confirmation request and confirmation proceeds, with the reason and actor stored on the order; without the permission or a reason, confirmation remains blocked.

**Postconditions.**
- The confirmation attempt carries the exposure observation, the limit, the outcome, and, when overridden, the override permission holder and reason.

**Requirements.** REQ-SLS-004, REQ-SLS-005

#### UC-SLS-04 — Reserve stock and evaluate availability

**Primary actor.** Sales representative
**Trigger.** A confirmed order requires stock commitment before delivery.
**Preconditions.**
- The order is `Confirmed`, `PartiallyReserved`, `Reserved`, or `PartiallyDelivered` and each line carries an item, quantity, warehouse, and required date.
- The warehouse belongs to the order's legal entity.

**Main flow.**
1. The representative requests reservation for the order lines, optionally grouped by required date and supplying per-line storage location, `lotId`, and `serialId` for tracked lines.
2. The system recomputes each line's reserved and backorder quantities from Inventory `GetActiveByDemand` before reserving so expired or externally released reservations cannot remain in the local projection.
3. The system validates lot and serial applicability and requires a lot or serial for tracked items (serial quantity exactly one), calls Inventory `GetAvailability` for each unreserved line stock key to obtain the eligible available quantity, and calls Inventory `RequestReservation` with the storage location, lot, and serial identifiers for the quantity each line is able to cover, recording the returned reservation references.
4. The system reports each line as fully or partially reserved and records the uncovered quantity as backorder on the line.
5. The system keeps the order in status `Confirmed` or moves it to `PartiallyReserved` or `Reserved` when reservations cover part or all of the ordered quantity; a `PartiallyDelivered` order remains `PartiallyDelivered` while its remaining backorder is reserved.

**Alternate flows.**
- 1a. The order is not `Confirmed`, `PartiallyReserved`, `Reserved`, or `PartiallyDelivered`: the reservation request is rejected with `SALES_ORDER_TRANSITION_INVALID`.
- 2a. A reservation expired and was released by Inventory, or was released outside Sales: its row is dropped from the order projection, reserved quantity decreases, and backorder increases before the reservation attempt proceeds.
- 3a. Inventory reports insufficient eligible available quantity for a line: the reservation for that line is partial or absent and the shortfall becomes backorder without changing the order's lifecycle state beyond the reservation projection.
- 3b. Inventory returns `INVENTORY_CONCURRENCY_CONFLICT`: the system retries the reservation once and, on a second conflict, reports the line as unreserved with the conflict code.
- 3c. A serial- or lot-tracked line omits its tracking identifier or supplies one that is not applicable, belongs to another item, or does not match the reservation: the request is rejected with the corresponding Inventory `INVENTORY_LOT_*` or `INVENTORY_SERIAL_*` problem code and no reservation is created for the line.

**Postconditions.**
- Reservation references exist per line for the reserved quantity, backorder quantity is recorded per line, and the order's reservation projection matches the active Inventory reservations returned by `GetActiveByDemand`.

**Requirements.** REQ-SLS-006, REQ-SLS-001

#### UC-SLS-05 — Create a delivery request and confirm partial delivery

**Primary actor.** Sales representative
**Trigger.** The required date arrives or the customer requests shipment for reserved quantity.
**Preconditions.**
- The order is `Confirmed`, `PartiallyReserved`, `Reserved`, or `PartiallyDelivered` and at least one line holds a reservation for the quantity being shipped.
- The representative is authorized for the order's legal entity.

**Main flow.**
1. The representative selects the order, the delivery warehouse, the requested ship date, and only the lines to ship, omitting blank or zero lines and requiring at least one positive line; the form shows reserved, remaining, and requested quantities and selects the active reservation lot or eligible serial for tracked lines.
2. The system recomputes the line reservation projection from Inventory `GetActiveByDemand`, validates each requested quantity against the line's active reserved quantity minus the quantities already held by open delivery requests for that line, and requires the matching `lotId` or `serialId` on tracked delivery lines with serial quantity exactly one.
3. The system creates a delivery request storing each line's `lotId` and `serialId`, publishes `DeliveryRequested`, and calls Inventory `RequestDelivery` with the validated quantities, storage location, lot, and serial identifiers.
4. The warehouse operator executes the physical issue in Inventory citing the open reservation identifiers for the issued quantities. Inventory consumes each cited reservation in the issue transaction and refreshes the order projection from active reservations. On confirmation, the system attempts the customer invoice and stores a failed invoice request when Accounting rejects or cannot be reached.
5. The system increases the delivered quantity of each line from the accepted quantity returned by the Inventory issue posting result, not from the requested quantity, and recomputes the line's backorder quantity from the refreshed active reservations.
6. The system sets the order status to `PartiallyDelivered` or `Delivered` based on the delivered quantity, leaves remaining quantity as open when partial, and allows the remaining backorder to be reserved and delivered afterward.

**Alternate flows.**
- 2a. A requested quantity exceeds the active reserved quantity minus open delivery request quantities for its line: the delivery request is rejected with `SALES_DELIVERY_EXCEEDS_RESERVATION` and no request is created.
- 4a. Inventory rejects the issue for insufficient on-hand or available quantity: nothing posts, the delivery request stays open, and the line's reserved quantity is unchanged.
- 4b. The invoice attempt fails during confirmation: the delivery confirms with HTTP 200, the customer invoice request was already stored in `Requested` before Accounting was called, it becomes `Failed` with `failureCode`, invoiced quantity is not incremented, and a fresh HTTP idempotency key retries the same stored Accounting idempotency key.
- 4d. An already confirmed delivery is confirmed again while its single invoice request is still `Requested`: the system resumes the Accounting attempt with the stored idempotency key, preserves the one request per delivery, and never duplicates an invoice.
- 4c. A cited reservation is released, expired, mismatched, or has insufficient open quantity: Inventory rejects the issue with `INVENTORY_RESERVATION_NOT_OPEN` or `INVENTORY_RESERVATION_EXCEEDS_OPEN`, nothing posts, and the delivery request stays open.
- 5a. A `GoodsIssuePosted` event arrives twice for the same event ID: the duplicate is discarded without changing delivered quantity.

**Postconditions.**
- A delivery request exists with its source order reference, delivered quantity reflects only posted Inventory issues, cited reservations are consumed in Inventory, and the order status matches the delivered quantity.

**Requirements.** REQ-SLS-007, REQ-SLS-008, REQ-SLS-001, REQ-SLS-016

#### UC-SLS-06 — Request a customer invoice

**Primary actor.** Sales representative
**Trigger.** Inventory posts a goods issue for a delivery.
**Preconditions.**
- A delivery request exists with a posted goods issue for part or all of its quantity.
- The order's customer tax registration and payment terms are resolvable for the legal entity.

**Main flow.**
1. The system identifies the confirmed delivery and its order lines after Inventory posts the goods issue.
2. The system persists or updates one `CustomerInvoiceRequest` in `Requested` status carrying the delivery identifier, order, customer, legal entity, currency, payment terms code, tax registration, delivered quantities, frozen line prices, and its Accounting idempotency key, and commits before calling Accounting.
3. The system calls Accounting `RequestInvoice` with the delivery identifier, payment terms code, tax registration, currency, and delivered lines; a retry of the same request reuses the stored idempotency key.
4. On success Accounting posts or returns the existing invoice, and the system sets the request to `Posted` with the invoice number and net, tax, and total amounts, publishes `CustomerInvoiceRequested`, and updates each order line's invoiced quantity and amount from the Accounting result.
5. On failure the system sets the request to `Failed` with the problem code, leaves order invoiced quantities and amounts unchanged, and keeps the delivery and goods issue valid.
6. The system sets the order status from the delivered and invoiced projections: `PartiallyDelivered`, `Delivered`, `PartiallyInvoiced`, `Invoiced`, or `Completed` only when every line has delivered and invoiced quantities equal to ordered quantity with nothing cancelled.

**Alternate flows.**
- 2a. An invoice request already exists for the delivery identifier and is `Posted`: no second Accounting call is made and the existing request is returned with HTTP 200.
- 2b. An invoice request already exists in `Failed` or `Requested`: a retry from the Invoices panel or with a fresh HTTP idempotency key updates and re-persists it in `Requested` before calling Accounting with the same stored Accounting idempotency key; both `Requested` and `Failed` requests are retryable.
- 3a. Accounting rejects the request with a problem code or is unavailable: the request is stored as `Failed` with that code (or `SALES_INVOICE_UNAVAILABLE`), and invoiced quantity is not incremented.
- 3b. A line has no sales or default tax code: the request is persisted and marked `Failed` with `SALES_TAX_CODE_MISSING` without incrementing invoiced quantity.
- 4a. A partial delivery has occurred: the invoice request carries exactly the delivered quantity and the order becomes `PartiallyInvoiced`.
- 4b. A partial invoice does not complete the order; `Completed` is reachable only after every line matches ordered delivered and invoiced quantity.

**Postconditions.**
- Exactly one invoice request exists per delivery identifier, its status is `Requested` before Accounting is called and `Posted` or `Failed` afterward, and order invoiced quantity and amount change only for a `Posted` Accounting result.

**Requirements.** REQ-SLS-008, REQ-SLS-009

#### UC-SLS-07 — Authorize and receive a sales return

**Primary actor.** Sales manager
**Trigger.** A customer returns delivered goods.
**Preconditions.**
- A delivery exists for the customer with posted goods issue and a delivered quantity.
- The manager is authorized for the order's legal entity.

**Main flow.**
1. The manager selects the original delivery and only the lines to return with the return quantity, lot or serial selection, and reason, omitting blank or zero lines and requiring at least one positive line. Only confirmed deliveries with quantity still returnable are offered, and each line shows its delivered, already returned (including draft returns), and returnable quantity plus the delivered serial number when serial-tracked.
2. The system validates each return quantity against the delivered quantity minus already returned quantity, requires the matching delivered `lotId` or `serialId` on tracked lines with serial quantity exactly one, and rejects mismatched or missing tracking identifiers with the corresponding Inventory `INVENTORY_LOT_*` or `INVENTORY_SERIAL_*` code.
3. The system creates a sales return authorization referencing the original delivery, its returned quantities, and each line's `lotId` and `serialId`.
4. The system calls Inventory `RequestReturnReceipt` for the authorized quantities with movement lines carrying the lot or serial identifiers and the original delivery-lot consumptions.
5. Inventory posts the return receipt, records `quality_hold` when Quality requires inspection for the item and source and `available` otherwise, opens a held inspection automatically, writes the returned-lot genealogy link to the original delivery lot, and returns each line's stock status and Quality disposition reference.
6. Sales stores the returned stock status and disposition reference on the return and its lines. When the stock is `quality_hold` and the lot remains held, return detail and list show `awaiting Quality disposition`; return detail reads the current lot status from Inventory `GetLotContext`.
7. Sales credits the customer only through Accounting `CreditReturn` for the returned quantity against a posted invoice, reducing the invoice open amount and linking the credit note to the return. When no posted invoice exists, the return completes without a credit note. The system publishes `SalesReturnAuthorized` with the stock posting, returned stock status, disposition reference, and credit reference.

**Alternate flows.**
- 2a. A return quantity exceeds delivered quantity minus already returned quantity: the return is rejected with `SALES_RETURN_EXCEEDS_DELIVERED`.
- 2b. The return references no delivery: the return is rejected with `SALES_RETURN_DELIVERY_REQUIRED`.
- 5a. Quality disposition rejects the returned quantity: the stock moves to `blocked` or `scrap` per DEC-12 and the return records the disposition reference; once the lot is released for return detail, it is no longer awaiting Quality disposition.
- 7a. The credit note would exceed the invoice gross amount less the amount already credited: the return still completes and no credit note is posted.

**Postconditions.**
- A return authorization exists with a reference to the original delivery, Inventory holds the returned quantity in `quality_hold` when inspection is required and in `available` otherwise, the return stores the returned stock status and disposition reference, and no Sales path writes stock directly.
- Return detail shows the current lot status through `GetLotContext` and exposes `awaiting Quality disposition` while returned stock is held.
- When a posted invoice exists, the return carries the credit note identifier and number, and the invoice open amount reflects the credited quantity.

**Requirements.** REQ-SLS-011, REQ-SLS-012, REQ-SLS-016

#### UC-SLS-08 — Cancel a sales order

**Primary actor.** Sales manager
**Trigger.** The customer withdraws the order or the order is no longer to be fulfilled.
**Preconditions.**
- The order exists in `Draft`, `Confirmed`, `PartiallyReserved`, or `Reserved`.
- The manager is authorized for the order's legal entity.

**Main flow.**
1. The manager selects the order and states the cancellation reason.
2. The system validates that the order has no posted goods issue.
3. The system calls Inventory `ReleaseReservation` for every open reservation of the order.
4. The system sets the order status to `Cancelled` and stores the reason, actor, and timestamp.
5. The system publishes `SalesOrderCancelled` in the same transaction as the state change.

**Alternate flows.**
- 2a. The order has at least one posted goods issue: cancellation is rejected with HTTP 409 `SALES_ORDER_HAS_DELIVERIES` and the order keeps its current state.
- 3a. Inventory reports a reservation already consumed by a delivery: the release covers only the remaining open reservations and the response reports the consumed references.

**Postconditions.**
- The order is `Cancelled`, no open reservation remains with Inventory for the order, and `SalesOrderCancelled` is published once.

**Requirements.** REQ-SLS-010, REQ-SLS-001, REQ-SLS-016

#### 31.4 Functional requirements

#### REQ-SLS-001 — Sales order state transitions follow the permitted set

**Requirement.** The system shall reject a sales order status transition that is not permitted by the lifecycle defined in §9.2.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A transition from `Delivered` to `Draft` is rejected with `SALES_ORDER_TRANSITION_INVALID` and the stored status remains `Delivered`.
- A transition from `Reserved` to `PartiallyDelivered` after a posted goods issue succeeds and stores `PartiallyDelivered`.
- An unknown target status is rejected with `SALES_ORDER_TRANSITION_INVALID` without writing an audit record of a status change.
**Source.** §9.2; DEC-12; IV-WF-01

#### REQ-SLS-002 — Price resolution uses the price list before the item base price

**Requirement.** The system shall normalize each quotation and sales order line quantity and unit price to the item's base unit of measure, reject invalid conversions with `MASTERDATA_CONVERSION_NOT_FOUND` or `SALES_QUANTITY_INVALID`, require prices in the legal entity base currency or reject with `ACCOUNTING_CURRENCY_UNSUPPORTED`, resolve omitted quotation and manual order line prices through `IPriceResolver.ResolveSales` from the price list entry for the customer, item, and document date before falling back to the item base sales price, store `priceSource` and `priceReferenceId`, treat an explicit unit price as source `manual` with no reference, and reject missing item settings with `MASTERDATA_ITEM_SETTINGS_MISSING` or a missing price with `SALES_PRICE_NOT_FOUND`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With a price list entry of 12.5000 effective on the order date, a quotation or manual order line omitting `unitPrice` for quantity 4 stores unit price 12.5000, source `price_list`, and that entry's identifier as `priceReferenceId`.
- With no price list entry and an item base price of 9.7500, the line stores 9.7500, source `item_base`, and the item company settings identifier as `priceReferenceId`.
- A line supplying an explicit unit price stores source `manual` and no reference identifier; a quotation-derived order line always derives its unit price from the accepted quotation line instead of using the request price.
- With neither source present, a line omitting `unitPrice` is rejected with `SALES_PRICE_NOT_FOUND` and no line row is written; when the item has no company settings, the line is rejected with `MASTERDATA_ITEM_SETTINGS_MISSING`.
- A line in a unit with no conversion to the item base unit is rejected with `MASTERDATA_CONVERSION_NOT_FOUND`; a price in USD for a EUR legal entity is rejected with `ACCOUNTING_CURRENCY_UNSUPPORTED`.
**Source.** §9.2; DEC-06; UC-SLS-01

#### REQ-SLS-003 — Discounts above the maximum require an override and store the applied maximum

**Requirement.** The system shall reject a line discount above the configured maximum percentage unless the actor holds `sales.discount.override` and records a reason, and shall expose each quotation and sales-order line's `priceSource`, `priceReferenceId`, `discountPercent`, `appliedMaxDiscountPercent`, `discountOverrideActorId`, and `discountOverrideReason` in its view.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With a configured maximum of 5.00 percent, a line discount of 5.01 percent by an actor without the permission is rejected and the line keeps no discount value.
- The same discount with the permission and a reason of at least 1 character is accepted and stores the actor identifier and the reason.
- A quotation-derived order line supplying any discount percentage is rejected with `SALES_DISCOUNT_INVALID` even when the caller holds `sales.discount.override`.
- Every accepted line stores the maximum percentage that was in force at acceptance, so a later configuration change to 3.00 percent leaves the stored 5.00 percent unchanged.
**Source.** §9.2; DEC-03; DEC-25

#### REQ-SLS-004 — Credit exposure above the limit blocks order confirmation

**Requirement.** The system shall require `sales.order.manage` at the order's legal entity to confirm any sales order, shall block confirmation when the customer's net Accounts Receivable exposure plus open confirmed sales-order commitments plus the order total exceeds the credit limit for the legal entity, treating a configured limit of 0 as zero and never falling back to unlimited exposure, and shall consult `sales.credit.override` only when that check blocks the order, allowing the blocked confirmation only when the caller holds `sales.credit.override` and supplies a non-empty `overrideReason` of at most 500 characters and storing the override actor identifier and reason on the order.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With exposure 10,000.0000 and a limit of 10,000.0000, a confirmation totaling 0.0001 is blocked with `SALES_CREDIT_BLOCKED` and the order stays `Draft`.
- With a configured limit of 0 and any positive exposure plus order total, confirmation is blocked with `SALES_CREDIT_BLOCKED` rather than treated as unlimited.
- With the same exposure and limit, a confirmation of exactly 10,000.0000 minus the order total succeeds and stores the observed exposure and limit.
- A blocked confirmation performed by an actor holding `sales.credit.override` with an `overrideReason` of at least 1 character succeeds and stores the override actor identifier and reason on the order; an omitted, empty, or overlong reason keeps the order `Draft`, and an actor without `sales.credit.override` is blocked even when supplying a reason.
**Source.** §9.3; DEC-21; IV-ACC-04

#### REQ-SLS-005 — An unavailable credit check blocks confirmation without cached exposure

**Requirement.** The system shall block sales order confirmation with `SALES_CREDIT_CHECK_UNAVAILABLE` when Accounting does not answer the `GetCreditExposure` contract.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- When `GetCreditExposure` times out after 5 seconds, confirmation is blocked with `SALES_CREDIT_CHECK_UNAVAILABLE` and the order stays `Draft`.
- When `GetCreditExposure` returns a server error, confirmation is blocked with `SALES_CREDIT_CHECK_UNAVAILABLE` even though a previous successful exposure value of 1,000.0000 is stored on the customer.
- A confirmation attempted by an actor holding `sales.credit.override` returns HTTP 503 with `SALES_CREDIT_CHECK_UNAVAILABLE` and the order stays `Draft`.
**Source.** §9.3; §11.4; DEC-15

#### REQ-SLS-006 — Partial reservation is accepted and reported as backorder

**Requirement.** The system shall accept a partial reservation for a sales order line, record the unreserved quantity as backorder on that line, and keep the order lifecycle state unchanged by the backorder. Reservations are allowed for `Confirmed`, `PartiallyReserved`, `Reserved`, and `PartiallyDelivered` orders, and the remaining backorder after a partial delivery may be reserved. Before reserving, delivering, or rendering order detail, the system shall recompute each line's reserved and backorder quantities from Inventory `GetActiveByDemand` so an expired or externally released reservation cannot leave a stale local reserved quantity.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An order line of 100.000000 with eligible available quantity 60.000000 records 60.000000 reserved, 40.000000 backorder, and the order status becomes `PartiallyReserved` without changing the ordered quantity.
- An order line of 100.000000 with eligible available quantity 0.000000 records 0.000000 reserved and 100.000000 backorder while the order stays `Confirmed`.
- A second reservation attempt after backorder exists requests only the backorder quantity and never exceeds 40.000000 for the prior example.
- After an open reservation expires and the Inventory expiry job releases it with reason `expired`, rendering the order detail, reserving, or delivering recomputes the line from `GetActiveByDemand`: reserved becomes 0.000000 and backorder restores to the uncovered quantity.
- After part of an order is delivered, the order status is `PartiallyDelivered`; reserving the remaining backorder succeeds, keeps status `PartiallyDelivered`, and updates reserved and backorder from the new active reservations.
**Source.** §6.4; DEC-11; DEC-12; IV-INV-03

#### REQ-SLS-007 — Delivery quantity never exceeds the reserved quantity

**Requirement.** The system shall reject a delivery request whose line quantity exceeds the line's active reserved quantity minus quantities already held by open delivery requests, while accepting delivered quantity only from the Inventory issue result. Delivery confirmation shall issue stock through Inventory citing the open reservation identifier for each issued quantity so Inventory consumes the reservation in the posting transaction, update each order line's delivered and backorder quantities from the accepted quantities returned by that Inventory issue result rather than the requested quantities, and refresh the line's reserved projection from active reservations afterward.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A line with 60.000000 reserved and a delivery request of 60.000001 is rejected with `SALES_DELIVERY_EXCEEDS_RESERVATION` and no delivery request row is written.
- A delivery request of exactly 60.000000 is accepted and the line's delivered quantity stays 0.000000 until the Inventory issue posting is accepted.
- With 60.000000 reserved and 20.000000 already covered by open delivery requests, a new request of 40.000001 is rejected with `SALES_DELIVERY_EXCEEDS_RESERVATION` and 40.000000 is accepted.
- Confirming the delivery of 40.000000 cites the open reservation on the issue line; Inventory consumes 40.000000, the reservation's remaining quantity falls to 20.000000, and the line reports delivered 40.000000 and reserved 20.000000.
- After the remaining 20.000000 is delivered, the reservation has consumed quantity 60.000000, remaining 0.000000, and active demand rows exclude it.
- When Inventory accepts less than the requested delivery quantity, the order line's delivered quantity increases by the accepted quantity only and the uncovered remainder stays as backorder.
**Source.** §6.4; §9.2; DEC-12; DEC-14; IV-INV-01

#### REQ-SLS-008 — Each goods issue produces exactly one idempotent invoice request

**Requirement.** The system shall persist one customer invoice request per delivery in `Requested` before calling Accounting, set it to `Posted` with the returned invoice number and net, tax, and total amounts or `Failed` with the problem code, reuse the stored Accounting idempotency key when retrying an existing `Failed` or `Requested` request, pass delivery identifier, currency, payment terms code, and tax registration to Accounting, and never increment invoiced quantity or amount on failure.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A confirmed delivery or `GoodsIssuePosted` event for delivery `D-000123` creates one invoice request storing delivery identifier `D-000123`, the posted quantity, payment terms code, tax registration, currency, and an Accounting idempotency key before Accounting is called.
- A replayed request with the same HTTP idempotency key creates no second invoice request and returns the existing request reference with status 200.
- A remainder goods issue of 20.000000 for the same order creates a second request keyed by its own delivery identifier, and the first request keeps quantity 40.000000.
- When Accounting rejects or times out, the request is `Failed` with the problem code (or `SALES_INVOICE_UNAVAILABLE`), order invoiced quantity and amount stay unchanged, and a fresh HTTP idempotency key retries the same stored Accounting idempotency key and returns HTTP 200 once posted; a posted request returns HTTP 200 without a second Accounting call.
**Source.** §9.2; DEC-15; DEC-30

#### REQ-SLS-009 — Invoiced quantity and amount come only from Accounting

**Requirement.** The system shall update a sales order line's invoiced quantity and amount only from the Accounting customer invoice result, supporting `PartiallyInvoiced`, `Invoiced`, and `Completed` transitions, where `Completed` is set only when every line has delivered and invoiced quantity equal to ordered quantity with nothing cancelled.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- After Accounting posts 40.000000 of a 100.000000 delivered quantity, the line's invoiced quantity is 40.000000 and its status becomes `PartiallyInvoiced` unless another line is also invoiced or delivered to completion.
- A failed invoice request leaves the line's invoiced quantity and amount unchanged; retrying it after success increments them once with the Accounting result.
- A partial delivery of 40.000000 of a 100.000000 line yields an invoice request carrying quantity 40.000000, never 100.000000.
- An order with all lines both delivered and invoiced at ordered quantity transitions to `Completed`; an order with only invoiced quantities or only delivered quantities does not.
- No Sales endpoint sets invoiced quantity directly, and an attempt through the order update path leaves the stored invoiced quantity unchanged.
**Source.** §9.2; §11.4; DEC-14; IV-ACC-07

#### REQ-SLS-010 — Cancellation is blocked after goods issue and releases open reservations

**Requirement.** The system shall allow sales order cancellation only before delivery, reject once any goods issue is posted with HTTP 409 `SALES_ORDER_HAS_DELIVERIES`, and release every open reservation through Inventory when cancellation succeeds.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An order with one posted goods issue is rejected on cancellation with `SALES_ORDER_HAS_DELIVERIES` and keeps the status it held before the attempt.
- An order with two open reservations is cancelled, `ReleaseReservation` is called for both reservation identifiers, and the order status becomes `Cancelled`.
- A cancellation of an order with no reservation succeeds and generates zero `ReleaseReservation` calls.
**Source.** §9.2; IV-WF-04; DEC-14

#### REQ-SLS-011 — A sales return is bounded by the delivered quantity

**Requirement.** The system shall reject a sales return quantity above the original delivered quantity minus the quantity already returned for that delivery line.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- For a delivery line of 100.000000 with 30.000000 already returned, a return of 70.000001 is rejected with `SALES_RETURN_EXCEEDS_DELIVERED`.
- A return of exactly 70.000000 is accepted and the return authorization stores quantity 70.000000 and the original delivery identifier.
- A return for a delivery line whose returned quantity already equals its delivered quantity is rejected with `SALES_RETURN_EXCEEDS_DELIVERED` even when the requested quantity is 0.000001.
- Draft return lines reserve their quantity: a new return is rejected with `SALES_RETURN_EXCEEDS_DELIVERED` when the requested quantity exceeds delivered minus authorized returns minus draft return lines for the sales order line.
- A return authorization with no delivery reference is rejected with `SALES_RETURN_DELIVERY_REQUIRED` and no authorization row is written.
- A serial-tracked return line of quantity 1 with the delivered serial succeeds and stores that serial on the return line, while a missing or different serial is rejected with `INVENTORY_SERIAL_REQUIRED` or `INVENTORY_SERIAL_MISMATCH` and no return authorization is written.
**Source.** §9.4; §6.4; IV-INV-01

#### REQ-SLS-012 — A sales return posts only through Inventory and the quality gate

**Requirement.** The system shall post a sales return only as an Inventory return receipt with original delivery-lot consumptions, recording `quality_hold` when the inventory quality gate reports that inspection is required and `available` otherwise, storing the returned stock status and Quality disposition reference returned by Inventory on the return, and showing `awaiting Quality disposition` while the returned lot remains held in return detail and list.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- For an item with a matching inspection plan, an authorized return of 25.000000 posts 25.000000 to `quality_hold`, 0.000000 to `available`, stores `quality_hold` and the opened inspection disposition reference on the return, shows the return as awaiting Quality disposition, and writes a delivery-lot genealogy link for 25.000000.
- After a Quality `ApplyDisposition` accepting 25.000000, the stock key holds 25.000000 in `available` and 0.000000 in `quality_hold`, `GetLotContext` returns `available`, and return detail shows the current lot status without awaiting Quality disposition.
- For an item with no matching plan, the return receipt posts 25.000000 to `available` and creates no inspection.
- No Sales contract writes a stock status on a return receipt; the status comes from the Inventory posting result.
**Source.** §10.2; DEC-12; DEC-13; IV-INV-02

#### REQ-SLS-013 — Confirmation validates item company settings and customer eligibility

**Requirement.** The system shall reject sales order confirmation when any line's item lacks company settings in the order's legal entity or when the customer is not active in that legal entity.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An order with one line whose item has no company settings in the legal entity is rejected with `SALES_CUSTOMER_INELIGIBLE` and stays `Draft`.
- An order whose customer is inactive in the legal entity is rejected with `SALES_CUSTOMER_INELIGIBLE` and the response names the customer identifier and the legal entity identifier.
- An order whose lines all carry company settings and whose customer is active confirms with status `Confirmed` and stores the confirmation timestamp in UTC.
**Source.** §4.2; §5.3; DEC-05; IV-ORG-02

#### REQ-SLS-014 — An expired quotation cannot be confirmed

**Requirement.** The system shall reject issuing a `Draft` quotation when its validity period is zero or when no line is priced, reject acceptance of a quotation that is not `Confirmed`, keep a `Confirmed` quotation reachable, and reject confirmation of an order converted from a quotation whose validity end date has passed.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A draft quotation with a zero validity period cannot be issued and is rejected with `SALES_QUOTATION_EXPIRED`; a draft quotation with no priced line is rejected with `SALES_PRICE_NOT_FOUND`.
- Issuing a draft quotation with a non-zero validity period and at least one priced line stores status `Confirmed`, increments its version, and records audit and outbox evidence; accepting a draft quotation is rejected with `SALES_QUOTATION_TRANSITION_INVALID`, while accepting the `Confirmed` quotation succeeds and issues `QuotationAccepted`.
- A quotation with validity end date 2026-12-01 attempted on 2026-12-02 is rejected with `SALES_QUOTATION_EXPIRED` and the order stays `Draft`.
- A quotation with the default 30-day validity period created on 2026-12-01 is rejected on 2026-12-31 with `SALES_QUOTATION_EXPIRED` and accepted on 2026-12-30.
- A direct order with no source quotation confirms with status `Confirmed` on its order date, unaffected by any quotation validity period.
**Source.** §9.2; DEC-08

#### REQ-SLS-015 — Confirmed lines freeze price source, currency, and unit of measure

**Requirement.** The system shall store the price source, price reference identifier, currency code, and unit of measure on every order line at creation and confirmation, so later catalogue changes do not alter a confirmed order.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A line confirmed at unit price 12.5000 from price list entry `PL-0007` in `USD` per `EA` retains those values, including `priceSource` `price_list` and `priceReferenceId` equal to the entry identifier, after the price list entry is superseded.
- After the item base price changes from 9.7500 to 11.0000, a previously confirmed line that used source `item_base` still reads 9.7500 and retains the item company settings identifier as `priceReferenceId`.
- Every confirmed line stores a non-null price source discriminator and a currency code of exactly 3 characters.
**Source.** §9.2; DEC-06; DEC-07

#### REQ-SLS-016 — Order confirmation and cancellation publish events transactionally

**Requirement.** The system shall publish `SalesOrderConfirmed` and `SalesOrderCancelled` with event ID, legal entity, order reference, and occurred-at UTC inside the same database transaction as the state change.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A successful confirmation writes one `SalesOrderConfirmed` outbox row carrying a non-null event ID, the legal entity identifier, the order reference, and an occurred-at value in UTC.
- A confirmation that fails validation writes zero `SalesOrderConfirmed` outbox rows.
- Replaying the published event once by event ID creates no duplicate state change and the consuming projection records exactly 1 occurrence.
**Source.** §13.2; DEC-15; DEC-30

#### 31.5 Module invariants

- A confirmed order never changes its stored price source, currency code, or unit of measure; later price list or item edits affect only orders confirmed afterwards.
- No delivery request exists for a quantity without a matching reservation on the same order line.
- Sales never writes a stock balance, stock status, or stock movement; every stock effect is an Inventory posting requested through a contract in §31.7.
- No customer invoice request exists for a quantity that Inventory has not reported as posted goods issue.
- Every sales return authorization retains a non-null reference to the delivery it returns from, never exceeds that delivery's delivered quantity minus already returned quantity, stores the returned stock status and disposition reference from Inventory, and writes the delivery-lot genealogy link for the returned quantity.
- A sales return credits the customer only through Accounting; return detail reads current lot status through `GetLotContext` and shows `awaiting Quality disposition` while the lot remains in `quality_hold`.
- Customer invoice requests exist in `Requested` before Accounting is called and become `Posted` or `Failed`; invoiced quantity and amount are updated only from a `Posted` Accounting result, never on failure or directly from delivered quantity.
- An order reaches `Completed` only when every line has delivered and invoiced quantities equal to its ordered quantity with nothing cancelled; `PartiallyInvoiced` is used while any line is invoiced and fulfillment is incomplete.
- No lot- or serial-tracked order, reservation, delivery, or return line loses its tracking identifier when present; a serial-tracked line always carries quantity 1.
- Reconfirming a confirmed delivery whose invoice request is `Requested` resumes the same request with its stored idempotency key, keeps exactly one customer invoice request per delivery, and never creates a duplicate Accounting invoice.

#### 31.6 Published integration events

| Event or contract | Direction | Counterpart | Payload essential fields |
| --- | --- | --- | --- |
| `SalesOrderConfirmed` | Published | Procurement, Manufacturing, Reporting | Event ID; tenant ID; legal entity; order ID; customer ID; confirmed-at UTC; line items with item, quantity, unit of measure, required date |
| `SalesOrderCancelled` | Published | Manufacturing, Reporting | Event ID; tenant ID; legal entity; order ID; cancellation reason; actor ID; cancelled-at UTC |
| `DeliveryRequested` | Published | Inventory, Reporting | Event ID; tenant ID; legal entity; delivery request ID; order ID; warehouse; line items with item and requested quantity |
| `SalesReturnAuthorized` | Published | Inventory, Quality, Accounting, Reporting | Event ID; tenant ID; legal entity; return authorization ID; original delivery ID; authorized-at UTC; stock posting ID and number; returned stock status; disposition reference; credit note ID and accounting reference; returned line items with item, quantity, lot, stock status, and disposition reference |
| `CustomerInvoiceRequested` | Published | Reporting | Event ID; tenant ID; legal entity; stored idempotency key `sales:CustomerInvoiceRequest:<deliveryId>:<version>`; delivery ID; order ID; customer ID; payment terms code; tax registration; invoice ID and number; currency; net, tax, and total amounts; delivered line items with quantity, frozen unit price, and line amount |
| `QuotationIssued` | Published | Reporting | Event ID; tenant ID; legal entity; quotation ID; customer ID; validity end date; issued-at UTC; line items with item, quantity, unit of measure, unit price, price source and reference |
| `QuotationAccepted` | Published | Reporting | Event ID; tenant ID; legal entity; quotation ID; customer ID; accepted-at UTC; total amount and currency |

#### 31.7 Consumed contracts and events

| Contract | Counterpart | Purpose |
| --- | --- | --- |
| `GetActiveByDemand` | Inventory | Read active reservation rows and consumed, remaining, and released quantities for a demand document so Sales reconciles its reserved and backorder projection before reserving, delivering, or rendering. |
| `RequestReservation` | Inventory | Reserve an order line quantity against a stock key and return reservation references or an insufficiency outcome. |
| `ReleaseReservation` | Inventory | Release open reservations on order cancellation or line cancellation. |
| `RequestDelivery` | Inventory | Request goods issue for validated delivery quantities; the response carries the request reference only. |
| `RequestReturnReceipt` | Inventory | Post a sales return receipt through the Inventory quality gate for the authorized returned quantity, write the delivery-lot genealogy link from delivery-lot consumptions, and return per-line stock status and Quality disposition references. |
| `GetLotContext` | Inventory | Read the current lot warehouse, location, stock status, and on-hand quantity for sales return detail. |
| `GetAvailability` | Inventory | Read the eligible available quantity for a stock key before requesting a reservation. |
| `GoodsIssuePosted` | Inventory | Provide the authoritative delivered quantity per delivery line. |
| `GetCreditExposure` | Accounting | Read current Accounts Receivable exposure for a customer and legal entity at confirmation. |
| `RequestInvoice` | Accounting | Request the customer invoice for the delivered quantity with delivery ID, payment terms code, tax registration, currency, and lines, idempotently per stored key; returns invoice number and net, tax, and total amounts. |
| `PostOperationalEvent` | Accounting | Post non-invoice operational events where a module has one; customer invoices use `RequestInvoice`. |
| `CustomerInvoicePosted` | Accounting | Published accounting fact for Reporting; Sales updates invoiced projections from the synchronous `RequestInvoice` result. |
| `ResolveSales` | Master Data | Resolve a quotation or manual order line price from the customer price list or item base sales price, with source and reference identifier. |
| `GetBusinessPartner` | Master Data | Read customer status, credit limit reference, payment terms, and addresses for order eligibility. |
| `GetItem` | Master Data | Read item identity, base price, unit of measure, and tracking policy for order lines. |
## 32. Quality Management

Quality Management owns inspection planning, inspection execution, nonconformance recording, disposition decisions, and corrective actions. It answers the inspection gate that Inventory calls during goods-receipt and sales-return receipt posting, while production-output inspections remain on demand; the gate reports the matching active plan and its current revision and stops requiring inspection after a plan is deactivated. It requests stock-status changes through `ApplyDisposition`. An inspection is opened for a selected quality-held source event; the source-event picker lists quality-held receipts, production outputs, and sales returns for the item, while a non-GUID legacy or offline source reference requires a source document, a lot owned by the item and legal entity, and a positive quantity; the plan revision active at opening is pinned. A passed inspection releases held stock to available through Inventory in one or more partial dispositions tracked by `releasedQuantity`, and the latest active release can be reversed to quality hold without stranding earlier releases or the unreleased remainder. Nonconformances validate reason codes against the tenant quality reason code catalog, validate lot ownership, and are never deleted: an incorrect nonconformance is corrected and closed with a reason code and a successor reference. The module ends at the stock request: Inventory owns the stock status value and applies the transition, while quantity, valuation, and ledger effects belong to Inventory and Accounting.

#### 32.1 Purpose and scope

This clause specifies the inspection plan, the inspection requirement, the inspection and its results, the nonconformance, the disposition, and the corrective action as the six owned aggregates. It covers the three inspection source types (goods receipt, production output, sales return), the synchronous `RequiresInspection` gate for goods receipts and sales-return receipts, the on-demand opening of inspections including production outputs and legacy source references, the tenant quality reason code catalog, partial release and latest-release reversal, correction of nonconformances, and the outgoing `ApplyDisposition` request. It excludes stock quantity, stock status ownership, valuation, supplier scoring, cost posting, and customer claim settlement; those belong to §28, §33, §29, and §31 respectively. Inspection data is retained for the 7-year period of DEC-25 and is queryable for the traceability question in §15.5.

#### 32.2 Actors

| Actor | Description |
|---|---|
| Quality engineer | Defines, revises, activates, and deactivates inspection plans for an item, source type, and legal entity, and maintains the tenant quality reason code catalog. |
| Quality inspector | Opens inspections for held receipts, outputs, and returns, executes them, records measured values and observations, and raises nonconformances. |
| Quality manager | Decides partial and full dispositions, reverses releases, corrects nonconformances, opens and closes corrective actions, and reviews open nonconformances. |
| Auditor | Holds read-only access to inspection history, nonconformances, dispositions, and corrective actions for a legal entity. |
| Inventory module | System actor; calls `RequiresInspection` during goods-receipt and sales-return receipt posting and applies `ApplyDisposition` status transitions; provides lot ownership and stock availability context. |
| Manufacturing module | System actor; supplies production-output facts for on-demand in-process and final inspections. |
| Procurement module | System actor; consumes inspection outcomes for supplier nonconformance follow-up. |
| Sales module | System actor; consumes nonconformance and disposition facts for customer returns. |

#### 32.3 Use cases

#### UC-QLT-01 — Define an inspection plan

**Primary actor.** Quality engineer
**Trigger.** An item, supplier, or production process requires an inspection regime for a legal entity.
**Preconditions.**
- The item exists as master data for the legal entity and the engineer holds `quality.plan.manage` at that scope.
**Main flow.**
1. The engineer selects the item, the legal entity, and one source type: goods receipt, production output, or sales return.
2. The engineer adds characteristics, each either numeric with a required unit, lower limit, upper limit, and precision in decimal places, or visual/attribute with an optional unit of at most 16 characters, an observation requirement, and no numeric limits.
3. The engineer sets the sampling rule, for example a sample size of 5 units from each receipt lot.
4. The engineer activates the plan and the system stores it as revision 1 with an activation timestamp.
5. The engineer updates the current revision with `PUT` before it is pinned; a pinned or superseded revision cannot be edited.
6. The engineer may deactivate the plan with `POST /api/v1/inspection-plans/{inspectionPlanId}/deactivate` carrying the current version in `If-Match`; the plan status becomes inactive and the `RequiresInspection` gate no longer selects it.
**Alternate flows.**
- 2a. A numeric characteristic is saved without a unit or without numeric lower and upper limits, or a visual/attribute characteristic carries numeric limits: creation is rejected with `QUALITY_PLAN_CHARACTERISTIC_REQUIRED`.
- 3a. No sampling rule is set: activation is rejected with `QUALITY_PLAN_SAMPLING_REQUIRED`.
- 4a. Another active plan already covers the same item, source type, and legal entity: activation is rejected with `QUALITY_PLAN_CONFLICT`.
- 5a. The engineer attempts to edit a revision that is pinned or superseded: the update is rejected with `QUALITY_PLAN_REVISION_LOCKED` and the stored revision stays unchanged.
- 6a. Deactivating an already inactive plan at its current version returns the plan unchanged with status inactive.
- 6b. `If-Match` does not match the current plan version: deactivation is rejected with `PLATFORM_CONCURRENCY_CONFLICT` and the current version.
**Postconditions.**
- Revision 1 of the plan is active or the plan is inactive; earlier revisions remain readable, and the plan view carries `currentRevisionPinned` to show whether the current revision is pinned by an inspection.
**Requirements.** REQ-QLT-001

#### UC-QLT-02 — Open an incoming inspection for a held goods receipt

**Primary actor.** Quality inspector
**Trigger.** A goods receipt is held for inspection, and the inspector decides to inspect it.
**Preconditions.**
- The receipt is posted, the item carries an active inspection plan for source type goods receipt, and the inspector holds `quality.inspection.record` for the legal entity.
**Main flow.**
1. The inspector selects the item, source type goods receipt, and either a quality-held source event from the list of held receipts for that item or, for an offline or legacy receipt, a non-GUID legacy source reference together with the source document identifier, a lot owned by the item and legal entity, and the positive received quantity with its unit.
2. The system resolves the active plan for the item, source type, and legal entity and pins its current revision.
3. The system creates one inspection in status Pending linked to the selected source event reference, source document, lot, and quantity.
4. The system publishes `InspectionOpened` and returns the inspection number.
5. The inspection appears in the console worklist with the source reference and the pinned revision.
**Alternate flows.**
- 1a. The source reference is already used for the same source type: creation is rejected with `QUALITY_DUPLICATE_INSPECTION` and the existing inspection stays the only one.
- 2a. No active plan covers the item, source type, and legal entity: creation is rejected with `QUALITY_PLAN_NOT_ACTIVE` and no inspection is written.
- 1b. The item lacks company settings in the legal entity: creation is rejected with `MASTERDATA_ITEM_SETTINGS_MISSING`.
- 1c. The selected source event identifier is a GUID but is not a held receipt for the item, source type, and legal entity: creation is rejected with `QUALITY_SOURCE_INVALID`.
- 1d. The selected source event belongs to another item, legal entity, source type, lot, or source document, or its quantity is no longer held: creation is rejected with `QUALITY_SOURCE_INVALID`.
- 1e. A legacy source reference omits the source document identifier, the lot, or the source reference itself, or the lot is not owned by the item and legal entity: creation is rejected with `QUALITY_SOURCE_INVALID` and no inspection is written.
- 1f. A legacy source reference carries no quantity or a non-positive quantity: creation is rejected with `QUALITY_QUANTITY_INVALID` and no inspection is written.
**Postconditions.**
- Exactly one inspection references the goods receipt source reference and the pinned plan revision, in status Pending.
**Requirements.** REQ-QLT-002, REQ-QLT-003, REQ-QLT-004, REQ-QLT-005

#### UC-QLT-03 — Open an in-process or final inspection for a production output

**Primary actor.** Quality inspector
**Trigger.** A production output is held for inspection, and the inspector decides to inspect it.
**Preconditions.**
- The production order is `InProgress` or `Completed`, the output quantity is greater than 0, and the item carries an active plan for source type production output.
**Main flow.**
1. The inspector selects the item, source type production output, and a quality-held production output event or a legacy source reference, and the output quantity with its unit.
2. The system resolves the active plan and pins its current revision.
3. The system creates one inspection in status Pending linked to the source reference and quantity.
4. The system publishes `InspectionOpened` and returns the inspection number.
5. Output is not forced into `quality_hold` by `RequiresInspection`, which returns false for production output; any quality hold arises from an explicit quality decision and is released only through `ApplyDisposition`.
**Alternate flows.**
- 2a. No active plan matches the output item: creation is rejected with `QUALITY_PLAN_NOT_ACTIVE` and the output keeps the status Inventory posted.
- 1a. The source reference is already used for the same source type: creation is rejected with `QUALITY_DUPLICATE_INSPECTION` and no second inspection is written.
**Postconditions.**
- One inspection references the production source reference and the pinned plan revision.
**Requirements.** REQ-QLT-003, REQ-QLT-004, REQ-QLT-005

#### UC-QLT-04 — Record inspection results

**Primary actor.** Quality inspector
**Trigger.** An inspection requirement is in status Pending and reaches the inspector worklist.
**Preconditions.**
- The inspector holds `quality.inspection.record` for the legal entity and the pinned plan revision is readable.
**Main flow.**
1. The inspector opens the requirement and the system lists every required characteristic of the pinned revision.
2. For a numeric characteristic the inspector enters a measured value with its unit and an optional observation, or an observation alone; for an attribute or visual characteristic the inspector enters an observation only and no measured value.
3. The system validates each numeric value against the characteristic limits and precision and requires an explicit observation for each attribute or visual characteristic.
4. The system marks the inspection Passed when all characteristics pass and publishes `InspectionCompleted`.
5. The system stores the inspector, the UTC completion timestamp, and the plan revision identifier on the inspection.
**Alternate flows.**
- 2a. A value carries more decimals than the characteristic precision, for example 12.345 against 2 places: the value is rejected with `QUALITY_MEASUREMENT_INVALID`.
- 2b. A numeric characteristic carries neither a value nor an explicit pass or fail observation, or an attribute or visual characteristic carries no observation: recording is rejected with `QUALITY_RESULT_VALUE_REQUIRED`.
- 2c. An attribute or visual characteristic carries a measured value: recording is rejected with `QUALITY_MEASUREMENT_INVALID`.
- 3a. A numeric value falls outside the lower and upper limits or an attribute or visual observation is recorded as failed: the characteristic is marked failed, a nonconformance is created, and recording returns `QUALITY_CHARACTERISTIC_FAILED`.
- 4a. One of four required characteristics still lacks a result: the inspection stays Open and does not close.
**Postconditions.**
- The inspection holds one result per required characteristic and is in status Passed or Failed.
**Requirements.** REQ-QLT-002, REQ-QLT-006, REQ-QLT-007

#### UC-QLT-05 — Record a nonconformance

**Primary actor.** Quality inspector
**Trigger.** A failed characteristic, a supplier complaint, or an observed defect on a lot.
**Preconditions.**
- The inspector holds `quality.nonconformance.record` and the item exists for the legal entity.
**Main flow.**
1. The inspector selects at least one source: an inspection, a lot, or both.
2. The inspector records the item, legal entity, quantity affected, detected-at timestamp, and a reason code from the tenant catalog.
3. The system creates the nonconformance in status Open with the next number of the tenant nonconformance series.
4. The system publishes `NonconformanceRecorded` with the item, lot, quantity affected, and reason code.
**Alternate flows.**
- 1a. Neither an inspection nor a lot is selected: creation is rejected with `QUALITY_NONCONFORMANCE_SOURCE_REQUIRED`.
- 1b. The selected lot is not owned by the item and legal entity: creation is rejected with `QUALITY_SOURCE_INVALID`.
- 1c. The selected inspection supplies a lot and a different lot is supplied in the request: creation is rejected with `QUALITY_SOURCE_INVALID`; when the request omits the lot, the stored nonconformance inherits the inspection lot.
- 2a. The quantity affected is 0 or negative: creation is rejected with `QUALITY_QUANTITY_INVALID`.
- 2b. The reason code is absent from or inactive in the tenant catalog: creation is rejected with `QUALITY_REASON_CODE_INVALID`.
- 2c. A tenant reason code catalog entry is requested with a code that already exists: creation is rejected with `PLATFORM_CODE_CONFLICT`.
- 2d. An incorrect nonconformance is corrected with `POST /api/v1/nonconformances/{nonconformanceId}/correct`, carrying `If-Match`, a catalog reason code, and a successor nonconformance in the same tenant, legal entity, and item; the original closes with `correctionReasonCode` and `successorNonconformanceId` and is never deleted.
- 2e. The correction successor is the nonconformance itself or covers another legal entity or item: creation is rejected with `QUALITY_NONCONFORMANCE_CORRECTION_INVALID`; a successor outside the tenant returns 404.
- 2f. The detected-at timestamp is missing or invalid: creation is rejected with `QUALITY_DETECTED_AT_INVALID`, and a supplied timestamp is stored unchanged in UTC.
**Postconditions.**
- One nonconformance exists in status Open with a permanent identifier and its source references, or a corrected nonconformance exists in status Closed with its correction reason and successor reference.
**Requirements.** REQ-QLT-006, REQ-QLT-008

#### UC-QLT-06 — Decide a disposition

**Primary actor.** Quality manager
**Trigger.** A nonconformance is Open and its affected quantity sits in `quality_hold`.
**Preconditions.**
- The manager holds `quality.disposition.decide` for the legal entity and the nonconformance has remaining undispositioned quantity.
**Main flow.**
1. The manager reviews the nonconformance, the inspection results, and the lot context returned by `GetLotContext`.
2. The manager selects one disposition type and enters the quantity it covers.
3. The system validates that accumulated dispositions do not exceed the nonconformance quantity; Inventory verification also requires an inspection reference to be Passed with sufficient unreleased eligible quantity, a nonconformance reference to be Open with sufficient remaining quantity, and a lot-tracked disposition to match the lot.
4. The disposition carries an inspection reference or relies on the nonconformance reference alone; at least one of an inspection or nonconformance reference is required and a missing reference is rejected with `QUALITY_DISPOSITION_REFERENCE_REQUIRED`.
5. The system publishes `DispositionDecided` and calls Inventory `ApplyDisposition` with the reference, the target status, and the quantity.
6. Inventory validates the DEC-12 transition, applies the status change, and returns the movement references.
7. The manager sees the remaining quantity and the applied status on the affected stock.
**Alternate flows.**
- 2a. The selected type is outside accept, reject, rework, return to supplier, and scrap: the decision is rejected with `QUALITY_DISPOSITION_INVALID`.
- 3a. The requested quantity exceeds the remaining quantity, for example 51 against 50: rejected with `QUALITY_DISPOSITION_EXCEEDS_QUANTITY` and nothing is applied.
- 3b. An inventory verification rejects a pending or failed inspection reference, a closed or exhausted nonconformance reference, or an absent or mismatched lot for lot-tracked stock with `INVENTORY_DISPOSITION_REFERENCE_REQUIRED`, and no stock changes.
- 5a. Inventory rejects the transition, for example `scrap` to `available`: the decision fails with `QUALITY_DISPOSITION_TRANSITION_INVALID` and the disposition is not stored as applied.
**Postconditions.**
- The disposition is applied to stock exactly once and the nonconformance remaining quantity is reduced by the disposed quantity.
**Requirements.** REQ-QLT-009, REQ-QLT-010

#### UC-QLT-07 — Open and close a corrective action

**Primary actor.** Quality manager
**Trigger.** A nonconformance recurs, or an investigation identifies a root cause requiring action.
**Preconditions.**
- The manager holds `quality.capa.manage` for the legal entity.
**Main flow.**
1. The manager opens a corrective action and links one or more nonconformances to it.
2. The manager assigns an owner and a due date.
3. The owner records the root cause and the action taken.
4. The manager records a verification note and closes the action.
5. The system publishes `CorrectiveActionClosed` with the owner, the due date, and the verification reference.
**Alternate flows.**
- 2a. The owner or the due date is missing: closure is rejected with `QUALITY_CAPA_OWNER_REQUIRED`.
- 4a. Closure is attempted without a verification note: rejected with `QUALITY_CAPA_VERIFICATION_REQUIRED`.
- 4b. The due date has passed and the action is still open: the action is listed as Overdue in the open-action report.
**Postconditions.**
- The corrective action is in status Closed with owner, due date, root cause, action taken, and verification note stored.
**Requirements.** REQ-QLT-011

#### UC-QLT-08 — Query inspection history for an item or lot

**Primary actor.** Quality inspector
**Trigger.** An audit, a customer complaint, or a product traceability question under §15.5.
**Preconditions.**
- The user holds `quality.history.read` for every legal entity included in the requested scope.
**Main flow.**
1. The user selects an item, a lot, a source document, or a date range.
2. The system returns inspections from `GET /api/v1/inspections/history` with plan revision, results, nonconformances, dispositions, and corrective actions, omitting legal entities the user is not authorized to read.
3. The user exports the result set from `GET /api/v1/inspections/history/export` as CSV with the same columns as the screen.
**Alternate flows.**
- 1a. The from-date is later than the to-date: the query is rejected with `QUALITY_HISTORY_RANGE_INVALID`.
- 1b. The user is not authorized for one legal entity in the requested scope: that entity is omitted and the authorized subset is returned.
**Postconditions.**
- The result set is read-only and no inspection, nonconformance, or disposition record changes.
**Requirements.** REQ-QLT-012

#### UC-QLT-09 — Release and reverse an inspection disposition

**Primary actor.** Quality manager
**Trigger.** A passed inspection holds stock that is ready to be released to available, or the latest active release must return its stock to quality hold because the release was recorded incorrectly or the stock must be dispositioned again.
**Preconditions.**
- The inspection is Passed, unreleased or previously released quantity remains in `quality_hold` for release, and the actor holds `quality.disposition.decide` for the legal entity.
**Main flow.**
1. The actor releases a quantity, or the remaining held quantity when quantity is omitted, up to the unreleased inspected quantity; Inventory moves that quantity from `quality_hold` to `available` through `ApplyDisposition` and the inspection `releasedQuantity` increases; when `releasedQuantity` equals the inspected quantity, the inspection reports `releasedAt` and is fully released.
2. The actor may release further portions in additional dispositions; partial releases accumulate against the inspected quantity and each is stored as an active accept disposition.
3. To reverse, the actor selects reverse release on the inspection detail or the gates board.
4. The system validates that the latest active release disposition exists, is the latest active release, and that its quantity is still available for the item and lot.
5. The system calls Inventory `ApplyDisposition` from available to quality hold for that latest release's quantity, marks that release disposition reversed, records the reversal disposition, and reduces `releasedQuantity` by the reversed quantity.
6. The system returns the applied disposition with the movement references; earlier active releases and the unreleased remainder keep their state.
**Alternate flows.**
- 1a. The inspection is not Passed: the request is rejected with `QUALITY_INSPECTION_NOT_PASSED`.
- 1b. The requested release exceeds the remaining unreleased inspected quantity: the request is rejected with `QUALITY_DISPOSITION_EXCEEDS_QUANTITY` and no disposition is written.
- 1c. The requested quantity is non-positive or cannot be converted to the item base unit: the request is rejected with `QUALITY_QUANTITY_INVALID`.
- 2a. The inspection has no active release disposition: reversal is rejected with `QUALITY_INSPECTION_NOT_RELEASED`.
- 2b. Less than the latest release quantity remains available: reversal is rejected with `QUALITY_DISPOSITION_REJECTED` and no disposition is written.
**Postconditions.**
- A release disposition reduces held stock and increases `releasedQuantity`; a reversal marks only the latest active release disposition reversed, returns that quantity to `quality_hold`, reduces `releasedQuantity`, and leaves earlier releases and the unreleased remainder intact.
**Requirements.** REQ-QLT-010

#### 32.4 Functional requirements

#### REQ-QLT-001 — An inspection plan names item, source type, characteristics, and sampling rule

**Requirement.** The system shall persist an inspection plan that names one item, one source type from goods receipt, production output, and sales return, one legal entity, at least one characteristic, and one sampling rule; each characteristic carries type `numeric`, `attribute`, or `visual`; a numeric characteristic carries a required unit, a lower limit, an upper limit, and a precision, while an attribute or visual characteristic carries no numeric limits, may carry an optional unit of at most 16 characters, and stores precision 0 with observation-only results; the plan view reports status `active` or `inactive`, `currentRevisionPinned`, and only an unpinned current revision can be edited. A plan deactivates through `POST /api/v1/inspection-plans/{inspectionPlanId}/deactivate` with `If-Match` and the current version.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Creating a plan with 0 characteristics is rejected with `QUALITY_PLAN_CHARACTERISTIC_REQUIRED`.
- Activating a plan with no sampling rule is rejected with `QUALITY_PLAN_SAMPLING_REQUIRED`.
- Editing an active plan stores revision 2 while revision 1 remains readable and unchanged.
- A source type outside the three permitted values is rejected with `QUALITY_PLAN_SOURCE_INVALID`.
- A visual/attribute characteristic with numeric lower or upper limits is rejected with `QUALITY_PLAN_CHARACTERISTIC_REQUIRED`, and a numeric characteristic with a missing unit or limit is rejected with the same code.
- An attribute or visual characteristic saves precision 0 with no lower or upper limit, and accepts an optional unit of at most 16 characters; an unknown characteristic type is rejected with `QUALITY_PLAN_CHARACTERISTIC_REQUIRED`.
- Deactivating an active plan with its current version in `If-Match` stores status inactive; repeating deactivation at the current version returns the inactive plan unchanged; a stale version returns 409 `PLATFORM_CONCURRENCY_CONFLICT` with the current version.
- Creating or editing a revision on a deactivated plan is rejected with `QUALITY_PLAN_NOT_ACTIVE`.
**Source.** §10.2; DEC-13; UC-QLT-01

#### REQ-QLT-002 — An inspection pins the plan revision active at trigger time

**Requirement.** The system shall store on each inspection the plan revision identifier that was active at trigger time and read every characteristic from that stored revision.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An inspection triggered while revision 3 is active stores `plan_revision_id` with the revision 3 identifier.
- Activating revision 4 afterwards leaves the inspection characteristics and its stored revision at revision 3.
- A trigger for an item with no active plan returns `QUALITY_PLAN_NOT_ACTIVE` and creates no inspection.
**Source.** §10.2; UC-QLT-02; UC-QLT-04

#### REQ-QLT-003 — `RequiresInspection` is the single inspection gate

**Requirement.** The system shall answer `RequiresInspection(itemId, sourceType, legalEntityId)` from active plans with true or false; when true it returns the matching plan identifier and the plan's current revision identifier, and it returns false for production output and for any item whose matching plan is inactive. Inventory is permitted no other inspection gate, and automatic production-output inspection is not required.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- For item `IT-1001` with an active goods-receipt plan in legal entity `LE-02`, the contract returns `requiresInspection: true` with the plan identifier and revision identifier.
- For item `IT-1001` with source type sales return and no matching plan, the contract returns `requiresInspection: false` with a null plan identifier.
- Deactivating the last active plan revision 3 for item `IT-1001` changes the answer for that item to `requiresInspection: false`.
- For item `IT-1001` with an active production-output plan, the contract returns `requiresInspection: false`.
- When `requiresInspection` is true the returned requirement carries the plan identifier and that plan's current revision identifier, and after deactivation it carries false with null identifiers.
**Source.** §10.2; DEC-13; IV-MFG-03

#### REQ-QLT-004 — An inspection is opened on demand for a held source event

**Requirement.** The system shall create at most one inspection per source type and source reference when an authorized user opens an inspection for a goods receipt, a production output, or a sales return that has a matching active plan. A source reference that parses as a UUID is resolved through the quality-held source-event reader with the existing item, legal entity, source type, lot, source document, and held-quantity checks. A non-GUID legacy or offline source reference is accepted only with a source document identifier, a lot owned by the item and legal entity, and a positive quantity in a convertible unit; missing source pieces or an unowned lot are rejected with `QUALITY_SOURCE_INVALID`, and a missing or non-positive quantity is rejected with `QUALITY_QUANTITY_INVALID`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Opening an inspection for a goods receipt of 120.000000 with source reference `GR-2026-000412` and a matching active plan creates exactly 1 inspection in status Pending.
- Opening a second inspection for the same source type and source reference is rejected with `QUALITY_DUPLICATE_INSPECTION` and leaves exactly 1 inspection.
- Opening an inspection for an item with no active plan for that source type is rejected with `QUALITY_PLAN_NOT_ACTIVE` and creates 0 inspections.
- Opening an inspection for a production output stores the pinned plan revision identifier and the introduced quantity with its unit.
- Opening an inspection with a source event identifier that is not a quality-held receipt, output, or return for the item and legal entity is rejected with `QUALITY_SOURCE_INVALID` and creates no inspection.
- Opening a legacy source inspection with a non-GUID reference, a source document identifier, an owned lot, and quantity 12.000000 stores the string reference and creates one inspection; omitting the source document identifier or lot, or selecting a lot not owned by the item and legal entity, is rejected with `QUALITY_SOURCE_INVALID`.
- Opening a legacy source inspection with quantity 0.000000 or an omitted quantity is rejected with `QUALITY_QUANTITY_INVALID` and creates no inspection.
**Source.** §13.2 rule 12; DEC-30; UC-QLT-02

#### REQ-QLT-005 — The source reference is unique per source type

**Requirement.** The system shall reject an inspection whose source type and source reference already exist in the tenant, returning `QUALITY_DUPLICATE_INSPECTION` and writing no second row.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Opening two inspections for source type goods receipt and source reference `GR-2026-000412` returns `QUALITY_DUPLICATE_INSPECTION` on the second call and leaves the count at 1.
- The same source reference under a different source type, for example `sales_return`, is accepted and creates a separate inspection.
- A rejected duplicate writes no `InspectionOpened` event.
**Source.** DEC-30; §19.2; UC-QLT-02

#### REQ-QLT-006 — A failed characteristic forces a nonconformance

**Requirement.** The system shall mark a characteristic failed when its numeric measured value lies outside the plan limits or when an attribute or visual observation is recorded as failed, and create a nonconformance for every failed characteristic before the inspection leaves status Open.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A measured 12.4 against limits 10.0 to 12.0 marks the characteristic failed and creates 1 nonconformance in status Open.
- A measured 12.0 against the same limits passes, because the upper limit is inclusive.
- An inspection where all 4 characteristics pass reaches status Passed with 0 nonconformances.
- A failed attribute or visual observation creates 1 nonconformance in status Open and marks the inspection failed.
**Source.** §10.2; UC-QLT-04

#### REQ-QLT-007 — Result values must respect characteristic precision and carry a value or observation

**Requirement.** The system shall reject a numeric measured value with more decimal places than the characteristic precision, reject any measured value supplied for an attribute or visual characteristic, require an observation for an attribute or visual characteristic, and reject any result that carries neither a value nor an observation. A numeric characteristic accepts a measured value with optional observation or an observation alone; an attribute or visual characteristic records an observation only.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A value of 12.345 against a characteristic with precision 2 is rejected with `QUALITY_MEASUREMENT_INVALID`.
- A value of 12.34 against precision 2 is stored unchanged.
- A result with an empty value and no observation is rejected with `QUALITY_RESULT_VALUE_REQUIRED`.
- A result with an observation of `pass` and no value against a characteristic of precision 2 is accepted and stored with a null value.
- A visual/attribute characteristic with an observation and no measured value is accepted, and the same characteristic with a measured value is rejected with `QUALITY_MEASUREMENT_INVALID`.
- An attribute or visual characteristic with neither observation nor value is rejected with `QUALITY_RESULT_VALUE_REQUIRED`.
- Recording a failed observation for an attribute or visual characteristic marks it failed and raises a nonconformance.
**Source.** DEC-06; §10.2; UC-QLT-04

#### REQ-QLT-008 — A nonconformance references a source and records the affected quantity

**Requirement.** The system shall require at least one inspection or lot reference, resolve the effective lot from the request or the referenced inspection and reject a conflicting supplied lot with `QUALITY_SOURCE_INVALID`, validate that the effective lot is owned by the item and legal entity, validate the reason code against an active entry in the tenant quality reason code catalog, require a valid detected-at timestamp (rejecting a missing or invalid value with `QUALITY_DETECTED_AT_INVALID` and storing a supplied timestamp unchanged in UTC), and record the item, legal entity, effective lot, quantity affected, detected-at timestamp, and reason code on every nonconformance. The tenant reason code catalog seeds a default set on first use and exposes list and create endpoints under `/api/v1/quality-reason-codes`; creation requires a unique code and `quality.plan.manage`, while listing requires `quality.read`. A nonconformance is never deleted; a correction at `POST /api/v1/nonconformances/{nonconformanceId}/correct` with `If-Match`, a catalog reason code, and a successor nonconformance in the same tenant, legal entity, and item closes the original with the correction reason and successor reference while preserving it.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A nonconformance with inspection reference `INSP-2026-000118`, quantity affected 250.000000, and reason code `CONTAMINATION` stores all four values.
- A nonconformance with neither an inspection nor a lot reference is rejected with `QUALITY_NONCONFORMANCE_SOURCE_REQUIRED`.
- A nonconformance lot not owned by the item and legal entity is rejected with `QUALITY_SOURCE_INVALID`.
- A nonconformance reason code absent from or inactive in the tenant catalog is rejected with `QUALITY_REASON_CODE_INVALID`.
- A nonconformance created from a lot inspection without a supplied lot stores the inspection lot; supplying a different lot is rejected with `QUALITY_SOURCE_INVALID`.
- A nonconformance with a missing or invalid detected-at is rejected with `QUALITY_DETECTED_AT_INVALID`; a detected-at of 2026-11-02T08:15:00Z is stored unchanged in UTC.
- Correcting an open nonconformance with a catalog reason code and a successor in the same tenant, legal entity, and item closes the original with status closed, stores `correctionReasonCode` and `successorNonconformanceId`, and leaves the original row in place; a stale version returns 409, a self or mismatched successor is rejected with `QUALITY_NONCONFORMANCE_CORRECTION_INVALID`, and a successor in another tenant returns 404.
**Source.** §10.2; DEC-25; UC-QLT-05

#### REQ-QLT-009 — Dispositions are one of five types and never exceed the nonconformance quantity

**Requirement.** The system shall accept only accept, reject, rework, return to supplier, or scrap as a disposition type and reject a disposition whose quantity pushes the accumulated disposed quantity above the nonconformance quantity.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- On a nonconformance of 250.000000, an accept of 200.000000 followed by a scrap of 50.000000 succeeds and leaves 0.000000 remaining.
- A further scrap of 1.000000 against 0.000000 remaining is rejected with `QUALITY_DISPOSITION_EXCEEDS_QUANTITY`.
- A disposition type of `hold` is rejected with `QUALITY_DISPOSITION_INVALID`.
- A partial accept of 100.000000 on a 250.000000 nonconformance leaves 150.000000 remaining.
**Source.** §10.2; DEC-12; UC-QLT-06

#### REQ-QLT-010 — `ApplyDisposition` is the only path from Quality to stock status

**Requirement.** The system shall change stock status only by calling Inventory `ApplyDisposition` with at least one of an inspection or nonconformance reference, the target status, and the quantity, allowing a null inspection reference when the disposition is driven by a nonconformance, leaving the DEC-12 transition validation to Inventory, and deriving release identity and disposition state from server fields. A passed inspection may be released in one or more partial accept dispositions against the remaining held quantity; the inspection view exposes `releasedQuantity` in base units, marks the inspection released only when `releasedQuantity` equals the inspected quantity converted to the item base unit, rejects over-release with `QUALITY_DISPOSITION_EXCEEDS_QUANTITY`, and allows reversing only the latest active release without stranding earlier releases or the unreleased remainder.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An accept of 100.000000 on stock in `quality_hold` moves 100.000000 to `available` and returns the movement reference.
- A transition from `scrap` to `available` fails with `QUALITY_DISPOSITION_TRANSITION_INVALID` and leaves the status at `scrap`.
- An `ApplyDisposition` request without a nonconformance or inspection reference is rejected with `QUALITY_DISPOSITION_REFERENCE_REQUIRED`.
- Reversing an active inspection release moves the latest release quantity from available back to `quality_hold`, reduces `releasedQuantity`, and returns `QUALITY_DISPOSITION_REJECTED` when that quantity is no longer available.
- Releasing 40% and then 30% of an inspected quantity leaves `releasedQuantity` at 70% and the inspection not fully released; reversing the latest release returns `releasedQuantity` to 40% and leaves the first release active; releasing the remaining 60% afterwards marks the inspection fully released and sets `releasedAt`.
- Releasing more than the remaining unreleased inspected quantity is rejected with `QUALITY_DISPOSITION_EXCEEDS_QUANTITY` without writing a disposition.
- An inspection with both an accept release and a `reverse_release` disposition exposes the latest `reverse_release` and its movement references; a nonconformance-only disposition stores a null `inspectionId`.
**Source.** §10.2; DEC-12; DEC-13; IV-WF-01

#### REQ-QLT-011 — A corrective action needs an owner, a due date, and a verification note before closure

**Requirement.** The system shall require `quality.capa.manage` at the legal-entity scope to create or close a corrective action, while `quality.plan.manage` remains required for inspection plans and the reason-code catalog, and shall block closure of a corrective action that has no assigned owner, no due date, or no verification note.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Closure of a corrective action with owner `u-4412` and due date 2026-12-31 but no verification note is rejected with `QUALITY_CAPA_VERIFICATION_REQUIRED`.
- Closure with owner `u-4412`, due date 2026-12-31, and a verification note stores status Closed with the closure timestamp.
- A corrective action saved without an owner is rejected with `QUALITY_CAPA_OWNER_REQUIRED`.
- A role with `quality.capa.manage` can create and close a corrective action, while a role holding only `quality.plan.manage` is rejected for corrective-action create and close.
**Source.** §10.2; UC-QLT-07

#### REQ-QLT-012 — Quality writes no stock and history is queryable

**Requirement.** The system shall reject any Quality-originated write of stock quantity, stock status, or valuation and expose inspection history at `GET /api/v1/inspections/history` and CSV export at `GET /api/v1/inspections/history/export`, each requiring `quality.history.read` in the authorized legal-entity scope, filtered by item, lot, source document, and date range, rejecting a from-date later than the to-date with `QUALITY_HISTORY_RANGE_INVALID`, omitting unauthorized legal entities and returning the authorized subset. Each row or CSV record carries the pinned plan revision, results, linked nonconformances, dispositions, and corrective actions with the same columns.

**Priority.** MVP
**Verification.** Demonstration
**Acceptance.**
- A Quality API request that attempts to set stock quantity or stock status returns `QUALITY_STOCK_WRITE_FORBIDDEN` and changes 0 records.
- A history query for lot `L-2026-0042` returns 3 inspections with plan revision, results, and dispositions.
- A query whose from-date follows its to-date returns `QUALITY_HISTORY_RANGE_INVALID`.
- A history query scoped to legal entity `LE-02` returns only records of `LE-02`, and a user unauthorized for one legal entity receives the authorized subset without that entity's rows.
- A CSV export returns the same columns and linked records as the history query.
- A user without `quality.history.read` in scope cannot query or export history.
**Source.** §10.2; DEC-14; §15.5

#### 32.5 Module invariants

- An inspection never mutates the plan revision it pins; an active revision and its characteristics are read-only, and a change produces a new revision.
- A disposition is never deleted or change its decision after it is applied to stock; a reversal marks the original release disposition reversed and records a new `reverse_release` disposition that references it.
- A nonconformance is never deleted; an incorrect nonconformance is closed with a reason code from the tenant catalog and referenced by its successor.
- An inactive inspection plan never satisfies `RequiresInspection`, and a production-output inspection is on demand rather than automatic.
- Active release dispositions for an inspection never exceed the inspected quantity converted to the item base unit; `releasedQuantity` is the sum of active release quantities, and a reversal reduces that sum by the reversed latest release.
- No inspection reaches status Passed or Failed without a result for every required characteristic of its pinned revision.
- Quality stores no stock quantity, stock status, or valuation value; the only stock effect Quality produces is an `ApplyDisposition` request validated by Inventory.

#### 32.6 Published integration events

| Event or contract | Direction | Counterpart | Payload essential fields |
|---|---|---|---|
| `InspectionOpened` | Outbound | Inventory, Manufacturing, Reporting | inspectionId, sourceEventId, sourceType, itemId, legalEntityId, lotId, planRevisionId, status |
| `InspectionPlanDeactivated` | Outbound | Reporting | inspectionPlanId, planNumber, itemId, legalEntityId, sourceType, previousStatus, status |
| `NonconformanceCorrected` | Outbound | Reporting | nonconformanceId, nonconformanceNumber, legalEntityId, itemId, priorStatus, status, correctionReasonCode, successorNonconformanceId, correctedBy |
| `InspectionCompleted` | Outbound | Inventory, Procurement, Manufacturing, Reporting | inspectionId, planRevisionId, status, failedCharacteristicCodes, inspectorId, completedAt |
| `NonconformanceRecorded` | Outbound | Inventory, Procurement, Sales, Reporting | nonconformanceId, itemId, legalEntityId, lotId, quantityAffected, reasonCode, detectedAt |
| `DispositionDecided` | Outbound | Inventory, Accounting, Reporting | nonconformanceId, dispositionType, quantity, targetStockStatus, decidedBy, decidedAt |
| `CorrectiveActionClosed` | Outbound | Reporting | correctiveActionId, nonconformanceIds, ownerId, dueDate, verificationNoteRef, closedAt |

#### 32.7 Consumed contracts and events

| Event or contract | Direction | Counterpart | Payload essential fields |
|---|---|---|---|
| `GetLotContext` | Inbound | Inventory | lotId, itemId, legalEntityId, warehouseId, storageLocationId, stockStatus, quantityOnHand |

## 33. Accounting

Accounting owns the chart of accounts, posting rules, journals and the general ledger, the AP and AR subledgers, cash and bank reconciliation, tax postings, fiscal periods, control-account reconciliation, and financial statements. It is the only writer of financial records: every operational module submits facts through `PostOperationalEvent` inside its own database transaction, and Accounting either posts or rejects. Reporting reads Accounting at request time and holds no posting path. Foreign currency conversion, standard cost, consolidation with eliminations, and budgeting are outside this clause.

#### 33.1 Purpose and scope

The clause specifies how a tenant's legal entities obtain a chart of accounts, how source events become balanced journal entries, how supplier and customer open items are maintained, how cash and bank statements are reconciled, how tax is computed and recorded, how fiscal periods open and close, how control accounts are proven against subledgers, and how statements are produced. It covers the synchronous posting contract consumed by Procurement, Inventory, Manufacturing, and Sales, and the events Accounting publishes to Reporting and the source modules. Account determination for a source event is configuration, never code: posting rules carry the account pairs and the version that produced each entry.

Out of scope for MVP: multi-currency translation and revaluation, standard-cost variance analysis, intercompany eliminations, budget-to-actual comparison, fixed assets, and payroll.

#### 33.2 Actors

| Actor | Description |
| --- | --- |
| Accounting manager | Configures the chart of accounts, control accounts, posting rules, and document series |
| Financial accountant | Posts manual journals, records supplier invoices and customer receipts, runs supplier payments |
| Accounts payable clerk | Records supplier invoices and executes supplier payment runs |
| Accounts receivable clerk | Issues customer invoices from deliveries and records customer receipts |
| Controller | Reviews reconciliations, posts manual journals under segregation rules, closes and reopens fiscal periods |
| Auditor | Read-only access to entries, source-document traces, subledger reports, and audit records |
| Inventory module | System actor submitting stock postings and valuation changes for posting |
| Manufacturing module | System actor submitting production cost facts and WIP movements for posting |
| Procurement module | System actor submitting receipt accruals, supplier invoices, and payment facts |
| Sales module | System actor requesting customer invoices and querying AR exposure |
| Reporting module | System actor reading posted entries, statements, and open items |
| Scheduler | System actor running control reconciliation, period checks, and projection refresh |

#### 33.3 Use cases

#### UC-ACC-01 — Configure the chart of accounts

**Primary actor.** Accounting manager
**Trigger.** Tenant provisioning completes or a new legal entity requires a chart of accounts.
**Preconditions.**
- The user holds `accounting.chart.configure` for the legal entity.
- The legal entity exists with one base currency.
**Main flow.**
1. The manager selects the legal entity and the chart-of-accounts template.
2. The system proposes the template accounts with an account type and normal balance.
3. The manager adds account codes, names, and the control-account roles for inventory, WIP, production variance, AP, AR, and tax.
4. The system validates account-code uniqueness per legal entity and the five permitted account types.
5. The system saves the accounts and returns the count of active accounts.
**Alternate flows.**
- 4a. A duplicate account code in the same legal entity is rejected with `ACCOUNTING_ACCOUNT_CODE_DUPLICATE` and no account is written.
- 4b. An account type outside the five permitted values is rejected with `ACCOUNTING_ACCOUNT_TYPE_INVALID`.
**Postconditions.**
- Accounts exist with type, normal balance, and control-account role, and the configuration change is audited.
**Requirements.** REQ-ACC-007, REQ-ACC-008

#### UC-ACC-02 — Configure a posting rule

**Primary actor.** Accounting manager
**Trigger.** A source event type requires account determination for a legal entity.
**Preconditions.**
- The chart of accounts is active for the legal entity.
- The user holds `accounting.postingrule.configure` for the legal entity.
**Main flow.**
1. The manager selects the legal entity and the source event type.
2. The system lists the active rule version and its debit and credit targets, and exposes every retained rule version through `GET /api/v1/posting-rules/{postingRuleId}/versions` with rule id, version, debit and credit account codes, control account code, effective and superseded timestamps, and active flag.
3. The manager selects debit and credit accounts, including any control account the event touches.
4. The system validates that every targeted control account is configured for the legal entity.
5. The system saves the rule as version n+1, activates it for later postings, and retains version n for stored entries.
**Alternate flows.**
- 4a. A targeted control account has no configuration for the legal entity: the save is rejected with `ACCOUNTING_CONTROL_ACCOUNT_MISSING` and rule version count remains unchanged.
**Postconditions.**
- Rule version n+1 is active, version n is retained and readable, and the change is audited with actor and timestamp.
**Requirements.** REQ-ACC-004, REQ-ACC-008

#### UC-ACC-03 — Post an operational event

**Primary actor.** Inventory module
**Trigger.** A stock-affecting posting in a source module requires a financial entry.
**Preconditions.**
- The source document exists and holds a legal entity in the user's authorized scope.
- The source transaction is open and has not yet committed.
**Main flow.**
1. The source module calls `PostOperationalEvent` with legal entity, source document identity, amounts with currency, and an idempotency key.
2. The system resolves the open fiscal period and the active posting rule version for the event type and legal entity.
3. The system validates amount signs, currency, and the idempotency key.
4. The system creates the balanced journal entry with source module, document type, document identifier, rule version, and correlation ID.
5. The system returns the entry number and line identifiers, and writes the `JournalPosted` outbox event.
**Alternate flows.**
- 2a. The posting date falls in a closed period: the call is rejected with `ACCOUNTING_PERIOD_CLOSED` and the source transaction rolls back.
- 3a. The idempotency key was already used: the call returns the original entry number and creates no second entry.
- 3b. A debit line carries a negative amount: the call is rejected with `ACCOUNTING_AMOUNT_SIGN_INVALID`.
- 4a. The generated entry does not balance: the call is rejected with `ACCOUNTING_UNBALANCED`.
**Postconditions.**
- Exactly one posted entry exists per source document version, the source transaction commits only after the entry is stored, and the entry is queryable by source document.
**Requirements.** REQ-ACC-001, REQ-ACC-003, REQ-ACC-004, REQ-ACC-005, REQ-ACC-006, REQ-ACC-015, REQ-ACC-022

#### UC-ACC-04 — Post a manual journal

**Primary actor.** Financial accountant
**Trigger.** An accrual, correction, or reclassification is required outside an operational event.
**Preconditions.**
- The user holds `accounting.journal.create` for the legal entity.
- The legal entity has an open fiscal period covering the document date.
**Main flow.**
1. The accountant creates a draft journal with document date, reason, and at least two lines.
2. The system validates each account is active for the legal entity and the entry balances in the base currency.
3. The system assigns the next number from the manual-journal series.
4. When the legal entity has an active `journal_entry` approval configuration with `segregation_required` = `true` effective on or before the entry date, a poster distinct from the creator posts the journal; when no such configuration exists or `segregation_required` is `false`, the creator may post.
5. The system posts the entry and returns the entry number and total debit.
**Alternate flows.**
- 2a. A line carries a currency other than the legal-entity base currency: the journal is rejected with `ACCOUNTING_CURRENCY_UNSUPPORTED`.
- 2b. Debit total differs from credit total: the journal is rejected with `ACCOUNTING_UNBALANCED` and stays `Draft`.
- 2c. A line targets a receivable, payable, inventory, WIP, GR/IR, or production-variance control account: the journal is rejected with `ACCOUNTING_MANUAL_JOURNAL_ACCOUNT_RESTRICTED` and stays `Draft`; those accounts post only from their source documents.
- 2d. The reason is empty: the journal is rejected with `ACCOUNTING_REASON_REQUIRED`.
- 4a. The creator attempts the post while the legal entity's active `journal_entry` approval configuration requires segregation: the post is rejected with `WORKFLOW_SELF_APPROVAL_FORBIDDEN` and the journal stays `Draft`.
**Postconditions.**
- The entry is posted and immutable, the series number is consumed, and the entry appears in the ledger for its period.
**Requirements.** REQ-ACC-001, REQ-ACC-003, REQ-ACC-007, REQ-ACC-024

#### UC-ACC-05 — Reverse a journal entry

**Primary actor.** Financial accountant
**Trigger.** A posted entry requires correction in an open period.
**Preconditions.**
- The original entry is `Posted` and its legal entity is in the user's scope.
- The reversal date falls in the open fiscal period.
**Main flow.**
1. The accountant searches the original entry by entry number or source document.
2. The system displays the entry lines, source document, and posting rule version.
3. The accountant enters the reversal date and a reason.
4. The system creates a mirrored entry with a new entry number and `reverses_entry_id` set to the original.
5. The system returns the reversal entry number and writes the `JournalReversed` outbox event.
**Alternate flows.**
- 1a. The accountant attempts to edit the original entry: the attempt is rejected with `ACCOUNTING_POSTED_IMMUTABLE` and stored amounts are unchanged.
- 4a. The reversal date falls in a closed period: the reversal is rejected with `ACCOUNTING_PERIOD_CLOSED` and no entry is written.
**Postconditions.**
- The original retains its number and `Posted` status, the mirrored entry references it, and both entries are visible in the period ledger.
**Requirements.** REQ-ACC-002, REQ-ACC-003

#### UC-ACC-06 — Record a supplier invoice

**Primary actor.** Accounts payable clerk
**Trigger.** A supplier invoice arrives for a purchase order receipt.
**Preconditions.**
- The supplier exists for the tenant and the legal entity.
- The user holds `accounting.supplierinvoice.create` for the legal entity.
**Main flow.**
1. The clerk selects the legal entity and supplier; when the user holds `procurement.read` at the legal entity the form offers that supplier's issued, partially received, or fully received purchase orders and their goods receipts for the entity, and the clerk enters supplier invoice number, invoice date, due date, optional purchase order and receipt links, and lines with tax codes.
2. The system resolves the three-way match reference from the purchase order and the receipt.
3. The system computes tax per line using the tax code's inclusive or exclusive flag, validates every amount against the base currency, and rejects a line without a tax code with `ACCOUNTING_TAX_CODE_MISSING`.
4. The clerk may link a purchase order and goods receipt selected from the supplier's eligible documents; recording a draft supplier invoice never requires a pre-existing match reference or overrides the posting gate.
5. The system records the draft supplier invoice; posting proceeds only after the procurement three-way match evaluation and posting gate of UC-ACC-07 pass, with one AP journal entry, tax transactions, and the `PI` series number stored.
**Alternate flows.**
- 2a. A supplier invoice recorded without a purchase order or receipt stores its lines in Draft; posting evaluates unmatched lines as exceptions and rejects with `PROCUREMENT_MATCH_EXCEPTION_OPEN` until the exception is cleared through `POST /api/v1/supplier-invoices/{supplierInvoiceId}/match-result/clear` under `procurement.match.override` with a reason.
- 3a. A line references an unknown or inactive tax code: the invoice is rejected with `ACCOUNTING_TAX_CODE_NOT_FOUND`.
- 5a. The supplier and supplier invoice number already exist: the call returns the original entry with `duplicate` = `true` and writes no second entry.
- 5b. The document corrects an earlier invoice: a credit note posts under `SCN` with `corrects_invoice_id` set, and a debit note posts under `SDN` with `corrects_invoice_id` set.
**Postconditions.**
- The AP entry is posted with outstanding amount and due date, tax transactions reference the journal entry and source lines, and `SupplierInvoicePosted` is written to the outbox.
**Requirements.** REQ-ACC-009, REQ-ACC-010, REQ-ACC-014, REQ-ACC-025

#### UC-ACC-07 — Post a three-way matched supplier invoice

**Primary actor.** Accounts payable clerk
**Trigger.** A received purchase order line is invoiced by the supplier.
**Preconditions.**
- A goods receipt exists for the purchase order line.
- The legal-entity procurement match tolerances apply, defaulting to zero when no settings row exists.
**Main flow.**
1. The clerk selects the purchase order line and the goods receipt.
2. The system evaluates `IProcurementMatching.Evaluate` with the invoice lines, invoice supplier id, and referenced purchase order or receipt, verifies the purchase order belongs to the supplier, converts invoice quantities into the purchase order line unit of measure with prices normalized consistently, and compares ordered, accepted received, and projected invoiced quantity and price against the legal-entity tolerances.
3. The clerk reviews each difference; any line in `exception` is cleared before posting through `POST /api/v1/supplier-invoices/{supplierInvoiceId}/match-result/clear` under `procurement.match.override` with a non-empty per-line reason, which moves the cleared lines to `passed` and stores the override evidence.
4. The system posts the invoice with the match reference and posting rule version stored on the journal entry, then calls `PurchaseOrderInvoicing.RecordSupplierInvoice` to accumulate invoiced quantity and weighted unit price in the purchase order line unit of measure without clearing prior overrides or exceeding ordered quantity.
5. The system returns the entry number and the source-document link; a replay returns the original entry without duplicating the match or journal entry.
**Alternate flows.**
- 2a. A quantity or price difference exceeds tolerance without a cleared exception: posting is rejected with `PROCUREMENT_MATCH_EXCEPTION_OPEN` and no AP entry is written; posting never accepts a posting-time override reason.
- 2b. The referenced purchase order belongs to another supplier: evaluation is rejected with `PROCUREMENT_SUPPLIER_ORDER_MISMATCH` and no match or AP entry is written.
- 3a. The actor lacks `procurement.match.override` at the invoice legal entity while clearing an exception: clearing is rejected with `PROCUREMENT_MATCH_OVERRIDE_FORBIDDEN`.
- 4a. The posting date falls in a closed period: the invoice is rejected with `ACCOUNTING_PERIOD_CLOSED`.
- 4b. The supplier invoice identity already exists: the posting is rejected with `ACCOUNTING_DUPLICATE_INVOICE` and the original entry number is returned.
**Postconditions.**
- The entry retains `match_reference_id` and is reachable from the purchase order line through the source-document query.
**Requirements.** REQ-ACC-009, REQ-ACC-010, REQ-ACC-022

#### UC-ACC-08 — Run a supplier payment

**Primary actor.** Accounts payable clerk
**Trigger.** Supplier payment run or a manual payment for a due invoice.
**Preconditions.**
- The bank account and legal entity are in the user's scope.
- Open supplier invoices exist for the supplier.
**Main flow.**
1. The clerk selects the supplier, legal entity, bank account, and payment date.
2. The system lists open invoices with outstanding balances and due dates.
3. The clerk allocates the payment amount across one or more invoices.
4. The system validates each allocation against the invoice outstanding amount and the base currency.
5. The system posts the payment entry, stores one allocation row per invoice, and updates invoice statuses.
**Alternate flows.**
- 4a. An allocation exceeds the invoice outstanding amount: the payment is rejected with `ACCOUNTING_PAYMENT_EXCEEDS_BALANCE` and no entry is written.
- 4b. The payment date falls in a closed period: the payment is rejected with `ACCOUNTING_PERIOD_CLOSED`.
**Postconditions.**
- Allocated invoices move to `PartiallyPaid` or `Paid`, the payment entry is posted, and `SupplierPaymentPosted` is written to the outbox.
**Requirements.** REQ-ACC-011

#### UC-ACC-09 — Issue a customer invoice

**Primary actor.** Accounts receivable clerk
**Trigger.** A goods issue is posted and Sales requests the invoice.
**Preconditions.**
- The delivery exists for the tenant and legal entity with a posted goods issue.
- The item is priced and the customer has a tax code for the legal entity.
**Main flow.**
1. The system receives `CustomerInvoiceRequested` carrying the delivery identifier, payment terms code, and tax registration.
2. The system loads the payment-term net days and due-date rule from Master Data and computes the due date from the invoice date; price, tax code rate, and inclusive flag are resolved per line.
3. The system creates the invoice with the `SI` series number, `source_delivery_id`, payment terms, and tax registration.
4. The system posts revenue, output tax, and AR in one balanced entry carrying `source_delivery_id` and persists tax transactions per line. Cost of goods sold remains recognized on the goods-issue entry; the invoice posts no second cost of goods sold.
5. The system returns the invoice number and outstanding amount, and writes `CustomerInvoicePosted` to the outbox.
**Alternate flows.**
- 1a. The delivery identifier was already invoiced: the system returns the original invoice number and creates no second entry.
- 2a. An amount carries a currency other than the legal-entity base currency: the invoice is rejected with `ACCOUNTING_CURRENCY_UNSUPPORTED`.
- 2b. A line has no tax code for the legal entity: the invoice is rejected with `ACCOUNTING_TAX_CODE_MISSING`.
- 2c. A payment terms code has no active Master Data payment term: the invoice is rejected with `MASTERDATA_PAYMENT_TERM_UNKNOWN`.
- 5a. The invoice requires correction: a credit note posts under the `CRN` series with `corrects_invoice_id` set to the invoice.
**Postconditions.**
- The invoice is `Issued` with outstanding amount equal to gross amount, its journal entry is reachable by delivery, tax transactions exist for each line, and AR exposure includes the invoice's open amount.
**Requirements.** REQ-ACC-013, REQ-ACC-014, REQ-ACC-015, REQ-ACC-022, REQ-ACC-025

#### UC-ACC-10 — Record a customer receipt and settle invoices

**Primary actor.** Accounts receivable clerk
**Trigger.** A customer remittance arrives for one or more open invoices.
**Preconditions.**
- The customer holds open invoices in the legal entity.
- The bank account is active for the legal entity.
**Main flow.**
1. The clerk records the receipt with bank account, received amount, and value date.
2. The system lists open customer invoices with outstanding amounts.
3. The clerk allocates the receipt across one or more invoices.
4. The system posts the receipt entry and stores one allocation row per invoice.
5. The system keeps any unapplied remainder as an on-account balance for the partner and returns the receipt number.
**Alternate flows.**
- 3a. An allocation exceeds the invoice outstanding amount: the allocation is rejected with `ACCOUNTING_ALLOCATION_EXCEEDS_BALANCE` and the invoice outstanding amount is unchanged.
- 3b. No invoice is selected: the full amount is stored as on-account balance with 0 allocation rows.
**Postconditions.**
- Settled invoices move to `PartiallyPaid` or `Paid`, the receipt entry is posted, and `CustomerReceiptPosted` is written to the outbox with the unapplied amount.
**Requirements.** REQ-ACC-012

#### UC-ACC-11 — Reconcile a bank statement

**Primary actor.** Financial accountant
**Trigger.** A bank statement file is imported for a bank account.
**Preconditions.**
- The bank account belongs to the legal entity and one general-ledger cash account.
- The statement carries opening and closing balances and at least one line.
**Main flow.**
1. The accountant imports the statement with opening balance, closing balance, and line value dates.
2. The system matches each statement line to at most one payment or receipt of the same bank account and amount.
3. The system computes difference as closing balance minus matched total and lists unmatched lines with amount and value date in the reconciliation response.
4. The accountant reviews the difference and unmatched list and confirms the reconciliation.
5. The system closes the statement when the difference is 0.0000, even when unmatched lines remain, and stores the reconciliation record.
**Alternate flows.**
- 2a. No payment or receipt matches a line: the line keeps `match_status` = `Unmatched` and appears in the reconciliation response's unmatched line list.
- 5a. Statement closing balance minus matched total is not zero: closure is rejected with `ACCOUNTING_RECONCILIATION_DIFFERENCE` and the statement stays `Open`.
**Postconditions.**
- The statement is `Closed` with matched total, unmatched line count, unmatched lines listed, and difference 0.0000, or it stays `Open` with an explicit difference.
**Requirements.** REQ-ACC-016, REQ-ACC-017

#### UC-ACC-12 — Close a fiscal period

**Primary actor.** Controller
**Trigger.** The month-end checklist starts for a legal entity.
**Preconditions.**
- The user holds `accounting.period.close` for the legal entity.
- The period to close is the single open period of the legal entity.
**Main flow.**
1. The controller opens the period close checklist for the legal entity and month; the checklist reports each check with its owner, status, blocker count, detail, and the AP, AR, inventory, and WIP control reconciliation rows without writing any table. The AP subledger includes posted supplier invoices, payments, and posted supplier credit notes (reducing AP) and debit notes (increasing AP) dated on or before the period-end date, and AP journal lines carry the partner dimension for those documents.
2. The system reports unposted posting requests, draft journals, open bank statements, and control-account differences for the period.
3. The controller resolves each blocking item; open bank statements are shown as an advisory check for Finance.
4. The system runs inventory valuation and WIP reconciliation and the AP and AR subledger reconciliation, storing one discrepancy line per mismatched partner or control role and publishing `ControlMismatchDetected`.
5. The controller confirms the close; the system stores the closing actor and UTC timestamp and writes `PeriodClosed`.
6. Opening the next period through `POST /fiscal-periods` closes the currently open period in the same transaction after evaluating its close checklist.
7. The controller reopens the immediately preceding period when a correction is required; when another period is open, that period must be the immediately next month, its close checklist must pass, and it is closed in the same transaction.
**Alternate flows.**
- 2a. Unposted posting requests or draft journals exist: the close is rejected with `ACCOUNTING_PERIOD_NOT_CLOSABLE` and the period stays `open`.
- 4a. An AP, AR, inventory, or WIP control difference exceeds 0.0100: the system writes 1 discrepancy line per mismatched partner or control role with `ACCOUNTING_CONTROL_MISMATCH`, reports both balances, and blocks the close.
- 4b. A control role has no active configured control account: the checklist row carries `ACCOUNTING_CONTROL_ACCOUNT_MISSING` and blocks the close.
- 6a. The currently open period fails its close checklist when the next period is opened: the open period stays `open`, the requested period is not opened, the discrepancies are stored, and the call is rejected with `ACCOUNTING_PERIOD_NOT_CLOSABLE`.
- 7a. The reopening target is not the immediately preceding period: the request is rejected with `ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED`.
- 7b. The user lacks `accounting.period.reopen`: the request is rejected with `PLATFORM_PERMISSION_DENIED` and no audit record is written.
- 7c. The currently open period fails its close checklist when reopening its predecessor: the open period stays `open`, the predecessor stays `closed`, and the call is rejected with `ACCOUNTING_PERIOD_NOT_CLOSABLE`.
**Postconditions.**
- The period is `closed` with a signed close record, or `open` again with 1 reopening audit record and `PeriodReopened` in the outbox.
- Opening a period while another period is open leaves exactly 1 period `open` and runs the same close checklist atomically for the previously open period.
**Requirements.** REQ-ACC-018, REQ-ACC-019, REQ-ACC-020, REQ-ACC-021, REQ-ACC-023, REQ-ACC-026

#### UC-ACC-13 — Produce a trial balance and financial statements

**Primary actor.** Controller
**Trigger.** A reporting request for a period range, or the month-end review.
**Preconditions.**
- The user holds `accounting.statement.read` for every legal entity in scope.
- The requested period range lies within retained data.
**Main flow.**
1. The controller selects the legal entity, period range, and statement type.
2. The system reads posted entries only and computes debit and credit totals per account.
3. The system returns the trial balance with total debits and total credits.
4. The system derives the balance sheet and income statement from the same posted entries.
5. The system returns tenant, legal-entity scope, currency, and as-of metadata with the statement.
**Alternate flows.**
- 2a. A draft journal exists in the range: it is excluded from every total and reported as 1 exclusion.
- 2b. Total debits differ from total credits: the statement is not returned and a defect is reported with `ACCOUNTING_UNBALANCED`.
**Postconditions.**
- The response carries trial balance totals, statement lines, and the scope metadata block, with no write to any table.
**Requirements.** REQ-ACC-018, REQ-ACC-023, REQ-ACC-026

#### 33.4 Functional requirements

#### REQ-ACC-001 — A journal entry balances before posting

**Requirement.** The system shall reject a journal entry whose total debits differ from its total credits in the legal-entity base currency.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A manual journal with debit 100.0000 and credit 99.9999 is rejected with `ACCOUNTING_UNBALANCED` and 0 ledger rows are written.
- A journal with debit 250.0000 and credit 250.0000 posts 1 entry with 2 lines and status `Posted`.
**Source.** §11.2; DEC-06; IV-ACC-01

#### REQ-ACC-002 — Posted entries are immutable and corrected only by reversal

**Requirement.** The system shall preserve every posted journal entry unchanged and record corrections only through a mirrored reversal entry that references the original entry number.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- An update request against posted entry `MJ-2026-000042` fails with `ACCOUNTING_POSTED_IMMUTABLE` and the stored amounts remain 500.0000 debit and 500.0000 credit.
- A reversal of `MJ-2026-000042` creates entry `MJ-2026-000057` with `reverses_entry_id` = the original and the original status stays `Posted`.
- Reversing a system-generated entry (for example a goods-receipt posting) through this endpoint is rejected with `ACCOUNTING_POSTED_IMMUTABLE`; system entries are corrected through their source document.
**Source.** §16.2; DEC-28; IV-ACC-02

#### REQ-ACC-003 — No posting outside the single open period

**Requirement.** The system shall keep at most one open fiscal period per legal entity and reject every posting whose date lies outside that period.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With period 2026-07 open, a posting dated 2026-06-30 is rejected with `ACCOUNTING_PERIOD_CLOSED` and no entry is written.
- Opening period 2026-08 when 2026-07 is open and its close checklist passes closes 2026-07 in the same transaction, leaving exactly 1 period with status `open`.
- Opening the provisioned next month reuses its closed row when it has no journal entries and no signed close, setting it open, while a month with posted entries or a signed close is rejected with `ACCOUNTING_PERIOD_EXISTS`.
- Opening January of the next year creates the twelve monthly rows for that year before opening the month.
- Opening a month that is not immediately after the latest finalized period is rejected with `ACCOUNTING_PERIOD_OPEN_EXISTS` and leaves the open period unchanged.
**Source.** §11.2; DEC-23; IV-ACC-03

#### REQ-ACC-004 — Posting rules are versioned per event type and legal entity

**Requirement.** The system shall resolve the debit and credit accounts of an automated posting from the active posting rule for the source event type and legal entity and store the applied rule version on the resulting entry. Only event types in the registered source-event catalogue can be configured as posting rules.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Activating rule `GOODS_ISSUE` for legal entity 2 as version 4 makes the next posting store `posting_rule_version` = 4 on its entry.
- A posting that finds no active rule for `PRODUCTION_OUTPUT` and legal entity 3 is rejected with `ACCOUNTING_POSTING_RULE_MISSING` and writes 0 entries.
- Loading `GET /api/v1/posting-rules/{postingRuleId}/versions` for a rule with two versions returns both versions with rule id, version, debit and credit account codes, effective and superseded timestamps, and active flag; a caller lacking `accounting.read` at the rule legal entity is rejected with `PLATFORM_SCOPE_FORBIDDEN`.
**Source.** §11.2; DEC-15; IV-ACC-07

#### REQ-ACC-005 — Operational posting requests are validated and idempotent

**Requirement.** The system shall validate legal entity, currency, amount signs, period openness, and idempotency key on every `PostOperationalEvent` call and return the original posting result when the idempotency key is repeated.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A first call with key `inventory:goods-issue:GI-2026-000118:1` returns entry `MJ-2026-000201`; a second call with the same key returns the same entry number and creates 0 additional rows.
- A call carrying a negative amount on a debit line is rejected with `ACCOUNTING_AMOUNT_SIGN_INVALID` and writes 0 entries.
**Source.** §11.4; DEC-15; IV-ACC-06

#### REQ-ACC-006 — A rejected posting rolls back the source transaction

**Requirement.** The system shall return the typed rejection code to the caller and roll back the entire source transaction when Accounting rejects a posting, leaving no pending-posting record.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- When the posting is rejected, document `GR-2026-000044` has 0 stock ledger rows and 0 accounting entries after the rollback.
- The caller receives `ACCOUNTING_POSTING_FAILED` with `sourceDocumentId` = `GR-2026-000044` and HTTP status 409.
**Source.** §11.4; DEC-15; IV-ACC-01

#### REQ-ACC-007 — Accounts carry a type and a normal balance

**Requirement.** The system shall assign exactly one of asset, liability, equity, revenue, or expense and a normal balance to every chart-of-accounts account and reject a posting that moves a control account against its normal balance. The normal balance follows the account type: asset and expense accounts are debit, while liability, equity, and revenue accounts are credit; a mismatched normal balance is rejected with `ACCOUNTING_NORMAL_BALANCE_INVALID`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Account `5100` stores `type` = `expense` and `normal_balance` = `debit` after creation.
- The same account code can exist in two legal entities of one tenant; a duplicate code inside one legal entity is rejected with `ACCOUNTING_ACCOUNT_CODE_DUPLICATE`, and provisioning a legal entity seeds its own chart and posting rules without reusing another legal entity's accounts.
- Creating an expense account with `normal_balance` = `credit` is rejected with `ACCOUNTING_NORMAL_BALANCE_INVALID` and writes 0 accounts.
- A posting that credits control account `1200` with a debit normal balance from 0.0000 is rejected with `ACCOUNTING_ENTRY_DIRECTION_INVALID` and writes 0 entries.
**Source.** §11.1; DEC-06; IV-ACC-01

#### REQ-ACC-008 — Control accounts are configured before use

**Requirement.** The system shall require a configured control account per legal entity for inventory, WIP, production variance, AP, AR, and tax before a posting rule targets it.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Saving a posting rule that targets inventory control with no configuration for legal entity 4 is rejected with `ACCOUNTING_CONTROL_ACCOUNT_MISSING` and stores 0 rule versions.
- After account `1300` is configured as the WIP control for legal entity 1, the same rule saves version 1 with `control_account_code` = `1300`.
**Source.** §11.2; DEC-20; IV-ACC-05

#### REQ-ACC-009 — A supplier invoice needs a cleared three-way match before posting

**Requirement.** The system shall evaluate the procurement three-way match for every supplier invoice before posting, require the referenced purchase order to belong to the invoice supplier, normalize quantities and prices to the purchase order line unit of measure, reject any open `exception` line with `PROCUREMENT_MATCH_EXCEPTION_OPEN` regardless of posting-time override input, allow clearing exception lines only through the Procurement clear endpoint under `procurement.match.override` with a non-empty reason, store the match reference on the journal entry, and call `PurchaseOrderInvoicing.RecordSupplierInvoice` after posting.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Posting invoice `INV-8842` with a price variance outside tolerance and no cleared exception is rejected with `PROCUREMENT_MATCH_EXCEPTION_OPEN` and writes 0 AP entries.
- After clearing through the clear endpoint with `procurement.match.override` and reason "tolerance approved by controller", the match lines become `passed` with stored override evidence, invoice `INV-8842` posts 1 AP entry and its tax entry lines, the journal entry stores the match reference, and replaying the request creates no second journal entry or invoiced quantity.
**Source.** §7.4; §11.2; IV-ACC-04

#### REQ-ACC-010 — Duplicate supplier invoices resolve to the original entry

**Requirement.** The system shall treat supplier and supplier invoice number as the supplier invoice identity and return the original journal entry when a duplicate submission arrives.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A second submission of supplier invoice `SUP-77120` returns supplier invoice `PI-2026-000310` with `duplicate` = `true` and the AP entry count for that invoice stays 1.
- A submission with the same supplier and number but a different amount of 999.0000 is rejected with `ACCOUNTING_DUPLICATE_INVOICE` and writes 0 rows.
**Source.** §11.2; DEC-29; IV-ACC-06

#### REQ-ACC-011 — A payment application never exceeds invoice outstanding

**Requirement.** The system shall reject a payment application whose amount exceeds the outstanding balance of the invoice and store each application as an explicit allocation row.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Invoice `PI-2026-000091` with outstanding 400.0000 rejects an application of 400.0001 with `ACCOUNTING_PAYMENT_EXCEEDS_BALANCE` and leaves outstanding at 400.0000.
- Applications of 150.0000 and 250.0000 against that invoice leave outstanding 0.0000 and status `Paid` with 2 allocation rows.
**Source.** §11.2; IV-ACC-04

#### REQ-ACC-012 — Customer receipts settle partially and hold unapplied cash on account

**Requirement.** The system shall allow a customer receipt to allocate to one or more invoices and keep any unapplied remainder as an on-account balance for the partner.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A receipt of 1,000.0000 allocated 600.0000 to invoice `SI-2026-000201` leaves that invoice `Paid` and partner `C-1042` on-account balance 400.0000.
- A receipt of 250.0000 allocated 100.0000 to `SI-2026-000201` and 150.0000 to `SI-2026-000202` creates 2 allocation rows and 1 journal entry.
**Source.** §11.2; DEC-21; IV-ACC-04

#### REQ-ACC-013 — One customer invoice per delivery, posting revenue, tax, and AR

**Requirement.** The system shall create exactly one customer invoice per delivery identifier, derive its due date from the invoice date and the customer's payment-term days read from Master Data, post revenue, output tax, and Accounts Receivable in one balanced journal entry carrying `source_delivery_id`, and leave cost of goods sold recognized at goods issue without posting COGS again on the invoice.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Goods issue `GI-2026-000501` produces invoice `SI-2026-000310` with `source_delivery_id` = `GI-2026-000501`, a due date derived from the payment-term net days, and 1 balanced entry carrying `source_delivery_id`; the invoice adds 0 cost-of-goods-sold lines because COGS was recognized at goods issue.
- An invoice dated 2026-11-01 for a customer whose payment term has 30 net days has `due_date` = 2026-12-01; changing the term's net days in Master Data changes the next invoice due date without a code change.
- A second invoice request for `GI-2026-000501` returns invoice `SI-2026-000310` and creates 0 additional entries.
**Source.** §9.2; DEC-21; IV-ACC-01

#### REQ-ACC-014 — Tax is computed per line and retains its basis

**Requirement.** The system shall compute tax per document line from the legal-entity tax code using the inclusive or exclusive flag and half-up rounding to the currency minor units, route the tax journal line and tax transaction to the tax code's configured active `account_id` when set (falling back to the legal entity's `tax_output` or `tax_input` control-account role only when the account is null), persist a posted tax transaction per supplier-invoice, customer-invoice, credit-note, supplier-note, and purchase-return line carrying the code, rate, recoverable flag, taxable amount, tax amount, applied account, and source line, and derive `GET /tax-reports` for a period from posted tax transactions. Creating a tax code with `accountId` requires an active account in the tenant chart of accounts and rejects an unknown or inactive account with `ACCOUNTING_ACCOUNT_MISSING`.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Two exclusive lines of 100.0000 USD with tax code rate 0.08250000 produce 16.5000 USD tax, 2 tax transaction rows, and a period tax report reading those rows.
- One inclusive line of 108.2500 USD with that rate produces tax 8.2500 USD and net line amount 100.0000 USD.
- Posting a supplier invoice, a customer invoice, and a customer credit note each persists tax transaction rows keyed by journal entry, tax code, and source line with the applied account; a report for the period sums those posted rows and excludes unposted documents.
- Two output tax codes mapped to different active accounts post their tax journal lines to their respective accounts; a tax code with no configured account falls back to the legal entity `tax_output` control account, and an account that is not active for the tenant is rejected with `ACCOUNTING_ACCOUNT_MISSING`.
- A document line without a tax code is rejected with `ACCOUNTING_TAX_CODE_MISSING` and writes no journal line or tax transaction.
- Correcting a tax code rate or routing account through `PUT /tax-codes/{id}` stores the new values under optimistic concurrency, and `GET /tax-reports` writes no outbox, audit, or ledger rows.
- Two tax codes mapped to the same jurisdiction report code aggregate under that report code in the tax report, each posted tax transaction carries the mapping snapshot from posting time, and correcting the mapping changes later postings only; the report states the jurisdiction and the net payable (output tax minus recoverable input tax).
**Source.** §11.2; DEC-06; DEC-22; DEC-45

#### REQ-ACC-015 — Non-base currency amounts are rejected

**Requirement.** The system shall reject any posting amount whose currency code differs from the legal-entity base currency and store the currency code on every amount row.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A journal line of 100.0000 EUR in a USD legal entity is rejected with `ACCOUNTING_CURRENCY_UNSUPPORTED` and writes 0 entries.
- A posted USD entry stores `currency_code` = `USD` on all of its lines.
**Source.** §11.2; DEC-07; IV-ACC-01

#### REQ-ACC-016 — Statement lines are matched to payments and receipts

**Requirement.** The system shall match each imported bank statement line to at most one payment or receipt of the same bank account and list every unmatched line with its amount and value date.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Importing a 14-line statement leaves 11 lines matched and 3 lines with `match_status` = `Unmatched` in the reconciliation report.
- A line of 250.0000 USD with value date 2026-11-30 appears in the report with both values when no payment references it.
**Source.** §11.2; IV-ACC-04

#### REQ-ACC-017 — A statement closes only at zero difference

**Requirement.** The system shall compute the statement difference as closing balance minus matched total and close a bank statement when that difference equals 0.0000 in the legal-entity currency, even when unmatched lines remain, returning the unmatched lines in the reconciliation response.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A statement with closing balance 12,500.0000 and matched total 12,499.9900 refuses closure with `ACCOUNTING_RECONCILIATION_DIFFERENCE` and keeps status `Open`.
- A statement with closing balance 12,500.0000, matched total 12,500.0000, and 2 unmatched lines closes with `status` = `Closed`, `unmatched_line_count` = 2, `difference` = 0.0000, and both unmatched lines listed in the response.
- When the difference reaches 0.0000 the statement status becomes `Closed` and `closed_at` is stored in UTC.
**Source.** §11.2; DEC-08; IV-ACC-04

#### REQ-ACC-018 — Statements are derived from posted entries only

**Requirement.** The system shall derive the trial balance and every financial statement only from posted journal entries within the requested period range.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A trial balance for 2026-01-01 to 2026-12-31 reports total debits equal to total credits at 4,812,300.0000 USD.
- A draft journal of 1,000.0000 USD dated 2026-09-15 changes no trial balance total for 2026-09.
**Source.** §11.2; DEC-24; IV-ACC-02

#### REQ-ACC-019 — Period close requires a clean period and records the closer

**Requirement.** The system shall close a fiscal period only when every blocking close checklist item is clear: zero unposted posting requests and zero draft journals in the period, and AP, AR, inventory, and WIP control reconciliations within 0.0100. The close checklist query reports each check with owner, status, blocker count, detail, and control rows without writing, and the close stores the closing actor and UTC timestamp on the signed close record.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A close attempt on 2026-10 with 2 unposted posting requests is rejected with `ACCOUNTING_PERIOD_NOT_CLOSABLE` and the period stays `open`.
- After both requests post, the close succeeds with `closed_by`, `closed_at`, and status `closed`, and 1 `PeriodClosed` event is written.
**Source.** §11.2; DEC-23; IV-ACC-03

#### REQ-ACC-020 — Reopening is restricted to the preceding period and audited

**Requirement.** The system shall reopen only the immediately preceding closed period and only for a user holding `accounting.period.reopen`, writing one audit record per reopening. When no period is open, only the latest closed period may be reopened. When another period is open, it must be the immediately following month, its close checklist must pass, and it is closed in the same transaction.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A user holding `accounting.period.reopen` reopens 2026-10 while 2026-11 is open, the status returns to `open`, and 1 audit record with action `accounting.period.reopen` is written.
- A reopening request for 2026-08 while 2026-10 is the latest closed period is rejected with `ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED` and writes 0 audit records.
**Source.** §11.2; DEC-23; DEC-25

#### REQ-ACC-021 — Valuation and WIP reconcile to control accounts

**Requirement.** The system shall compare inventory valuation and WIP balances with their configured control-account balances per legal entity and period, expose the comparison through the control reconciliation query and close checklist, and write one discrepancy line per mismatched control role or partner when the difference exceeds 0.0100.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Valuation 250,000.0000 against account `1200` at 250,000.0100 writes 0 discrepancy lines.
- Valuation 250,000.0000 against account `1200` at 250,000.0200 writes 1 line with `ACCOUNTING_CONTROL_MISMATCH` naming both balances.
- A scheduled background reconciliation runs every five minutes for each open fiscal period, replacing that period's discrepancy lines and publishing `ControlMismatchDetected` for mismatches without waiting for a period-close attempt.
**Source.** §11.4; DEC-20; IV-ACC-05

#### REQ-ACC-022 — Every entry is traceable to its source

**Requirement.** The system shall store source module, document type, document identifier, posting rule version, and correlation ID on every journal entry, store `source_delivery_id` on customer-invoice entries, and answer source-document and delivery queries with every entry derived from that source.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A query by source document `GR-2026-000044` returns 2 entries, each with `source_module` = `Inventory` and `posting_rule_version` = 2.
- A manual journal entry stores `source_module` = `Accounting`, `document_type` = `ManualJournal`, and its correlation ID, and the source-document query returns it as 1 row.
- A customer invoice journal carries `source_delivery_id` and is returned by the delivery query for that goods issue; the journal posting event carries the same `postingRuleVersion` and delivery identifier.
**Source.** §11.4; DEC-15; IV-ACC-07

#### REQ-ACC-023 — AP and AR control balances equal the subledger

**Requirement.** The system shall provide `GET /api/v1/reconciliations/control-balances` and the period close checklist to compare each AP and AR control-account balance with the subledger balance per partner and legal entity, where the AP subledger sums posted supplier invoices, supplier payments, and posted supplier notes dated on or before the period-end date (credit notes reduce AP, debit notes increase AP) and the AR subledger sums posted customer invoices and receipts, and to compare inventory and WIP controls with their subledger or valuation balances, returning the difference and a status per row.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- For legal entity 1 at 2026-12-31, AP control 480,000.0000 and open supplier items 480,000.0000 return 1 row with difference 0.0000.
- A supplier invoice posted without its payment item returns 1 row with partner `S-2210` and difference 75.0000.
- A posted supplier credit note and a posted supplier debit note both carry partner dimensions on their AP journal lines, so the AP control balance equals the per-partner subledger and the period close checklist reports 0 differences.
**Source.** §11.2; DEC-24; IV-ACC-04

#### REQ-ACC-024 — Manual journals carry reason, series number, and a distinct poster

**Requirement.** The system shall require a reason, a document series number, and, when the legal entity has an active `journal_entry` approval configuration with `segregation_required` = `true` effective on or before the entry date, a poster distinct from the creator before a manual journal posts; with no active configuration or `segregation_required` = `false`, the creator may post.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A manual journal with an empty reason is rejected with `ACCOUNTING_REASON_REQUIRED` and stores 0 draft rows.
- With no active `journal_entry` approval configuration or `segregation_required` = `false`, the creator posts the manual journal and it becomes `Posted`.
- Under segregation, a creator who attempts the post receives `WORKFLOW_SELF_APPROVAL_FORBIDDEN` and the journal stays `Draft` with number `MJ-2026-000018` allocated.
**Source.** §11.2; DEC-16; DEC-17

#### REQ-ACC-025 — Debit and credit notes reference the corrected invoice

**Requirement.** The system shall post customer credit notes under `CRN`, supplier credit notes under `SCN`, and supplier debit notes under `SDN`, require a reference to the corrected invoice, reject a missing reference with `ACCOUNTING_NOTE_SOURCE_REQUIRED`, persist tax transactions on posting, reduce AP and the corrected invoice outstanding on a supplier credit note, and increase AP on a supplier debit note.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A customer credit note of 220.0000 USD against invoice `SI-2026-000310` posts with document number `CRN-2026-000007`, reduces the invoice open amount once without double subtraction, and updates invoice status to `Paid` when open amount reaches zero.
- A supplier credit note against invoice `PI-2026-000310` posts with document number `SCN-2026-000012`, debits AP, reduces the corrected invoice outstanding amount, and writes tax transactions; a supplier debit note posts with `SDN-2026-000004` and increases AP.
- A customer or supplier note saved without `corrects_invoice_id` is rejected with `ACCOUNTING_NOTE_SOURCE_REQUIRED` and writes 0 journal lines.
**Source.** §11.2; DEC-16; IV-ACC-02

#### REQ-ACC-026 — Monthly periods exist per legal entity with queryable status

**Requirement.** The system shall generate 12 monthly fiscal periods for the current year at tenant provisioning and return the open or closed status of each period in a period-range query.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Provisioning tenant `T-2214` creates 12 periods per legal entity with `period_month` values 2026-01 to 2026-12.
- A range query for 2026-01 to 2026-06 on legal entity 2 returns 6 rows with status `closed` for 2026-01 to 2026-05 and `open` for 2026-06.
**Source.** §11.2; DEC-08; DEC-23

#### REQ-ACC-027 — Purchase return crediting persists one atomic journal and input-tax reversal

**Requirement.** The system shall post purchase-return crediting as one transaction that persists a single journal through `IPurchaseReturnCrediting.CreditReturn` whether or not a posted supplier invoice exists, debits AP with partner dimensions when a posted invoice exists or GR/IR otherwise, credits Inventory once, and reverses input tax to the tax code's routed account while writing negative-taxable and negative-tax tax transaction rows tied to the journal and purchase return; replaying the same purchase return or idempotency key returns the original journal number without a second journal or tax transaction.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A purchase return against a receipt with no posted supplier invoice persists 1 journal (GR/IR debit, Inventory credit, and input tax credit when the order line resolves a tax code), negative input-tax transactions, and no AP change.
- A purchase return against a posted supplier invoice debits AP with partner dimensions, reduces the invoice open amount once, and persists the tax reversal; replaying the return returns the original document number and writes no additional rows.
- The journal, tax transactions, and invoice update commit or roll back together.
**Source.** §7.2; §11.2; DEC-14; IV-ACC-01

#### 33.5 Module invariants

- No journal entry is posted while its debit total differs from its credit total.
- No posted entry is edited or deleted; correction exists only as a reversal entry referencing the original number.
- No posting carries a date in a closed period or outside the single open period of its legal entity.
- No entry exists without a source document reference or, for a manual journal, a stored reason.
- No AP, AR, inventory, WIP, variance, or tax control balance is reported at period close without subledger or valuation corroboration.
- No repeated posting request, in any module, produces a second journal entry or a second allocation row.

#### 33.6 Published integration events

| Event or contract | Direction | Counterpart | Payload essential fields |
| --- | --- | --- | --- |
| `JournalEntryPosted` | Published | Reporting, source modules | `eventId`, `tenantId`, `legalEntityId`, `journalEntryId`, `documentNumber`, `sourceModule`, `sourceType`, `sourceId`, `eventType`, `entryDate`, `currency`, `totalDebit`, `totalCredit`, `postingRuleVersion`, `occurredAt` |
| `JournalEntryReversed` | Published | Reporting | `eventId`, `tenantId`, `legalEntityId`, `journalEntryId`, `documentNumber`, `reversalEntryId`, `reversalNumber`, `postingRuleVersion`, `reason`, `reversalDate`, `occurredAt` |
| `SupplierInvoicePosted` | Published | Reporting, Procurement | `tenantId`, `supplierInvoiceId`, `supplierId`, `legalEntityId`, `outstandingAmount`, `currencyCode`, `dueDate`, `eventId` |
| `SupplierPaymentPosted` | Published | Reporting, Procurement | `tenantId`, `paymentId`, `supplierId`, `paidAmount`, `currencyCode`, `allocationCount`, `eventId` |
| `CustomerInvoicePosted` | Published | Reporting | `tenantId`, `customerInvoiceId`, `deliveryId`, `customerId`, `outstandingAmount`, `currencyCode`, `eventId` |
| `CustomerReceiptPosted` | Published | Reporting, Sales | `tenantId`, `receiptId`, `customerId`, `receivedAmount`, `unappliedAmount`, `currencyCode`, `eventId` |
| `PeriodClosed` | Published | Reporting, Platform | `tenantId`, `legalEntityId`, `periodId`, `periodMonth`, `closedBy`, `closedAt`, `eventId` |
| `PeriodReopened` | Published | Reporting, Platform | `tenantId`, `legalEntityId`, `periodId`, `periodMonth`, `reopenedBy`, `reopenedAt`, `eventId` |
| `ControlMismatchDetected` | Published | Reporting, Platform | `tenantId`, `legalEntityId`, `periodMonth`, `controlKind`, `controlAccountCode`, `partnerId`, `controlBalance`, `subledgerBalance`, `difference`, `eventId` |
| `IPostedJournalReader.HasPostedJournal(tenantId, legalEntityId)` | Published contract | Platform | Returns true when the legal entity has at least one posted journal entry; draft entries do not count |

#### 33.7 Consumed contracts and events

| Contract | Counterpart | Purpose |
| --- | --- | --- |
| `PostOperationalEvent` | Procurement, Inventory, Manufacturing | Synchronous posting inside the source transaction; returns entry number and lines or a typed rejection |
| `GetCreditExposure` | Sales | Returns open AR exposure per customer and legal entity at order confirmation |
| `RequestInvoice` | Sales | Issues one customer invoice per delivery identifier with payment terms code, tax registration, currency, and lines, idempotent by stored key; returns invoice number and net, tax, and total amounts |
| `GoodsReceiptPosted` | Inventory | Supplies the receipt facts for the supplier accrual and match reference |
| `GoodsIssuePosted` | Inventory | Supplies the delivery facts for cost of goods sold and inventory relief |
| `InventoryValuationChanged` | Inventory | Supplies the moving-average valuation amount for the relief and revaluation postings |
| `ProductionCostFactsReady` | Manufacturing | Supplies material, labor, machine, and overhead amounts for WIP and variance postings |
## 34. Reporting & Analytics

Reporting & Analytics owns the operational report views, the KPI definition registry, and the delegation layer that presents financial statements, control balances, and AR open items from Accounting. It reads operational posted records live within module-owned schemas as allowed by §12.2 and never reads Accounting tables directly: every Accounting figure crosses the module boundary through an Accounting read contract. Historical as-of reports reconstruct balances, open AR, and open purchase orders from immutable ledger, subledger, and document records as of the requested business date instead of returning current projections. Reporting holds no authoritative business fact of its own. Every figure it presents carries tenant, legal-entity scope, currency, as-of time, and data source. Reporting is read-only: it never posts, corrects, reverses, or approves anything, and it never becomes a write path for another module.

#### 34.1 Purpose and scope

The module owns the reporting areas of §12.1: inventory balances, movements, aging, and valuation; procurement spend, open purchase orders, and supplier delivery performance; sales fulfillment and outstanding invoices; production output, consumption, yield, scrap, and variance; lot genealogy and requirement traceability views; the KPI definition registry; and the report execution path that answers every request with the scope envelope required by §12.2. It also owns the refresh, replay, and reconciliation jobs that keep those read models trustworthy, and the access-scope evaluation that limits a report to the legal entities a caller is assigned to.

It does not own financial statement arithmetic, journal balances, tax figures, or AR open items: those are read from Accounting at request time (§11.4, DEC-24). It does not own stock quantities, which are the authority of posted Inventory movements (DEC-14), and it performs no currency translation because each legal entity posts in one base currency (DEC-07). Consolidation, intercompany elimination, and group currency translation are outside MVP scope and are registered as OI-002.

#### 34.1.1 KPI definition registry

Reporting owns the `reporting` schema and its `kpi_definitions` table (`code`, `formula`, `source_module`, `grain`, `refresh_interval_seconds`, `version`, `updated_at`). The migration seeds three definitions, and the reporting API exposes no operation that mutates the table:

| Code | Formula | Source module | Grain | Refresh interval (seconds) |
| --- | --- | --- | --- | --- |
| `supplier_on_time_delivery` | on-time accepted receipts ÷ posted accepted receipt lines × 100 | Procurement | supplier-month | 300 |
| `production_yield` | total output basis ÷ total actual input basis × 100 | Manufacturing | production-order | 300 |
| `scrap_rate` | scrap quantity ÷ order planned output quantity × 100 | Manufacturing | production-order-operation | 300 |

A KPI-bearing report loads the requested `kpi` code, or the report's default code when omitted, before executing any source query. An unknown requested code, a request naming a code that is not present in the registry, or a missing default definition is rejected with HTTP 422 `REPORTING_KPI_UNDEFINED`; no figures are returned. Every KPI response carries the resolved `kpi` object including `code`, `formula`, `sourceModule`, `grain`, `refreshIntervalSeconds`, `version`, and `updatedAt`.

#### 34.2 Actors

| Actor | Description |
| --- | --- |
| Warehouse manager | Reads inventory balance, movement, aging, and valuation reports for assigned warehouses. |
| Procurement manager | Reads spend, open purchase order, and supplier delivery performance reports. |
| Sales operations analyst | Reads fulfillment, backlog, and outstanding invoice reports. |
| Production planner | Reads output, yield, scrap, and variance reports for assigned facilities. |
| Quality engineer | Reads inspection history, lot genealogy, and requirement traceability views. |
| Controller | Reads financial statements, valuation reconciliation, and group summaries for assigned legal entities. |
| Report consumer | Any authenticated user holding `reporting.view` at the scope a report requests. |
| Reporting service | System actor; evaluates scope, executes report queries, and enforces the read-only contract. |
| Outbox consumer | System actor; consumes published integration events into read models. |
| Platform scheduler | System actor; triggers scheduled refresh, replay, and reconciliation jobs. |
| Accounting module | System actor; answers the statement, control-balance, and AR open-items read contracts. |

#### 34.3 Use cases

#### UC-RPT-01 — View the inventory balance and movement report

**Primary actor.** Warehouse manager
**Trigger.** The manager reconciles stock for one legal entity at month end.
**Preconditions.**
- The caller holds `reporting.view` at the requested legal entity.
- Inventory has posted at least one movement for the selected period.
**Main flow.**
1. The manager opens the inventory balance report and selects a legal entity, optional warehouse, optional item, and as-of date.
2. The system evaluates the caller's assignment scope and rejects any entity outside it.
3. The system cuts off every source row at the start of the next day of the as-of date in the legal entity's time zone (`posted_at < start_of_next_day(asOf, entityTimeZone)`). It reconstructs on-hand quantity and value per stock key from `inventory.stock_ledger_entries`, status buckets (`available`, `quality_hold`, `blocked`, and `in_transit`) from ledger status magnitudes, `scrap` quantity at `0.0000` value, last receipt date from posted receipt ledger entries (`goods_receipt`, `production_output`, `sales_return_receipt`), and `reserved` from reservation lifecycle records (`reservations.created_at` minus consumption and release records created before the same cutoff). Each row carries `itemCategoryId`, warehouse/item/lot/serial identity, and the entity's current base currency.
4. The system reconciles the reconstructed valuation total against the Accounting inventory control balance as of the same date through `IAccountingReporting.GetControlBalances` and returns the reconciliation section with `source: Accounting`.
5. The manager switches to the movement view and filters by item and warehouse over a posting date range.
6. The system returns movements with movement ID, direction (`in` or `out`), document reference, storage location, lot, quantity, value, `occurredAt`, `postedAt`, and a running balance per stock key.
7. The manager downloads the current result as CSV.
**Alternate flows.**
- 2a. A requested legal entity lies outside the caller's assignment: the request answers HTTP 403 `REPORTING_SCOPE_FORBIDDEN` with an empty report payload whose envelope has `rowCount: 0` and whose `rows` array is empty.
- 3a. A stock key has zero quantity at the cutoff: it is omitted from the result. Scrap stock is reported with quantity and zero value regardless of any legacy ledger value.
- 5a. The as-of date precedes the retained history start of 2021-01-01: the request is rejected with `REPORTING_DATA_UNAVAILABLE` and carries `retained_from: 2021-01-01` in the problem detail.
**Postconditions.** The manager holds a balance and movement view traceable to posted Inventory movements as of the requested date, with tenant, legal entities, currency, as-of, source, and freshness stated in the envelope.
**Requirements.** REQ-RPT-001, REQ-RPT-003, REQ-RPT-004, REQ-RPT-007, REQ-RPT-008

#### UC-RPT-02 — View stock aging and valuation

**Primary actor.** Controller
**Trigger.** The controller prepares the month-end inventory valuation.
**Preconditions.**
- The caller holds `reporting.view` at the requested legal entity.
- Inventory ledger entries and reservations exist for the entity up to the as-of date.
**Main flow.**
1. The controller selects the aging and valuation report, one legal entity, optional warehouse and item filters, and an as-of date.
2. The system selects stock keys from `inventory.stock_ledger_entries` cut off at `posted_at < start_of_next_day(asOf, entityTimeZone)` where the status bucket quantity is greater than 0.000000. `in_transit` is excluded from on-hand aging and `scrap` is valued at 0.0000.
3. The system reports each key with `itemCategoryId`, warehouse/location/lot/serial identity, status bucket, quantity, value, last receipt date derived from posted receipt entries before the cutoff, days since receipt, and bucket `0_30`, `31_60`, `61_90`, `91_180`, or `over_180`. The same cutoff and filters govern aging buckets and totals.
4. The system computes value from the as-of ledger value (moving average valuation per item in the entity's current currency), and totals value by bucket and by item category with the currency stated.
5. The system compares the reconstructed valuation total against the Accounting inventory control balance for the same legal entity and as-of date through `IAccountingReporting.GetControlBalances` and labels the reconciliation section `source: Accounting`.
6. The system returns the report with a reconciliation section.
**Alternate flows.**
- 2a. No stock key is on hand at the as-of date: the report returns 0 rows, 0 buckets, and a total of 0.0000 with HTTP 200.
- 6a. Valuation 1,250,000.0000 differs from the control balance 1,249,000.0000: the report returns `REPORTING_RECONCILIATION_MISMATCH` and adds a difference line of 1,000.0000.
- 6b. Accounting returns a typed failure or does not answer the control-balance read within 5 s: the request answers HTTP 503 `REPORTING_SOURCE_UNAVAILABLE` with an empty report payload whose envelope has `rowCount: 0` and empty `rows`, `buckets`, and zero-value reconciliation.
**Postconditions.** The controller holds a valuation view reconstructed at the requested cutoff that either reconciles to the control balance or discloses every difference on its own line.
**Requirements.** REQ-RPT-001, REQ-RPT-003, REQ-RPT-004, REQ-RPT-009

#### UC-RPT-03 — View procurement spend and supplier performance

**Primary actor.** Procurement manager
**Trigger.** The quarterly supplier review.
**Preconditions.**
- The caller holds `reporting.view` for every legal entity in scope.
- Purchase orders and goods receipts exist for the review window.
**Main flow.**
1. The manager selects the spend or performance report, a date range, legal entities, optional supplier filter, and, for performance, the `kpi` code (default `supplier_on_time_delivery`).
2. Spend aggregates ordered value per supplier from purchase orders whose effective issue or creation date falls in the period, and received value from lines of `procurement.goods_receipts` where `status = 'posted'`; received value and quantity use the accepted quantity `quantity - rejected_quantity` at line unit cost. Draft or unposted receipts are excluded, and period filtering uses the posted receipt business date (`COALESCE(posted_at, received_at)` converted to the entity time zone).
3. The system resolves the requested or default KPI definition from `reporting.kpi_definitions` before executing supplier performance. Unknown or missing codes reject with `REPORTING_KPI_UNDEFINED` and return no figures.
4. Supplier performance reads the same posted, accepted receipt lines, compares the posted receipt business date with the purchase-order line promised date, and returns per-supplier `receiptCount`, `onTimeCount`, `onTimePercentage`, `averageDaysLate`, and `reason` (`no_receipts` when zero), together with the `kpi` object carrying formula, source module, grain, refresh interval, version, and `updatedAt`.
5. The open purchase order report accepts legal entities, optional `supplierId`, and `asOf`. For each purchase-order line existing at the cutoff, received quantity is the sum of accepted quantities (`quantity - rejected_quantity`) from posted goods receipts whose posted or received time precedes `start_of_next_day(asOf, entityTimeZone)`, minus completed purchase returns posted before the same cutoff; invoiced quantity sums `procurement.purchase_order_invoice_lines` whose `effective_date` is on or before `asOf`; cancelled and waived quantities apply only when their recorded `cancelled_at` or `waived_at` precedes the cutoff. Lines with open quantity greater than 0 are returned with status, promised date, days overdue, open value, and as-of date derived from those reconstructed quantities, never from current PO projections. Pre-migration lines whose cancelled or waived quantity has no timestamp are treated as not yet cancelled or waived for historical dates; completed pre-migration returns use `created_at` as the effective timestamp.
6. The system states the as-of time, source, and row count in the envelope.
**Alternate flows.**
- 2a. A goods receipt is in draft or received status without posting, or a receipt line is fully rejected: it contributes 0 to spend and supplier performance.
- 3a. The KPI is absent from the definition table or the requested code is unknown: the request is rejected with `REPORTING_KPI_UNDEFINED` and returns no value.
- 5a. A supplier has 0 posted accepted receipts in the window: the KPI value is null with reason `no_receipts` and the receipt count is 0.
**Postconditions.** The manager holds a spend, open-PO, and performance view whose quantities exclude unposted and rejected receipts and whose every KPI value names the stored definition and the as-of time it was evaluated at.
**Requirements.** REQ-RPT-001, REQ-RPT-003, REQ-RPT-008, REQ-RPT-010

#### UC-RPT-04 — View sales fulfillment and outstanding invoices

**Primary actor.** Sales operations analyst
**Trigger.** The weekly fulfillment and collections review.
**Preconditions.**
- Sales orders and deliveries exist for the review window.
- The caller holds `reporting.view` on each included legal entity.
**Main flow.**
1. The analyst selects a date window, legal entities, and a customer group.
2. The system returns ordered, reserved, delivered, and invoiced quantities per order line from the Sales projections, with source `Sales`.
3. The system reports fulfillment lead time as whole days from order confirmation to goods issue.
4. The analyst opens the outstanding invoice report and selects an as-of date and legal entities.
5. The system reads AR open items from Accounting at request time through `IAccountingReporting.GetArOpenItems`, which reconstructs each invoice as of `asOf`: invoices with a non-draft status and `invoice_date <= asOf`, reduced by posted customer receipt allocations with `value_date <= asOf` and posted credit notes with `credit_date <= asOf`. Invoices with open amount greater than 0 are returned with gross amount, open amount, invoice date, due date, status (`posted` or `partially_paid`), days overdue, customer, document number, legal entity, and currency, and the section is labelled `source: Accounting`. Current credit-exposure calculations are not changed by this reconstruction.
6. The system flags invoices past their due date with days overdue and totals open amount per currency.
7. The system returns the envelope with as-of time and freshness per section.
**Alternate flows.**
- 1a. A requested legal entity lies outside the caller's assignment: the request answers HTTP 403 `REPORTING_SCOPE_FORBIDDEN` with an empty report payload whose envelope has `rowCount: 0` and empty `rows`.
- 5a. A receipt or credit note is posted after the requested as-of date: it is excluded from the as-of open amount. An invoice with zero open amount at the as-of date is omitted.
- 5b. Accounting returns a typed failure or does not answer within 5 s: the request answers HTTP 503 `REPORTING_SOURCE_UNAVAILABLE` with an empty report payload whose envelope has `rowCount: 0` and empty `rows`.
**Postconditions.** The analyst holds one view that keeps Sales-projected fulfillment figures separate from Accounting-sourced invoice figures reconstructed at the as-of date.
**Requirements.** REQ-RPT-001, REQ-RPT-002, REQ-RPT-003, REQ-RPT-006, REQ-RPT-010

#### UC-RPT-05 — View production output, yield, scrap, and variance

**Primary actor.** Production planner
**Trigger.** The weekly production review and the order-close review.
**Preconditions.**
- Production orders exist with reported operations for the selected facilities.
- Work-center rates are configured for the legal entity (DEC-20).
**Main flow.**
1. The planner selects legal entities, a reporting period, and, for KPI-bearing reports, optional `kpi` code. Only entities covered by the caller's `reporting.view` assignment are authorized.
2. Production output reads `production_report_outputs` joined through `production_reports` and `production_orders` for reports reported in the period. Rows carry item, lot ID/code, serial ID/code, order, status, UoM, planned output (order planned quantity × output line planned yield percentage, defaulting to 100% for the main output when unset), planned start/finish, completed time, actual output quantity (`actualQuantity`), scrap quantity, and per-order yield. Open orders in scope with zero output or no output lines appear with actual quantity 0.000000 and increment `openOrders`; they are excluded from the aggregate yield calculation.
3. Yield is computed per order as total output basis divided by total actual input basis multiplied by 100, rounded to 2 decimals (`MidpointRounding.AwayFromZero`). The aggregate `yieldPercent` is the sum of output bases divided by the sum of input bases across orders that have both positive, rounded to 2 decimals. For mixed output UoMs, the output basis uses the main output item lines in the order UoM (falling back to order-UoM output lines), and the input basis uses reported consumption sums when consumption has one UoM equal to the output basis UoM; otherwise the order planned quantity in the order UoM is the input basis. No unit conversion is invented, and `yieldPercentage` repeats the order yield on every row for that order.
4. Production scrap returns scrap and loss quantity grouped by production order, operation sequence, item, kind, and reason over the period. Each row includes `ratePercentage = scrap quantity ÷ order planned output quantity × 100` rounded to 2 decimals (0 when planned quantity is zero), and the report carries the resolved `scrap_rate` KPI definition.
5. Production variance returns planned versus consumed material, planned versus reported output, output variance, scrap, material cost, labor cost, machine cost, overhead cost, WIP value, output value, and variance value. For open orders, material cost includes both material-issue report movement values and `production_reports.consumption_value`, labor/machine/overhead follow the reported rates, and output value uses production report movement values so open and closed WIP match `ProductionOrderLifecycle.Close`. Closed orders use the stored close figures and variance.
6. The output and scrap reports state the KPI definitions used for yield (`production_yield`) and scrap rate (`scrap_rate`), including formula, source module, grain, refresh interval, version, and `updatedAt`.
**Alternate flows.**
- 2a. An order has no output recorded: it appears in `openOrders` and as a row with actual quantity 0.000000 and null yield, and is excluded from yield.
- 4a. An operation carries 0 scrap records: no scrap row is emitted; its scrap total is 0.000000 and the scrap rate is 0.00.
- 6a. A referenced KPI, or the default definition, is absent from `reporting.kpi_definitions`: the request is rejected with `REPORTING_KPI_UNDEFINED` and returns no figures.
**Postconditions.** The planner holds one view of output, yield, scrap, and variance whose figures trace to production reports, consumption values, and Inventory movements.
**Requirements.** REQ-RPT-001, REQ-RPT-003, REQ-RPT-006, REQ-RPT-010

#### UC-RPT-06 — View financial statements delegated to Accounting

**Primary actor.** Controller
**Trigger.** Month-end close and external reporting.
**Preconditions.**
- The legal entity has at least one closed fiscal period (DEC-23).
- The caller holds `reporting.view` covering the selected legal entity.
**Main flow.**
1. The controller selects statement type — balance sheet, income statement, or trial balance — the legal entity, and the fiscal period.
2. The system validates the period against the legal entity's fiscal calendar.
3. The system calls the Accounting statement read contract at request time with entity, period, and currency.
4. The system formats the returned account lines and totals without recomputation and labels the response `source: Accounting`.
5. The system attaches tenant, legal entities, currency, as-of, and source metadata.
6. The system returns the statement with 0 locally calculated figures.
**Alternate flows.**
- 2a. The selected period precedes the retained history start: the request is rejected with `REPORTING_DATA_UNAVAILABLE`.
- 3a. Accounting returns a typed failure or does not answer within 5 s: the request answers HTTP 503 `REPORTING_SOURCE_UNAVAILABLE` with an empty statement report whose envelope has `rowCount: 0`, 0 lines, 0 sections, and zero totals.
- 5a. A caller without an assignment covering the entity: the request answers HTTP 403 `REPORTING_SCOPE_FORBIDDEN` with an empty statement report whose envelope has `rowCount: 0`, 0 lines, 0 sections, and zero totals.
**Postconditions.** The controller holds a statement whose every figure originates from Accounting at request time and is labelled as such.
**Requirements.** REQ-RPT-002, REQ-RPT-003, REQ-RPT-004, REQ-RPT-006, REQ-RPT-007, REQ-RPT-009

#### UC-RPT-07 — View a group summary across legal entities

**Primary actor.** Controller
**Trigger.** The monthly group review across the tenant's legal entities.
**Preconditions.**
- A single role assignment at tenant or organization scope covers every requested legal entity (DEC-03).
- Every included legal entity has a closed fiscal month for the selected period.
**Main flow.**
1. The controller selects the group summary, the organization, a fiscal month, and a line set from inventory value, WIP, accounts receivable, accounts payable, and revenue.
2. The system validates that the caller's assignment covers every included legal entity.
3. The system validates that all included entities share one base currency.
4. The system sums each line across the included entities.
5. The system presents per-entity columns and the group total and marks `consolidation: false` and `eliminations: none`.
6. The system states the as-of time and the source of each line set.
**Alternate flows.**
- 1a. The request carries `consolidate: true`: it is rejected with `REPORTING_CONSOLIDATION_UNSUPPORTED` and no figures.
- 2a. One included entity lies outside the caller's assignment: the request answers HTTP 403 `REPORTING_SCOPE_FORBIDDEN` with an empty report payload whose envelope has `rowCount: 0` and empty `rows`.
- 3a. Included entities report in different base currencies: the request is rejected with `REPORTING_CURRENCY_MIXED` and no group total.
**Postconditions.** The controller holds a group total that equals the arithmetic sum of the entity figures, with elimination explicitly marked as not applied.
**Requirements.** REQ-RPT-002, REQ-RPT-003, REQ-RPT-005, REQ-RPT-006

#### UC-RPT-08 — View lot genealogy and requirement traceability

**Primary actor.** Quality engineer
**Trigger.** A customer complaint names a finished-goods lot.
**Preconditions.**
- Genealogy records exist for the lot, written at production receipt or at sales-return receipt (§15.5).
- The caller holds `reporting.view` on the legal entity that owns the lot.
**Main flow.**
1. The engineer enters the lot number, the legal entity, and the as-of date.
2. The system returns the lot's item, quantity, stock status, and receipt source document.
3. The system follows genealogy edges backward to input lots and production orders, to a maximum depth of 20 levels.
4. The system follows genealogy edges forward to output lots, goods issues, and customer deliveries with their dates.
5. The engineer switches to the requirement traceability view and selects a module.
6. The system returns each requirement identifier with its use case, Part I source, and verification method.
7. The system states as-of time, sources Inventory and Quality, and the traversal depth reached.
**Alternate flows.**
- 1a. The as-of date precedes the retained history start: the request is rejected with `REPORTING_DATA_UNAVAILABLE`.
- 2a. The lot does not exist in the tenant: the request returns HTTP 404 with `PLATFORM_RESOURCE_NOT_FOUND` and no lot data.
- 3a. A backward path exceeds 20 levels: traversal stops at 20 and the response sets `truncated: true` with the count of unexpanded lots.
**Postconditions.** The engineer holds a forward and backward trace naming every affected lot and delivery, plus the requirement trail of the owning modules.
**Requirements.** REQ-RPT-001, REQ-RPT-003, REQ-RPT-004

#### 34.4 Functional requirements

#### REQ-RPT-001 — Operational reports read posted source records with stated freshness

**Requirement.** The system shall serve operational report figures from live read queries against posted source-module records, or from event-derived read models that record a `refreshed_at` timestamp, and shall state the data source and freshness (`live` for live reads) in every response envelope. Live operational reads shall exclude draft or unposted documents, compute as-of figures from immutable ledger, subledger, or document records cut off at the requested date, and never substitute a current projection for a historical as-of request.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A report served by live source queries states `freshness: live` and identifies its source module or Accounting.
- A goods receipt in draft or unposted status contributes 0.000000 to procurement spend, supplier performance, and as-of received quantity.
- An inventory, AR, or open-PO as-of request for a past date matches the reconstructed posted ledger, receipt/allocation/credit-note, or goods-receipt/return/invoice documents effective on or before that date, not the current projection.
- A report response without tenant, legal-entity, currency, as-of, source, or freshness metadata fails schema validation.
- A sales fulfillment report for a past period reconstructs delivered quantity from confirmed deliveries and invoiced quantity from posted customer invoices effective on or before the period end, and a quality metrics report counts inspections, nonconformances, and corrective actions by their state at the period end, not their current state.
**Source.** §12.2; DEC-24; DEC-14

#### REQ-RPT-002 — Financial statements are read from Accounting at request time

**Requirement.** The system shall obtain every financial statement figure through the Accounting statement read contract at request time, label the response `source: Accounting`, and map a contract timeout, unavailable answer, or contract failure to HTTP 503 `REPORTING_SOURCE_UNAVAILABLE` with an empty statement payload.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A balance sheet request returns HTTP 200 with `source: Accounting` and the Accounting read timestamp in `as_of`.
- With the Accounting contract answering HTTP 503 or failing, the request answers HTTP 503 with `REPORTING_SOURCE_UNAVAILABLE`, an envelope `rowCount: 0`, and 0 statement lines.
- With the Accounting projection 10 minutes behind, a statement requested 30 s after a journal posting still shows that posting.
- A cash-flow statement classifies bank-control movements by counterpart (AR, AP, tax, inventory, WIP, and GR/IR control accounts and revenue and expense accounts to operating; non-cash assets to investing; non-AP liabilities and equity to financing) and its closing cash equals opening cash plus the net change; an AP aging request lists posted supplier invoices net of posted payments and supplier notes effective on or before the as-of date through the Accounting contract.
**Source.** §12.2; §11.4; DEC-24; UC-RPT-06

#### REQ-RPT-003 — Every report response carries a scope envelope

**Requirement.** The system shall include tenant, included legal entity identifiers, currency, as-of time, data source, and data freshness in the envelope of every report response.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A balance report over 3 legal entities returns `legal_entities` with exactly 3 identifiers, one `currency` per entity, and `source: Inventory`.
- A report generated at 10:00:00Z and requested at 10:03:00Z states `as_of: 10:00:00Z` and `data_freshness: fresh`.
- A response missing `currency` or `as_of` fails schema validation and is not delivered to a client.
**Source.** §12.2; DEC-24; DEC-06

#### REQ-RPT-004 — As-of dates outside retained data are rejected

**Requirement.** The system shall reject a report request whose as-of date precedes the tenant's retained reporting history with `REPORTING_DATA_UNAVAILABLE` and return no figures.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With retained history starting 2021-01-01, a request for 2020-12-31 returns HTTP 422 with `REPORTING_DATA_UNAVAILABLE` and an empty `lines` array.
- A request for 2021-01-01 returns figures and states `retained_from: 2021-01-01`.
- The problem detail names `retained_from` so a client reads the earliest available date.
- An as-of report for `2024-01-15` in an `Asia/Jakarta` legal entity uses the exclusive cutoff `2024-01-15T17:00:00Z` (the start of 2024-01-16 local time), includes ledger rows posted before it, and excludes rows posted at or after it.
**Source.** §12.2; DEC-24; UC-RPT-01

#### REQ-RPT-005 — Group summaries aggregate figures without elimination

**Requirement.** The system shall compute each group summary line as the arithmetic sum of the included legal entities' figures, with no intercompany elimination and no currency translation.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A two-entity group inventory report over 10,000.000000 and 2,500.000000 returns the total 12,500.000000.
- A request carrying `consolidate: true` returns `REPORTING_CONSOLIDATION_UNSUPPORTED` and no group total.
- A group request over entities with base currencies BRL and USD returns `REPORTING_CURRENCY_MIXED` and no total.
**Source.** §12.2; §11.5; DEC-24; DEC-07; OI-002

#### REQ-RPT-006 — Cross-entity reporting requires a covering role assignment

**Requirement.** The system shall authorize every requested legal entity through Platform `IPermissionEvaluator` and require one `reporting.view` assignment covering every requested legal entity for both single-entity and multi-entity or group reports.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A caller assigned `reporting.view` at legal entity A only, requesting A and B, returns HTTP 403 with `REPORTING_SCOPE_FORBIDDEN` and an empty report payload whose envelope has `rowCount: 0` and 0 lines.
- A caller assigned `reporting.view` at legal entity A only, requesting single legal entity B, returns HTTP 403 with `REPORTING_SCOPE_FORBIDDEN` and an empty report payload whose envelope has `rowCount: 0` and 0 lines.
- A caller assigned at organization scope covering A and B receives the report with 2 entries in `legal_entities`.
- A legal entity identifier owned by another tenant returns HTTP 404 with `PLATFORM_RESOURCE_NOT_FOUND`.
**Source.** §4.3; §12.2; DEC-03; DEC-02; IV-ORG-03

#### REQ-RPT-007 — Reporting exposes no mutating route

**Requirement.** The system shall publish reporting as read-only HTTP operations, with no create, update, or delete operation in the reporting API document.

**Priority.** MVP
**Verification.** Inspection
**Acceptance.**
- The published OpenAPI 3.1 document for `/api/v1/reporting` contains 0 `post`, `put`, `patch`, and `delete` operations across 12 paths.
- A POST to `/api/v1/reporting/inventory-balance` returns HTTP 405 with `Allow: GET`.
- The Reporting database role holds 0 INSERT, UPDATE, and DELETE grants on any module schema other than `reporting`.
**Source.** §12.2; DEC-24; DEC-26

#### REQ-RPT-008 — Live-reconstructed figures are reproducible from source records

**Requirement.** The system shall compute every report figure live from posted source records (§34.7) with no reporting projection and no event-log replay, so that a repeated request for the same legal entity and as-of date reproduces identical figures from the same immutable source records. Inbox consumers exist only where a module clause declares one (the Sales goods-issue inbox of §31, the Platform provisioning consumer, and the Platform webhook dispatcher); event replay is not a Reporting mechanism.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Two identical as-of requests return identical rows and totals while no source record is posted between them.
- A historical as-of figure is unchanged by later postings and by later corrections that reference the original record.
- `reporting` owns no projection table of business facts; its only tables are the exempt global catalog `reporting.kpi_definitions` (REQ-SYS-003) and any table a later clause adds by name.
**Source.** §14.3; DEC-30; DEC-14

#### REQ-RPT-009 — Valuation figures reconcile to Accounting control balances

**Requirement.** The system shall compare the report's inventory valuation total with the Accounting inventory control balance obtained through the Accounting reporting contract for the same legal entity and as-of date, label the reconciliation section `source: Accounting`, and record a difference line for each mismatch.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With valuation 1,250,000.0000 and control balance 1,250,000.0000, the reconciliation section reports 0 difference lines.
- With valuation 1,250,000.0000 and control balance 1,249,000.0000, the response carries `REPORTING_RECONCILIATION_MISMATCH` and one difference line of 1,000.0000.
- The comparison uses one legal entity and one as-of date and never a different fiscal period.
- Inventory balances and aging reconstruct quantity and value from `stock_ledger_entries` before the as-of exclusive cutoff, treat scrap stock as zero value, and reconcile against the control balance passed through `IAccountingReporting.GetControlBalances` with the same as-of date.
**Source.** §6.5; §11.3; DEC-09; IV-ACC-05; IV-INV-06

#### REQ-RPT-010 — Every KPI is evaluated from a stored definition

**Requirement.** The system shall evaluate every KPI from a stored definition in `reporting.kpi_definitions` that states its code, formula, source module, grain, refresh interval, version, and `updated_at`, loading the requested or default definition before executing the KPI-bearing report.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- The migration seeds `supplier_on_time_delivery` (`Procurement`, `supplier-month`, 300 s), `production_yield` (`Manufacturing`, `production-order`, 300 s), and `scrap_rate` (`Manufacturing`, `production-order-operation`, 300 s).
- A supplier-performance request returns `kpi.code`, `formula`, `sourceModule`, `grain`, `refreshIntervalSeconds`, `version`, and `updatedAt` with the evaluated rows; production output returns both `production_yield` as `kpi` and `scrap_rate` as `scrapKpi`; production scrap returns `scrap_rate` as `kpi`.
- An unknown KPI code, or a missing requested/default definition row, returns HTTP 422 with `REPORTING_KPI_UNDEFINED` and no report figures.
- The reporting API exposes 0 operations that write `reporting.kpi_definitions`; definitions load through module migration only.
**Source.** §12.1; DEC-24; UC-RPT-03; UC-RPT-05

#### REQ-RPT-011 — Intercompany balances propose eliminations per legal-entity pair

**Requirement.** The system shall compute, for each ordered pair of included legal entities and currency, the gross intercompany invoiced sales and purchases, the open receivable and payable, the receivable/payable elimination as the lesser open balance, the unmatched remainders, and the linked sales and purchase order counts, labelled `consolidation: false` and `eliminations: intercompany_balances`.
**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With seller A invoicing buyer B 1,000.0000 still open on both books, the A→B row reports sales 1,000.0000, purchases 1,000.0000, elimination 1,000.0000, and both unmatched remainders 0.0000.
- With receivable 1,000.0000 and payable 700.0000, the elimination is 700.0000 and the unmatched receivable is 300.0000.
- An order linked through the counterpart fields counts once in `linkedSalesOrderCount` on the seller row and once in `linkedPurchaseOrderCount` when the mirror purchase order links back.
- A pair whose counterpart legal entity is outside the requested scope produces no row.
**Source.** §11.5; DEC-44; OI-002

#### 34.5 Module invariants

- Reporting owns no business fact and exposes no write path: every reporting route is a read, and no module treats a reporting table as authority.
- No figure leaves a report without tenant, included legal entities, currency, as-of time, data source, and data freshness in the same response.
- Operational reports either query posted source records live with `freshness: live` or read a projection whose newest `refreshed_at` is no more than 300 seconds older than the request; a stale projection is never presented as current.
- Group totals are arithmetic sums of entity figures; no elimination, no intercompany netting, and no currency translation is applied, and `consolidation: false` is stated on every group response.
- No cross-entity total is produced unless a single role assignment covers every included legal entity.
- A request outside the caller's reporting scope returns 403 `REPORTING_SCOPE_FORBIDDEN` with an empty report payload (envelope `rowCount: 0`), and an Accounting contract time-out, unavailability, or failure returns 503 `REPORTING_SOURCE_UNAVAILABLE` with the same empty payload.
- Every financial statement, control balance, and AR open-item figure originates from Accounting at request time through an Accounting contract, and Reporting never executes SQL against Accounting tables.
- Every historical as-of report uses the exclusive cutoff at the start of the next day of the requested date in the legal entity time zone and reconstructs from immutable ledger, subledger, or document records; current projections are never returned for a past date.
- Scrap stock contributes quantity and zero valuation in as-of inventory and aging reports, and reserved quantity is reconstructed from reservation lifecycle records rather than current balances.
- Every KPI-bearing report loads its requested or default registered definition before querying its source and rejects unknown or missing definitions with `REPORTING_KPI_UNDEFINED`.
- No read model is a replayed projection: every figure is recomputed live from posted source records, and a repeated identical request reproduces it exactly (REQ-RPT-008).

#### 34.6 Published integration events

Reporting publishes no integration events and owns no projection: every figure is computed live from posted source records at request time (§14.3, REQ-RPT-008). `ReadModelRefreshed` and `ReportGenerated` are withdrawn — no read model is refreshed and no report-generation event is emitted.

#### 34.7 Consumed contracts and events

| Contract | Counterpart | Purpose |
| --- | --- | --- |
| Inventory source records (live read per §12.2) | Inventory | `stock_ledger_entries`, `stock_postings`, `lots`, `serial_numbers`, `lot_genealogy`, `reservations`, `reservation_consumptions`, and `reservation_releases` reconstruct as-of balances, aging, movements, and genealogy; none of these reads mutate Inventory. |
| Procurement source records (live read per §12.2) | Procurement | `purchase_orders`, `purchase_order_lines`, `goods_receipts` (`status = 'posted'`, accepted quantity, posted business date), `goods_receipt_lines`, `purchase_returns`, `purchase_return_lines`, and `purchase_order_invoice_lines` feed spend, supplier performance, and as-of open purchase orders. |
| Manufacturing source records (live read per §12.2) | Manufacturing | `production_orders`, `production_reports`, `production_report_outputs`, `production_report_consumptions`, `scrap_records`, and `production_order_materials` feed output, yield, scrap, and variance reporting, including `production_reports.consumption_value`. |
| Sales source records (live read per §12.2) | Sales | Sales order, reservation, delivery, and return records feed fulfillment and margin reporting; AR open items are not read from Sales tables. |
| Quality source records (live read per §12.2) | Quality | Inspection, nonconformance, disposition, and corrective-action records feed quality metrics. |
| `IAccountingReporting` statement read contract | Accounting | `GetTrialBalance` and `GetFinancialStatement` serve trial balance, income statement, and balance sheet at request time (DEC-24). |
| `IAccountingReporting` control-balance read contract | Accounting | `GetControlBalances` serves inventory, WIP, AR, and AP control balances as of the requested date for reconciliation lines (IV-ACC-05). |
| `IAccountingReporting` AR open-items read contract | Accounting | `GetArOpenItems` with `asOfDate` reconstructs outstanding customer invoices from invoices, posted receipt allocations, and posted credit notes on or before the requested date. |
| Live reconstruction rule | — | No event-log replay source exists; reproducibility comes from recomputing as-of figures from immutable source records (REQ-RPT-008). In-process inbox consumers are declared only by their owning clauses: Platform webhook dispatch and provisioning, and the Sales goods-issue inbox (§31). |

## 35. Non-functional requirements

Non-functional requirements apply to the whole product. Each states a measurable target and the measurement that decides it. The reference load profile used by the `PERF` family is fixed here: one tenant with 10,000 items, 500 warehouses, 1,000,000 stock ledger entries, and 100 concurrent users, on the deployment shape of DEC-01 with the database of ADR-014.

#### 35.1 Performance

#### NFR-PERF-001 — Transactional reads answer within 300 ms at the 95th percentile

**Requirement.** The system shall answer transactional read endpoints within 300 ms at the 95th percentile under the reference load profile.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A 30-minute load run at 100 concurrent users against the reference load profile reports p95 at or below 300 ms and p99 at or below 900 ms for the read endpoint set of §26–§34.
- The same run reports no read above 3 s.
- Results are reported per endpoint, with the endpoint list stored in the release record.
**Source.** §2.2 rule 10; DEC-01

#### NFR-PERF-002 — Transactional writes answer within 800 ms at the 95th percentile

**Requirement.** The system shall answer financial and stock posting endpoints within 800 ms at the 95th percentile under the reference load profile.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- The 30-minute load run reports p95 at or below 800 ms for `goods-receipt.post`, `goods-issue.post`, `production-output.post`, `journal.post`, and `sales-order.confirm`.
- The run reports no write above 5 s.
- Posting latency includes the synchronous Accounting contract of DEC-15 and the outbox write.
**Source.** §11.4; DEC-15

#### NFR-PERF-003 — A 200,000-line trial balance renders within 5 seconds

**Requirement.** The system shall produce a trial balance over 200,000 journal lines within 5 seconds at the 95th percentile.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A trial balance request for one legal entity and one closed period with 200,000 posted lines returns in at most 5 s at p95 over 20 measured runs.
- The response returns aggregate figures only, and the drill-down endpoint returns one page of at most 200 lines within 1 s.
- Total debits equal total credits in the returned document.
**Source.** §12.1; DEC-24

#### NFR-PERF-004 — A backlog of 1,000 receipts drains within 60 seconds

**Requirement.** The system shall post a queued backlog of 1,000 goods receipts within 60 seconds of the queue becoming available.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- With 1,000 receipt postings queued while the dispatcher is stopped, restarting the dispatcher drains all 1,000 within 60 s and the ledger count matches the queued count exactly.
- No posting is applied twice, shown by 1,000 distinct idempotency keys and 1,000 ledger documents.
- Outbox lag measured at the end of the drain is at or below 60 s.
**Source.** §14.3; DEC-30

#### NFR-PERF-005 — The API scales horizontally without data change

**Requirement.** The system shall serve the reference load profile from three API instances behind a load balancer with no session affinity requirement and no data migration.

**Priority.** MVP
**Verification.** Demonstration
**Acceptance.**
- The load run is repeated with three instances and reports p95 read latency within 10 percent of the single-instance result.
- Redirecting a client between instances mid-session keeps it authenticated and returns identical scope-filtered results.
- No instance holds session state in local memory, shown by discarding one instance mid-run with no failed request beyond those in flight.
**Source.** §2.2 rule 10; §18.1; DEC-01

#### NFR-PERF-006 — One tenant cannot exhaust a shared deployment

**Requirement.** The system shall enforce a per-tenant request budget and a per-tenant share of database connections, so that a single tenant's workload cannot consume more than 30 percent of the deployment's capacity.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A tenant issuing 10 times the reference request rate is throttled with 429 and a `Retry-After` header once its budget is exhausted, while a second tenant on the same deployment keeps p95 read latency within 300 ms.
- Connection-pool instrumentation shows the saturated tenant capped at 30 percent of the pool.
- Throttling is recorded per tenant in the metrics endpoint with the number of rejected requests.
**Source.** §2.1; DEC-01

#### 35.2 Security

#### NFR-SECU-001 — Authentication and access control meet OWASP ASVS Level 2

**Requirement.** The system shall satisfy OWASP ASVS Level 2 for authentication, session management, access control, and input validation.

**Priority.** MVP
**Verification.** Inspection
**Acceptance.**
- A completed ASVS 4.0 Level 2 checklist covers every requirement of chapters V2, V3, V4, and V5, with each item marked compliant and linked to a test or a code reference.
- Every access-control item is backed by an automated test that proves the denial case, not only the permit case.
- Open items at release are zero for the level-1 set and documented with an accepted risk record for any level-2 residual.
**Source.** §4.3; §16.1; DEC-02

#### NFR-SECU-002 — Transport is encrypted and secrets stay out of the repository

**Requirement.** The system shall serve every external endpoint over TLS 1.2 or higher, reject plain HTTP, and keep every credential, key, and connection string outside source control.

**Priority.** MVP
**Verification.** Inspection
**Acceptance.**
- A TLS scan of the release endpoint accepts only TLS 1.2 and TLS 1.3 cipher suites and reports no deprecated protocol.
- A plain-HTTP request receives a permanent redirect to HTTPS, and no cookie is issued on the plain leg.
- A repository secret scan over the release tag reports zero findings, and configuration reads secrets from the environment or a secret store only.
**Source.** §4.3; §16.1

#### NFR-SECU-003 — No critical dependency vulnerability ships

**Requirement.** The system shall fail the release when a dependency scan reports a critical vulnerability, or a high vulnerability with a known fix that is older than 30 days.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- The release pipeline runs a dependency scan and exits non-zero on a critical finding, blocking the artifact.
- The release record stores the scan report, its timestamp, and the database version used.
- A high finding with an available fix older than 30 days blocks the release with the advisory identifier in the log.
**Source.** §2.2 rule 9; DEC-30

#### 35.3 Availability and recovery

#### NFR-AVAI-001 — Monthly availability is at least 99.5 percent

**Requirement.** The system shall be available for at least 99.5 percent of each calendar month, excluding announced maintenance windows.

**Priority.** MVP
**Verification.** Analysis
**Acceptance.**
- The availability report for a month computes availability from the readiness probe series, excluding windows announced at least 72 hours in advance and at most 4 hours per month.
- A month with 99.4 percent computed availability fails the release record and opens an incident review.
- The report stores the probe interval, the outage intervals, and the excluded windows.
**Source.** §2.2 rule 10; DEC-30

#### NFR-AVAI-002 — Recovery point is 15 minutes and recovery time is 4 hours

**Requirement.** The system shall limit data loss to 15 minutes and restore service within 4 hours after a database failure.

**Priority.** MVP
**Verification.** Demonstration
**Acceptance.**
- A restore drill from the production-shaped backup recovers to a point no more than 15 minutes before the simulated failure.
- The drill records time to first successful readiness probe at or below 4 hours.
- The drill runs at least quarterly and its record is stored with the release artifacts.
**Source.** §18.1; DEC-30

#### NFR-AVAI-003 — Outbox lag raises an alert at 60 seconds

**Requirement.** The system shall alert when the oldest undispatched outbox message is older than 60 seconds.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Stopping the dispatcher with one pending message raises the alert after 60 seconds with the tenant, the message count, and the oldest message age.
- Restarting the dispatcher clears the alert within one metric interval.
- Each undispatched message is replayable by event ID, and a replay of an already-applied event changes no projection row.
**Source.** §14.3; DEC-30

#### 35.4 Data management

#### NFR-DATA-001 — Stored data is encrypted at rest

**Requirement.** The system shall store database files, backups, and object storage encrypted at rest with a managed key, and encrypt tax registration numbers and bank account numbers at the column level.

**Priority.** MVP
**Verification.** Inspection
**Acceptance.**
- Storage inspection shows encryption enabled for the database volume, the backup bucket, and the attachment bucket.
- A direct read of the tax-registration table shows ciphertext for the number column, and the application decrypts it only through the data-protection service.
- Key rotation is recorded, and a rotated key still decrypts records written under the previous key.
**Source.** §16.1; DEC-25

#### NFR-DATA-002 — Financial and audit records are retained for seven years

**Requirement.** The system shall retain posted financial records, stock ledger records, and audit records for at least 7 years while keeping them readable for the whole retention period.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A query for a 7-year-old posted journal entry returns the entry with its lines, source reference, and posting rule version.
- A purge job never selects a record inside the retention window, shown by a dry run over the full dataset reporting zero selected rows younger than 7 years.
- A legal hold flag on a legal entity blocks purge for every record of that entity.
**Source.** §16.4; DEC-25, DEC-28

#### NFR-DATA-003 — Referential integrity is enforced and verified nightly

**Requirement.** The system shall enforce referential integrity through database constraints inside a module and through validated references across modules, and report zero orphans in a nightly orphan check.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- The nightly check queries every cross-module reference column and reports zero rows whose target is missing.
- A cross-module reference to a non-existent document is rejected at write time with a typed contract error, not stored and repaired later.
- A module migration that introduces a reference without a validation path fails the architecture check of §19.4.
**Source.** §18.1; §19.4

#### 35.5 Usability and accessibility

#### NFR-USAB-001 — Core workflows are completable by keyboard alone

**Requirement.** The system shall allow every step of the six end-to-end workflows of §19.3 to be completed with the keyboard only.

**Priority.** Later
**Verification.** Demonstration
**Acceptance.**
- A scripted keyboard-only run completes each of the six slices with no pointer input and no step that requires hover.
- Focus order follows the visual order on every form used by those slices, and focus is never trapped outside a modal.
- The run is recorded and stored with the release record.
**Source.** §19.3; DEC-31

#### NFR-USAB-002 — Core workflows meet WCAG 2.1 AA

**Requirement.** The system shall meet WCAG 2.1 Level AA for the six end-to-end workflows of §19.3.

**Priority.** Later
**Verification.** Inspection
**Acceptance.**
- An automated accessibility scan of every screen in those workflows reports zero level A and level AA violations.
- Every text and background pairing used in those screens has a contrast ratio of at least 4.5:1, and at least 3:1 for text of 18 points or larger.
- Every input has a programmatic label, and every error message is announced together with its field.
**Source.** §19.3; DEC-31

#### NFR-USAB-003 — Destructive actions are confirmed and validation errors name the field

**Requirement.** The system shall require an explicit confirmation before any action that deletes an attachment, cancels a document, or reverses a posting, and return every validation error with its error code and the offending field.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Cancelling a purchase order requires a confirmation step that names the document number and the downstream effects to be released.
- A validation failure returns `application/problem+json` with the error code and a `fields` member naming each offending field and its rejected value.
- A reversal of a posted journal entry requires a reason and shows the original entry number in the confirmation.
**Source.** §16.5; DEC-26

#### NFR-USAB-004 — Direct-manipulation actions have an equivalent keyboard path

**Requirement.** The system shall expose every action available by drag-and-drop on the Flow board through a keyboard-operable card action, and shall not make any lifecycle transition reachable by pointer alone.

**Priority.** Later
**Verification.** Inspection
**Acceptance.**
- Every card shown as draggable exposes each of its drop actions in a focusable, labelled action menu on the card.
- A keyboard-only run advances one document through each lifecycle lane of the flow board without pointer input.
- A screen reader announces the dragged document, the lanes that accept it, and the result of the transition.
- Suppressing pointer input leaves every Flow board, stock-moves board, compose-order, production-run, and quality-gate action reachable.

**Source.** §19.3; DEC-31, DEC-34

#### NFR-USAB-005 — A card can run the rest of its lifecycle in one confirmation

**Requirement.** The system shall offer, on each Flow board card, the lifecycle action that moves the document to its settled state, and shall run the transitions that action implies in their documented order behind a single confirmation that lists them before anything posts.

**Priority.** MVP
**Verification.** Demonstration
**Acceptance.**
- The card offers the chain action only when a transition remains, and names it after the work it does: `Issue & receive` for a purchase order that still needs issuing, `Receive all` once issued, `Fulfil order` for a sales order, `Run order` for a production order.
- The confirmation lists every pending step in order, and the dialog reports each step as Done, Skipped when an earlier run already posted it, Failed, or Waiting.
- The chain stops at the first step the API rejects, keeps the steps that already posted, names the rejection and the page that resolves it, and never passes a quality hold on the user's behalf.
- A purchase order raised by the signed-in user offers no chain action while it awaits approval; another member of the tenant can approve and issue it.

**Source.** §19.3; DEC-40

#### 35.6 Operations

#### NFR-OPER-001 — Logs are structured and carry correlation and tenant identifiers

**Requirement.** The system shall emit structured JSON logs that carry a correlation ID and a tenant ID for every request and every outbox dispatch, excluding passwords, tokens, and full personal-data payloads.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A request's log lines share one correlation ID that is also returned in the response header.
- A scan of a day of production-shaped logs finds zero occurrences of a password value, a bearer token, or a full address record.
- Logs are retained for 30 days and searchable by correlation ID and by tenant ID.
**Source.** §14.3; DEC-30

#### NFR-OPER-002 — Health and readiness endpoints exist and reflect dependencies

**Requirement.** The system shall expose a liveness endpoint that answers without touching dependencies and a readiness endpoint that reports not-ready while a required dependency is unavailable.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- Stopping the database makes readiness answer 503 within 10 seconds while liveness keeps answering 200.
- Readiness reports each dependency with its status, and the response names the failing dependency.
- The load balancer removes an instance from rotation within one probe interval after readiness turns 503.
**Source.** §18.1; DEC-30

#### NFR-OPER-003 — Migrations are forward-only and deployment needs no downtime

**Requirement.** The system shall apply module migrations forward only, record the applied version per module, and deploy a new API version without rejecting in-flight requests.

**Priority.** MVP
**Verification.** Demonstration
**Acceptance.**
- A deployed migration records module name, version, checksum, and applied timestamp, and a modified applied migration is rejected at startup.
- A rolling deployment under the reference read load completes with zero 5xx responses and no dropped request.
- Every release names the rollback point as the last applied version per module, and the documented procedure restores it in a rehearsal.
**Source.** §18.1; DEC-01

#### NFR-OPER-004 — A seeded demo workspace exists in Development only

**Requirement.** The system shall seed one demonstration tenant at startup when the API runs in the Development environment and the seeding is enabled, and shall never create demonstration data in any other environment.

**Priority.** Should
**Verification.** Demonstration
**Acceptance.**
- A fresh database seeded at startup reaches a state where the Flow boards carry a document in each lifecycle stage, and the same seed run twice leaves the row counts unchanged.
- Signing in with the demonstration operator reaches a tenant whose legal entities post in their own base currency, one of them outside the tenant's reporting style.
- The sign-in form carries no demonstration credential, hint, or prefilled field. A Development-only console sits on the bottom edge of every page, sign-in included: collapsed by default, opened by its dock or `Ctrl+Shift+D`, and organised in accounts, workspace, and health tabs. It signs in a seeded account, names the tenant and legal entities with copyable identifiers, and reports the live and ready probes of the API. It renders nothing in any build that does not run in Development.
- Removing the seeding switch, or running outside Development, leaves the database without a demonstration tenant, and a seeding failure logs and leaves the API serving.
**Source.** §18.1; DEC-41

#### 35.7 Compatibility and localization

#### NFR-COMP-001 — User-visible text is externalized and the product ships en-US

**Requirement.** The system shall source every user-visible string from an externalized resource file, ship en-US as the only locale in the MVP, and admit a right-to-left locale in a later release without code change to business modules.

**Priority.** MVP
**Verification.** Inspection
**Acceptance.**
- The localization infrastructure is in place (en-US forced at runtime, `AppStrings` resx, strict missing-key failure at runtime); the sign-in page, not-found page, problem alert, and application chrome are migrated, and the remaining module-panel literals are under a CI ratchet whose count may only decrease from the recorded baseline until the scan finds none outside the resource files.
- Every message key exists in the en-US resource file, and a missing key fails at runtime with the key named.
- Dates, numbers, and currency amounts are formatted through the locale formatter, shown by a screen rendering 1,234.50 in the en-US format.
**Source.** §12.2; DEC-27

#### NFR-COMP-002 — One base currency per legal entity and ISO 4217 handling

**Requirement.** The system shall operate each legal entity in exactly one base currency, store the ISO 4217 code with every monetary amount, and convert a posting in another currency at the effective exchange rate or reject it when no rate applies.

**Priority.** MVP
**Verification.** Test
**Acceptance.**
- A posting in a currency other than the entity base currency converts at the tenant rate effective on the posting date and records the transaction currency and rate on the entry; without a rate it returns `ACCOUNTING_CURRENCY_UNSUPPORTED` and writes no entry.
- A currency code outside the tenant catalog is rejected with `MASTERDATA_CURRENCY_UNKNOWN`.
- Amounts are formatted with the currency's minor units, shown by zero decimals for JPY and two for USD in the same report.
**Source.** §11.2; DEC-06, DEC-07

#### NFR-COMP-003 — The tax model admits a second jurisdiction without schema change

**Requirement.** The system shall keep tax codes, rates, accounts, and jurisdiction identifiers as data per legal entity, so that a second jurisdiction is added by configuration and not by schema change.

**Priority.** MVP
**Verification.** Analysis
**Acceptance.**
- The written analysis shows every tax field as a row attribute with no jurisdiction-specific column in the accounting schema.
- A second jurisdiction is added in a test fixture by inserting tax codes and posting rules only, and the resulting postings balance.
- The analysis names the extension points and the requirements that assume a single jurisdiction (DEC-22, OI-001).
**Source.** §11.1; DEC-22, OI-001

## 36. Verification and release acceptance

#### 36.1 Evidence for each verification method

| Method | Evidence that closes the requirement | Produced by | Kept with |
|---|---|---|---|
| `Test` | A recorded manual end-to-end run tagged with the requirement identifier, against the running API and database (the repository ships no test project; `AGENTS.md`) | The engineer running the scenario | The release record of the release candidate |
| `Demonstration` | A recorded run of the scripted steps against the release candidate | The engineer who wrote the script | The release record, with the script and its expected observations |
| `Analysis` | A written analysis stating inputs, model, and result | The module owner | The release record |
| `Inspection` | A signed review record naming artifact, checklist, and reviewer | Two reviewers, one outside the module | The release record |

A requirement is verified when its evidence exists for the exact release candidate being shipped, not for an earlier build. Evidence older than the candidate is re-run or re-signed.

#### 36.2 Manual end-to-end evidence is tagged with the requirement it proves

The repository ships no test project (`AGENTS.md`): verification is manual end-to-end against the running API and database. Every requirement whose verification method is `Test` has at least one recorded manual scenario that carries its identifier in the release record, and that scenario exercises the behaviour of at least one acceptance bullet of that requirement.

The release record lists each requirement identifier and its scenario evidence. The release gate fails when a `Test` requirement has zero recorded scenarios. The record is the evidence used by the §38 matrix.

#### 36.3 Coverage of the test areas of §19

| Test area | Covers | Pass condition |
|---|---|---|
| Unit, §19.1 | One manual scenario per module rule against the requirement blocks of §25–§34, and the module invariants of each `NN.5`, exercised through the public API | Every module requirement with method `Test` has a recorded tagged scenario |
| Integration, §19.2 | The contracts and events declared in each clause's `NN.6` and `NN.7`, exercised across a real database | Every declared contract has at least one recorded scenario that proves the caller's failure path as well as the success path |
| End to end, §19.3 | The six vertical slices, each crossing the modules named below, run manually through the public API and the delivered client | All six pass on the release candidate and are recorded in the release record |
| Architecture, §19.4 | The dependency constraints of §13.3 and the schema rules of §18.1, checked by inspection of project references and schema | Zero violations recorded in the release record |

The six slices and the clauses they exercise:

| Slice | Clauses exercised |
|---|---|
| Procure to pay | §27, §28, §29, §32, §33 |
| Plan to produce | §27, §28, §30, §32, §33 |
| Order to cash | §27, §28, §31, §32, §33 |
| Financial statements traced to source | §33, §34 |
| Two legal entities, one inaccessible | §26, §34 |
| Lot genealogy backward and forward | §28, §32, §34 |

#### 36.4 MVP release gate

The first commercial release ships only when every condition below holds on the release candidate.

1. Every requirement of §25–§34 with priority `MVP` is implemented and its evidence of §36.1 exists.
2. Every requirement whose method is `Test` has a recorded tagged manual scenario, and the release record has no gap.
3. The six end-to-end slices of §19.3 pass through the public API and through the delivered client (DEC-31).
4. Part II contains no unresolved placeholder and no requirement without a matrix row in §38.
5. Every decision of §24.2 is reflected in the product, each with a recorded scenario, an inspection record, or a configuration entry named in the release record.
6. The document checks of §36.5 report zero findings.
7. The non-functional gates of §35.1 through §35.7 are met, including the dependency scan of `NFR-SECU-003` and the restore drill of `NFR-AVAI-002`.

#### 36.5 Automated document checks

The document itself is checked in the build, so that a requirement cannot be added without its fields, its uniqueness, and its traceability.

| Check | Rule | Finding |
|---|---|---|
| Definition uniqueness | Each requirement, use-case, non-functional, invariant, decision, and open-issue identifier is defined once | A second definition of an identifier |
| Block completeness | Every requirement block carries the priority field, the verification field, the acceptance field, and at least one acceptance bullet | An identifier with a missing field |
| Count targets | The number of blocks per module matches the clause statement | A count that differs from the summary in §38.13 |
| Wording scan | Requirement text carries no hedging, permissive modal verb, open-ended enumeration, or unresolved placeholder | The offending line |
| Cross-reference resolution | Every `§` citation resolves to a heading that exists | A citation without a heading |
| Matrix coverage | Every requirement, use case, and invariant appears in the §38 matrix, and every functional requirement of §26–§34 is listed by at least one use case of its clause | An uncovered identifier |

A finding blocks the release. The checks run on the document as committed, not on a generated copy.

#### 36.6 Later-priority requirements

A requirement with priority `Later` is outside the gate. It is listed in the release notes with the decision or open issue that defers it, so that the deferral is explicit rather than inferred from absence. Deferring a `MVP` requirement requires editing its priority and its `Source.` field in the same change.

#### 36.7 Recorded end-to-end evidence (2026-12-20)

Manual runs on the built API and web client against the development workspace, per §36.1 `Demonstration` and DEC-31. Each slice records what was observed; a `pass` means the named steps completed through the public surface.

| Slice (§19.3) | Run | Result |
|---|---|---|
| 1. Procure → receive → inspect → release → invoice → pay | Supplier invoice `SI-2026-000017` posted (222,000 IDR outstanding); payment `PAY-2026-000004` created and posted; invoice then read `paid` with outstanding 0.0000. Receipt/inspection legs were exercised earlier in the same workspace (posted receipts, quality-hold releases). | pass |
| 2. Plan → produce → issue → output → inspect → receive → cost | Production report accepted on order `PRO-2026-000007` (operation 10 completed 7→8 of 25, order version 12→13, output lot `581de81d`); prior reports on the same workspace produced closed orders `PRO-2026-000002/000004` with cost facts and output. | pass (report leg live; close leg from existing closed orders) |
| 3. Sell → reserve → deliver → invoice → receive payment | Sales order `SO-2026-000054` confirmed, lot-reserved, delivered via `DLV` request, customer invoice `CI-2026-000021` posted; customer receipt `RCP-2026-000013` posted; invoice read `paid` with outstanding 0.0000. | pass |
| 4. Statements → trace to source | Trial balance for LE1 December: total debit = total credit = 604,504,540.3616 IDR; account 1100 balance −1,565,000.0000 equals the sum of posted December journal lines on 1100 (−1,565,000.0000; a draft entry was correctly excluded). | pass |
| 5. Two entities, inaccessible data inaccessible | Switch LE1 ↔ SG1: `/accounts` now returns only the requested entity's rows (19 LE1 accounts; a leak returning two other entities' accounts was fixed in the same sweep); unauthenticated request answers 401; unknown identifiers answer identical 404 `PLATFORM_RESOURCE_NOT_FOUND`. Scope-containment refusals are covered by the Platform step's recorded run. | pass |
| 6. Lot genealogy backward and forward | Lot `24286867`: backward to parents `ALG-2026-001`, `STL-2026-001` (production orders) and `PRO-2026-000004-OUT` (sales return); forward to child `PRO-2026-000004-OUT`; max depth 1, not truncated. Forward-to-delivery edges belong to REQ-RPT-004's delivery trace and were checked by the intercompany sale delivery in slice 3. | pass |

Gate checklist at this sweep: document checks (§36.5) zero findings (Redocly valid; every EF context reports no pending model changes); all Stage-6 steps recorded with commit hashes in the OI rows they close.

## 37. Open issues register

An open issue is a product or commercial decision that is still owned by a named role. Each carries a proposed default, and every requirement that depends on it is written against that default, so that the deferral never blocks design work. An issue is closed by editing its row with the deciding reference; when the closed decision differs from the proposed default, the requirements that adopted the default change in the same edit.

| ID | Question | Owner role | Proposed default | Blocking status |
|---|---|---|---|---|
| OI-001 | Which jurisdiction, localization, and base currency does the first customer use? | Product owner with finance lead | Single jurisdiction, en-US, one base currency per legal entity (DEC-07, DEC-22, DEC-27) | Blocks Stage 5: tax codes, tax reporting, and statement formats cannot be finalized |
| OI-002 | Is group consolidation with intercompany eliminations required, or is cross-entity aggregation sufficient? | Product owner with group controller | Aggregation only; no eliminations in the MVP (DEC-24) | Closed by Stage-6 step S83 (intercompany linked orders + elimination report, DEC-44, REQ-RPT-011). Aggregation remains the group-summary rule; eliminations are proposed per pair by the intercompany report with `consolidation: false` |
| OI-003 | Is landed cost included in MVP inventory valuation? | Finance lead with procurement lead | Included (DEC-09): a goods receipt line carries a landed cost amount that posting capitalizes into the moving average; the receipt journal credits the full capitalized amount to GR-IR (§6.5) | Closed by S73: landed cost in receipt valuation |
| OI-004 | How deep does capacity planning and scheduling go in the first commercial release? | Product owner with operations lead | Load-versus-available capacity (DEC-19): work-center calendars, planned operation load, and recorded actuals per date; no finite scheduling | Closed by S79: capacity planning with work-center calendars |
| OI-005 | Is single sign-on over OIDC required for the first customer? | Security lead | OIDC available when configured (§25.2): authorization-code flow with a one-time bridge code; password plus optional TOTP remains. Invitation creation emails the accept link when SMTP is configured. | Closed by S77: OIDC sign-in and invitation email |
| OI-006 | How deep does pricing go: price lists, customer-specific prices, discount matrices? | Product owner with sales lead | Price list per customer and item, then item base price (REQ-SLS-002) | No blocker |
| OI-007 | What are the MRP regeneration mode and the default horizon? | Operations lead | Manual run by default, optional scheduled runs (service user with a tenant membership, dated run key), 90-day horizon, weekly buckets, net change per run key (DEC-19) | Closed by S80: scheduled MRP |
| OI-008 | Which finished goods require serial tracking? | Quality lead with operations lead | Per-item policy, serial quantity exactly 1 per movement line (DEC-11) | No blocker |
| OI-009 | Which bank statement formats must import, and is bank integration required? | Finance lead | CSV import with a configurable column mapping (§33) | No blocker |
| OI-010 | What legal retention and legal-hold rules apply beyond the stated period? | Legal with finance lead | Seven years for financial and audit records, hold flag per legal entity (DEC-25) | No blocker |
| OI-011 | Is multi-step or matrix approval needed in the first release? | Product owner with finance lead | Multi-step amount matrix (DEC-17): bands by amount with ordered approver chains, single-step configuration as fallback | Closed by S78: multi-step amount-matrix approvals |
| OI-012 | Is consignment or vendor-managed inventory in scope? | Product owner with supply-chain lead | Consignment in scope (§6.2, DEC-11): receipt lines name ownership and the owning party (default the purchase order supplier); consignment stock is keyed, valued, and reported separately and posts no journal. Vendor-managed replenishment remains out of scope. | Closed by S74: consignment ownership stock key |
| OI-013 | Are inspection requirements opened automatically from inventory events instead of on demand? | Quality lead with operations lead | Opened on demand by an inspector for a held source event (REQ-QLT-004); automatic event consumption is later work | No blocker; both paths share the source-type and source-reference uniqueness rule |

#### 37.1 Effect of a changed default

Three defaults carry structural weight, and reversing them rewrites named requirements rather than adding new ones.

- Reversing OI-003 adds an ownership-of-cost dimension to the valuation record, changes the receipt valuation requirement of §28.4, and changes the control-account reconciliation of §33.4.
- Reversing OI-012 adds an ownership dimension to the stock key of DEC-11, which changes every requirement in §28.4 that names a stock key and the availability formula.
- Closing OI-001 with a jurisdiction other than en-US changes the tax requirements of §33.4, the localization requirement `NFR-COMP-001`, and the tax-model analysis of `NFR-COMP-003`.

An issue stays in this register until its row cites a decision, an architecture record, or a requirement set that settles it. A register row never disappears by deletion; it is closed in place.


## 38. Requirements traceability matrix

Every requirement of §25–§35 appears exactly once below, with the use case that exercises it, the Part I clause it derives from, the business invariant it protects, and the method that verifies it. A cell holds `—` when the column does not apply: system-wide requirements have no use case of their own, and a requirement that protects no invariant of §16 names none.

Every identifier in this matrix is defined in a clause: requirement blocks in §25–§35, use cases in §26–§34, invariants in §16. The matrix is generated from those blocks, so a requirement without a row is a detectable defect rather than a silent omission (§36.5).

#### 38.1 System-wide

| Requirement | Use case | Part I source | Invariant | Verification |
|---|---|---|---|---|
| `REQ-SYS-001` | — | §2.1, §16.1 | — | Test |
| `REQ-SYS-002` | — | §16.1 | — | Test |
| `REQ-SYS-003` | — | §5.3, §18.1 | — | Inspection |
| `REQ-SYS-004` | — | §4.3, §16.1 | — | Test |
| `REQ-SYS-005` | — | §4.1, §4.3 | — | Test |
| `REQ-SYS-006` | — | §4.3, §16.1 | — | Test |
| `REQ-SYS-007` | — | §16.5 | — | Test |
| `REQ-SYS-008` | UC-PLT-01 | §4.1, §21 | — | Test |
| `REQ-SYS-009` | — | §4.1 | — | Test |
| `REQ-SYS-010` | — | §16.5, §21 | — | Test |
| `REQ-SYS-011` | — | §2.2, §16.5 | — | Test |
| `REQ-SYS-012` | — | §11.2 | — | Test |
| `REQ-SYS-013` | — | §11.2 | — | Test |
| `REQ-SYS-014` | — | §2.2, §16.4 | — | Test |
| `REQ-SYS-015` | — | §16.5, §19.3 | IV-WF-01 | Demonstration |
| `REQ-SYS-016` | — | §6.4, §16.2 | IV-INV-01, IV-INV-02 | Demonstration |
| `REQ-SYS-017` | — | §9.1, §16.5 | — | Demonstration |
| `REQ-SYS-018` | — | §4.2, §4.3 | IV-ORG-01, IV-ORG-03 | Demonstration |
| `REQ-SYS-019` | — | §8.4, §8.5 | IV-MFG-03, IV-MFG-05 | Demonstration |
| `REQ-SYS-020` | — | §10.1, §10.2 | IV-MFG-03 | Demonstration |

#### 38.2 Platform & Administration

| Requirement | Use case | Part I source | Invariant | Verification |
|---|---|---|---|---|
| `REQ-PLT-001` | UC-PLT-01, UC-PLT-02 | §4.2 | IV-ORG-02 | Test |
| `REQ-PLT-002` | UC-PLT-01, UC-PLT-02 | §6.2 | — | Test |
| `REQ-PLT-003` | UC-PLT-02 | §4.2 | IV-ORG-02 | Test |
| `REQ-PLT-004` | UC-PLT-04 | §4.3 | IV-ORG-03 | Test |
| `REQ-PLT-005` | UC-PLT-04 | §4.3 | IV-ORG-03 | Test |
| `REQ-PLT-006` | UC-PLT-05 | §4.3, §14.1 | IV-ORG-03 | Test |
| `REQ-PLT-007` | UC-PLT-08 | §4.3 | — | Test |
| `REQ-PLT-008` | UC-PLT-05 | §4.3 | — | Test |
| `REQ-PLT-009` | UC-PLT-08, UC-PLT-09 | §4.3 | — | Test |
| `REQ-PLT-010` | UC-PLT-09 | §5.3 | — | Test |
| `REQ-PLT-011` | UC-PLT-02 | §4.1, §4.2 | — | Test |
| `REQ-PLT-012` | UC-PLT-03, UC-PLT-04 | §2.1 | IV-ORG-04 | Test |
| `REQ-PLT-013` | UC-PLT-03 | §4.3 | — | Test |
| `REQ-PLT-014` | UC-PLT-01 | §17 | — | Test |
| `REQ-PLT-015` | UC-PLT-06 | §7.3 | — | Test |
| `REQ-PLT-016` | UC-PLT-07 | §19.2 | IV-WF-02, IV-WF-03 | Test |
| `REQ-PLT-017` | UC-PLT-05 | §4.3 | IV-ORG-04 | Test |
| `REQ-PLT-018` | UC-PLT-10 | §26.8 | — | Test |
| `REQ-PLT-019` | UC-PLT-10 | §26.8 | — | Test |

#### 38.3 Master Data

| Requirement | Use case | Part I source | Invariant | Verification |
|---|---|---|---|---|
| `REQ-MDM-001` | UC-MDM-01, UC-MDM-05, UC-MDM-06, UC-MDM-09 | §5.3 | IV-ORG-01 | Test |
| `REQ-MDM-002` | UC-MDM-01 | §5.3, §17 | — | Test |
| `REQ-MDM-003` | UC-MDM-04 | §6.2 | IV-INV-05 | Test |
| `REQ-MDM-004` | UC-MDM-02 | §5.3 | — | Test |
| `REQ-MDM-005` | UC-MDM-02 | §5.3 | IV-MFG-02 | Test |
| `REQ-MDM-006` | UC-MDM-03 | §5.3 | IV-ORG-02 | Test |
| `REQ-MDM-007` | UC-MDM-01 | §5.3 | — | Test |
| `REQ-MDM-008` | UC-MDM-07, UC-MDM-08 | §5.3, §17 | — | Test |
| `REQ-MDM-009` | UC-MDM-06 | §4.2, §5.3 | — | Test |
| `REQ-MDM-010` | UC-MDM-08, UC-MDM-09 | §9.3 | — | Test |
| `REQ-MDM-011` | UC-MDM-10 | §12.2 | — | Test |
| `REQ-MDM-012` | UC-MDM-01, UC-MDM-02, UC-MDM-04, UC-MDM-06, UC-MDM-07, UC-MDM-08, UC-MDM-10 | §13.2 | — | Test |
| `REQ-MDM-013` | UC-MDM-03, UC-MDM-07 | §5.3, §22 | — | Test |
| `REQ-MDM-014` | UC-MDM-03 | §5.3 | — | Test |
| `REQ-MDM-015` | UC-MDM-11 | §5.3, §22 | — | Test |
| `REQ-MDM-016` | UC-MDM-12 | §5.3, §9.3 | — | Test |
| `REQ-MDM-017` | UC-MDM-05, UC-MDM-06, UC-MDM-09, UC-MDM-10 | §5.3 | — | Test |

#### 38.4 Inventory & Warehouse

| Requirement | Use case | Part I source | Invariant | Verification |
|---|---|---|---|---|
| `REQ-INV-001` | UC-INV-01, UC-INV-04, UC-INV-11 | §6.4, §14.4 | IV-INV-01 | Test |
| `REQ-INV-002` | UC-INV-01, UC-INV-03, UC-INV-04, UC-INV-07 | §6.4 | IV-INV-06 | Test |
| `REQ-INV-003` | UC-INV-02 | §6.4 | IV-INV-02 | Test |
| `REQ-INV-004` | UC-INV-05, UC-INV-06 | §6.4 | IV-INV-03 | Test |
| `REQ-INV-005` | UC-INV-02, UC-INV-05, UC-INV-06 | §6.3 | IV-INV-02 | Test |
| `REQ-INV-006` | UC-INV-08, UC-INV-09 | §6.3 | IV-WF-01 | Test |
| `REQ-INV-007` | UC-INV-04, UC-INV-10 | §6.4 | IV-INV-01, IV-WF-05 | Test |
| `REQ-INV-008` | UC-INV-03 | §6.4 | IV-WF-01 | Test |
| `REQ-INV-009` | UC-INV-03 | §6.4 | — | Demonstration |
| `REQ-INV-010` | UC-INV-01, UC-INV-02, UC-INV-07, UC-INV-08 | §6.2, §6.4 | IV-INV-05 | Test |
| `REQ-INV-011` | UC-INV-07, UC-INV-08, UC-INV-11 | §10.2, §15.5 | — | Test |
| `REQ-INV-012` | UC-INV-01, UC-INV-07 | §6.5 | — | Test |
| `REQ-INV-013` | UC-INV-02 | §6.5 | IV-ACC-05 | Test |
| `REQ-INV-014` | UC-INV-10 | §6.4 | IV-INV-06 | Test |
| `REQ-INV-015` | UC-INV-05, UC-INV-06 | §6.3 | — | Test |
| `REQ-INV-016` | UC-INV-05 | §6.4 | IV-INV-04 | Test |
| `REQ-INV-017` | UC-INV-01, UC-INV-02 | §14.4 | — | Test |
| `REQ-INV-018` | UC-INV-01, UC-INV-07, UC-INV-08 | §10.2 | IV-MFG-03 | Test |
| `REQ-INV-019` | UC-INV-09 | §10.2 | — | Test |
| `REQ-INV-020` | UC-INV-10 | §6.4 | IV-INV-06 | Test |
| `REQ-INV-021` | UC-INV-04, UC-INV-10 | §6.4 | IV-WF-03 | Test |
| `REQ-INV-022` | UC-INV-01, UC-INV-02, UC-INV-03, UC-INV-04, UC-INV-05, UC-INV-06, UC-INV-07, UC-INV-08, UC-INV-09, UC-INV-10 | §14.3 | — | Test |
| `REQ-INV-023` | UC-INV-01, UC-INV-03 | §4.2, §6.2 | IV-ORG-02 | Test |
| `REQ-INV-024` | UC-INV-02, UC-INV-05 | §6.3 | — | Demonstration |
| `REQ-INV-025` | UC-INV-05 | §6.3, §6.4 | IV-INV-03 | Test |

#### 38.5 Procurement

| Requirement | Use case | Part I source | Invariant | Verification |
|---|---|---|---|---|
| `REQ-PRC-001` | UC-PRC-04, UC-PRC-05 | §7.3 | IV-WF-01 | Test |
| `REQ-PRC-002` | UC-PRC-05 | §7.3 | IV-WF-02 | Test |
| `REQ-PRC-003` | UC-PRC-04, UC-PRC-05 | §7.3 | — | Test |
| `REQ-PRC-004` | UC-PRC-06 | §7.2, §11.4 | IV-INV-01 | Test |
| `REQ-PRC-005` | UC-PRC-06 | §7.3 | — | Test |
| `REQ-PRC-006` | UC-PRC-09 | §7.3 | IV-WF-04 | Test |
| `REQ-PRC-007` | UC-PRC-09 | §7.3 | IV-WF-01 | Test |
| `REQ-PRC-008` | UC-PRC-08 | §7.2 | IV-INV-01 | Test |
| `REQ-PRC-009` | UC-PRC-07 | §7.4 | IV-ACC-04 | Test |
| `REQ-PRC-010` | UC-PRC-07 | §7.4 | — | Test |
| `REQ-PRC-011` | UC-PRC-07 | §7.4 | IV-WF-02 | Test |
| `REQ-PRC-012` | UC-PRC-03 | §7.1, §7.2 | IV-ORG-01 | Test |
| `REQ-PRC-013` | UC-PRC-03 | §7.2 | — | Demonstration |
| `REQ-PRC-014` | UC-PRC-01, UC-PRC-04 | §5.3 | — | Test |
| `REQ-PRC-015` | UC-PRC-01, UC-PRC-02 | §7.2 | IV-WF-01 | Test |
| `REQ-PRC-016` | UC-PRC-02, UC-PRC-04 | §7.3 | IV-WF-03 | Test |
| `REQ-PRC-017` | UC-PRC-06 | §7.3 | — | Test |
| `REQ-PRC-018` | UC-PRC-07 | §7.4, §11.4 | IV-ACC-04 | Test |

#### 38.6 Manufacturing

| Requirement | Use case | Part I source | Invariant | Verification |
|---|---|---|---|---|
| `REQ-MFD-001` | UC-MFD-06 | §8.3, §8.5 | IV-MFG-01 | Test |
| `REQ-MFD-002` | UC-MFD-01, UC-MFD-02, UC-MFD-03, UC-MFD-05, UC-MFD-06 | §8.2, §8.3 | IV-MFG-01 | Test |
| `REQ-MFD-003` | UC-MFD-06 | §8.5, §16.1 | IV-ORG-03 | Test |
| `REQ-MFD-004` | UC-MFD-01 | §8.2, §8.4 | IV-MFG-04 | Test |
| `REQ-MFD-005` | UC-MFD-09 | §8.6, §10.2 | IV-MFG-03 | Test |
| `REQ-MFD-006` | UC-MFD-08 | §8.3, §8.4 | IV-MFG-02 | Test |
| `REQ-MFD-007` | UC-MFD-09, UC-MFD-10 | §8.4 | IV-MFG-04 | Test |
| `REQ-MFD-008` | UC-MFD-07, UC-MFD-09 | §8.4 | IV-MFG-02 | Test |
| `REQ-MFD-009` | UC-MFD-07 | §8.6, §13.2 | IV-INV-01 | Inspection |
| `REQ-MFD-010` | UC-MFD-02, UC-MFD-06 | §8.3, §8.4 | IV-MFG-01 | Test |
| `REQ-MFD-011` | UC-MFD-04 | §8.1, §15.2 | — | Test |
| `REQ-MFD-012` | UC-MFD-04 | §8.1 | — | Test |
| `REQ-MFD-013` | UC-MFD-04 | §8.1, §13.2 | — | Test |
| `REQ-MFD-014` | UC-MFD-04 | §8.1 | — | Test |
| `REQ-MFD-015` | UC-MFD-05, UC-MFD-09, UC-MFD-10 | §8.4 | IV-MFG-02, IV-MFG-04 | Test |
| `REQ-MFD-016` | UC-MFD-10 | §8.5 | IV-MFG-05 | Test |
| `REQ-MFD-017` | UC-MFD-11 | §8.7, §11.4 | IV-ACC-06 | Test |
| `REQ-MFD-018` | UC-MFD-11 | §8.7 | — | Test |
| `REQ-MFD-019` | UC-MFD-12 | §8.4, §15.5 | IV-MFG-02 | Test |
| `REQ-MFD-020` | UC-MFD-13, UC-MFD-14 | §8.5 | IV-WF-04 | Test |
| `REQ-MFD-021` | UC-MFD-03, UC-MFD-08 | §8.7 | — | Test |
| `REQ-MFD-022` | UC-MFD-06, UC-MFD-08, UC-MFD-09, UC-MFD-13, UC-MFD-14 | §14 | — | Test |
| `REQ-MFD-023` | UC-MFD-14 | §8.5 | IV-WF-04 | Test |

#### 38.7 Sales

| Requirement | Use case | Part I source | Invariant | Verification |
|---|---|---|---|---|
| `REQ-SLS-001` | UC-SLS-02, UC-SLS-04, UC-SLS-05, UC-SLS-08 | §9.2 | IV-WF-01 | Test |
| `REQ-SLS-002` | UC-SLS-01 | §9.2 | — | Test |
| `REQ-SLS-003` | UC-SLS-01 | §9.2 | — | Test |
| `REQ-SLS-004` | UC-SLS-02, UC-SLS-03 | §9.3 | IV-ACC-04 | Test |
| `REQ-SLS-005` | UC-SLS-03 | §9.3, §11.4 | — | Test |
| `REQ-SLS-006` | UC-SLS-04 | §6.4 | IV-INV-03 | Test |
| `REQ-SLS-007` | UC-SLS-05 | §6.4, §9.2 | IV-INV-01 | Test |
| `REQ-SLS-008` | UC-SLS-05, UC-SLS-06 | §9.2 | — | Test |
| `REQ-SLS-009` | UC-SLS-06 | §9.2, §11.4 | IV-ACC-07 | Test |
| `REQ-SLS-010` | UC-SLS-08 | §9.2 | IV-WF-04 | Test |
| `REQ-SLS-011` | UC-SLS-07 | §6.4, §9.4 | IV-INV-01 | Test |
| `REQ-SLS-012` | UC-SLS-07 | §10.2 | IV-INV-02 | Test |
| `REQ-SLS-013` | UC-SLS-02 | §4.2, §5.3 | IV-ORG-02 | Test |
| `REQ-SLS-014` | UC-SLS-01, UC-SLS-02 | §9.2 | — | Test |
| `REQ-SLS-015` | UC-SLS-01, UC-SLS-02 | §9.2 | — | Test |
| `REQ-SLS-016` | UC-SLS-02, UC-SLS-05, UC-SLS-07, UC-SLS-08 | §13.2 | — | Test |

#### 38.8 Quality Management

| Requirement | Use case | Part I source | Invariant | Verification |
|---|---|---|---|---|
| `REQ-QLT-001` | UC-QLT-01 | §10.2 | — | Test |
| `REQ-QLT-002` | UC-QLT-02, UC-QLT-04 | §10.2 | — | Test |
| `REQ-QLT-003` | UC-QLT-02, UC-QLT-03 | §10.2 | IV-MFG-03 | Test |
| `REQ-QLT-004` | UC-QLT-02, UC-QLT-03 | §13.2 | — | Test |
| `REQ-QLT-005` | UC-QLT-02 | §19.2 | — | Test |
| `REQ-QLT-006` | UC-QLT-04, UC-QLT-05 | §10.2 | — | Test |
| `REQ-QLT-007` | UC-QLT-04 | §10.2 | — | Test |
| `REQ-QLT-008` | UC-QLT-05 | §10.2 | — | Test |
| `REQ-QLT-009` | UC-QLT-06 | §10.2 | — | Test |
| `REQ-QLT-010` | UC-QLT-06, UC-QLT-09 | §10.2 | IV-WF-01 | Test |
| `REQ-QLT-011` | UC-QLT-07 | §10.2 | — | Test |
| `REQ-QLT-012` | UC-QLT-08 | §10.2, §15.5 | — | Demonstration |

#### 38.9 Accounting

| Requirement | Use case | Part I source | Invariant | Verification |
|---|---|---|---|---|
| `REQ-ACC-001` | UC-ACC-03, UC-ACC-04 | §11.2 | IV-ACC-01 | Test |
| `REQ-ACC-002` | UC-ACC-05 | §16.2 | IV-ACC-02 | Test |
| `REQ-ACC-003` | UC-ACC-03, UC-ACC-04, UC-ACC-05 | §11.2 | IV-ACC-03 | Test |
| `REQ-ACC-004` | UC-ACC-02, UC-ACC-03 | §11.2 | IV-ACC-07 | Test |
| `REQ-ACC-005` | UC-ACC-03 | §11.4 | IV-ACC-06 | Test |
| `REQ-ACC-006` | UC-ACC-03 | §11.4 | IV-ACC-01 | Test |
| `REQ-ACC-007` | UC-ACC-01, UC-ACC-04 | §11.1 | IV-ACC-01 | Test |
| `REQ-ACC-008` | UC-ACC-01, UC-ACC-02 | §11.2 | IV-ACC-05 | Test |
| `REQ-ACC-009` | UC-ACC-06, UC-ACC-07 | §7.4, §11.2 | IV-ACC-04 | Test |
| `REQ-ACC-010` | UC-ACC-06, UC-ACC-07 | §11.2 | IV-ACC-06 | Test |
| `REQ-ACC-011` | UC-ACC-08 | §11.2 | IV-ACC-04 | Test |
| `REQ-ACC-012` | UC-ACC-10 | §11.2 | IV-ACC-04 | Test |
| `REQ-ACC-013` | UC-ACC-09 | §9.2 | IV-ACC-01 | Test |
| `REQ-ACC-014` | UC-ACC-06, UC-ACC-09 | §11.2 | — | Test |
| `REQ-ACC-015` | UC-ACC-03, UC-ACC-09 | §11.2 | IV-ACC-01 | Test |
| `REQ-ACC-016` | UC-ACC-11 | §11.2 | IV-ACC-04 | Test |
| `REQ-ACC-017` | UC-ACC-11 | §11.2 | IV-ACC-04 | Test |
| `REQ-ACC-018` | UC-ACC-12, UC-ACC-13 | §11.2 | IV-ACC-02 | Test |
| `REQ-ACC-019` | UC-ACC-12 | §11.2 | IV-ACC-03 | Test |
| `REQ-ACC-020` | UC-ACC-12 | §11.2 | — | Test |
| `REQ-ACC-021` | UC-ACC-12 | §11.4 | IV-ACC-05 | Test |
| `REQ-ACC-022` | UC-ACC-03, UC-ACC-07, UC-ACC-09 | §11.4 | IV-ACC-07 | Test |
| `REQ-ACC-023` | UC-ACC-12, UC-ACC-13 | §11.2 | IV-ACC-04 | Test |
| `REQ-ACC-024` | UC-ACC-04 | §11.2 | — | Test |
| `REQ-ACC-025` | UC-ACC-06, UC-ACC-09 | §11.2 | IV-ACC-02 | Test |
| `REQ-ACC-026` | UC-ACC-12, UC-ACC-13 | §11.2 | — | Test |
| `REQ-ACC-027` | UC-PRC-08 | §7.2, §11.2 | IV-ACC-01 | Test |

#### 38.10 Reporting & Analytics

| Requirement | Use case | Part I source | Invariant | Verification |
|---|---|---|---|---|
| `REQ-RPT-001` | UC-RPT-01, UC-RPT-02, UC-RPT-03, UC-RPT-04, UC-RPT-05, UC-RPT-08 | §12.2 | — | Analysis |
| `REQ-RPT-002` | UC-RPT-04, UC-RPT-06, UC-RPT-07 | §11.4, §12.2 | — | Test |
| `REQ-RPT-003` | UC-RPT-01, UC-RPT-02, UC-RPT-03, UC-RPT-04, UC-RPT-05, UC-RPT-06, UC-RPT-07, UC-RPT-08 | §12.2 | — | Test |
| `REQ-RPT-004` | UC-RPT-01, UC-RPT-02, UC-RPT-06, UC-RPT-08 | §12.2 | — | Test |
| `REQ-RPT-005` | UC-RPT-07 | §11.5, §12.2 | — | Test |
| `REQ-RPT-006` | UC-RPT-04, UC-RPT-05, UC-RPT-06, UC-RPT-07 | §4.3, §12.2 | IV-ORG-03 | Test |
| `REQ-RPT-007` | UC-RPT-01, UC-RPT-06 | §12.2 | — | Inspection |
| `REQ-RPT-008` | UC-RPT-01, UC-RPT-03 | §14.3 | — | Test |
| `REQ-RPT-009` | UC-RPT-02, UC-RPT-06 | §6.5, §11.3 | IV-ACC-05, IV-INV-06 | Test |
| `REQ-RPT-010` | UC-RPT-03, UC-RPT-04, UC-RPT-05 | §12.1 | — | Inspection |
| `REQ-RPT-011` | UC-RPT-07 | §11.5 | DEC-44 | Test |

#### 38.11 Non-functional requirements

| Requirement | Use case | Part I source | Invariant | Verification |
|---|---|---|---|---|
| `NFR-AVAI-001` | — | §2.2 | — | Analysis |
| `NFR-AVAI-002` | — | §18.1 | — | Demonstration |
| `NFR-AVAI-003` | — | §14.3 | — | Test |
| `NFR-COMP-001` | — | §12.2 | — | Inspection |
| `NFR-COMP-002` | — | §11.2 | — | Test |
| `NFR-COMP-003` | — | §11.1 | — | Analysis |
| `NFR-DATA-001` | — | §16.1 | — | Inspection |
| `NFR-DATA-002` | — | §16.4 | — | Test |
| `NFR-DATA-003` | — | §18.1, §19.4 | — | Test |
| `NFR-OPER-001` | — | §14.3 | — | Test |
| `NFR-OPER-002` | — | §18.1 | — | Test |
| `NFR-OPER-003` | — | §18.1 | — | Demonstration |
| `NFR-PERF-001` | — | §2.2 | — | Test |
| `NFR-PERF-002` | — | §11.4 | — | Test |
| `NFR-PERF-003` | — | §12.1 | — | Test |
| `NFR-PERF-004` | — | §14.3 | — | Test |
| `NFR-PERF-005` | — | §2.2, §18.1 | — | Demonstration |
| `NFR-PERF-006` | — | §2.1 | — | Test |
| `NFR-SECU-001` | — | §4.3, §16.1 | — | Inspection |
| `NFR-SECU-002` | — | §4.3, §16.1 | — | Inspection |
| `NFR-SECU-003` | — | §2.2 | — | Test |
| `NFR-USAB-001` | — | §19.3 | — | Demonstration |
| `NFR-USAB-002` | — | §19.3 | — | Inspection |
| `NFR-USAB-003` | — | §16.5 | — | Test |
| `NFR-USAB-004` | — | §19.3 | — | Inspection |

#### 38.12 Use-case coverage

Every use case below is exercised by the requirements it names, and those requirements are the ones implemented to make the use case work end to end.

| Use case | Name | Requirements |
|---|---|---|
| `UC-ACC-10` | Record a customer receipt and settle invoices | `REQ-ACC-012` |
| `UC-ACC-01` | Configure the chart of accounts | `REQ-ACC-007`, `REQ-ACC-008` |
| `UC-ACC-11` | Reconcile a bank statement | `REQ-ACC-016`, `REQ-ACC-017` |
| `UC-ACC-02` | Configure a posting rule | `REQ-ACC-004`, `REQ-ACC-008` |
| `UC-ACC-12` | Close a fiscal period | `REQ-ACC-018`, `REQ-ACC-019`, `REQ-ACC-020`, `REQ-ACC-021`, `REQ-ACC-023`, `REQ-ACC-026` |
| `UC-ACC-03` | Post an operational event | `REQ-ACC-001`, `REQ-ACC-003`, `REQ-ACC-004`, `REQ-ACC-005`, `REQ-ACC-006`, `REQ-ACC-015`, `REQ-ACC-022` |
| `UC-ACC-13` | Produce a trial balance and financial statements | `REQ-ACC-018`, `REQ-ACC-023`, `REQ-ACC-026` |
| `UC-ACC-04` | Post a manual journal | `REQ-ACC-001`, `REQ-ACC-003`, `REQ-ACC-007`, `REQ-ACC-024` |
| `UC-ACC-05` | Reverse a journal entry | `REQ-ACC-002`, `REQ-ACC-003` |
| `UC-ACC-06` | Record a supplier invoice | `REQ-ACC-009`, `REQ-ACC-010`, `REQ-ACC-014`, `REQ-ACC-025` |
| `UC-ACC-07` | Post a three-way matched supplier invoice | `REQ-ACC-009`, `REQ-ACC-010`, `REQ-ACC-022` |
| `UC-ACC-08` | Run a supplier payment | `REQ-ACC-011` |
| `UC-ACC-09` | Issue a customer invoice | `REQ-ACC-013`, `REQ-ACC-014`, `REQ-ACC-015`, `REQ-ACC-022`, `REQ-ACC-025` |
| `UC-MDM-10` | Maintain a tax registration for a partner | `REQ-MDM-011`, `REQ-MDM-012`, `REQ-MDM-017` |
| `UC-MDM-01` | Create or update an item | `REQ-MDM-001`, `REQ-MDM-002`, `REQ-MDM-007`, `REQ-MDM-012` |
| `UC-MDM-02` | Maintain UOM conversions | `REQ-MDM-004`, `REQ-MDM-005`, `REQ-MDM-012` |
| `UC-MDM-03` | Maintain item company settings per legal entity | `REQ-MDM-006`, `REQ-MDM-013`, `REQ-MDM-014` |
| `UC-MDM-04` | Change an item's tracking policy | `REQ-MDM-003`, `REQ-MDM-012` |
| `UC-MDM-05` | Create or update an item category | `REQ-MDM-001`, `REQ-MDM-017` |
| `UC-MDM-06` | Create a business partner with addresses and contacts | `REQ-MDM-001`, `REQ-MDM-009`, `REQ-MDM-012`, `REQ-MDM-017` |
| `UC-MDM-07` | Maintain a customer profile | `REQ-MDM-008`, `REQ-MDM-012`, `REQ-MDM-013` |
| `UC-MDM-08` | Maintain a supplier profile | `REQ-MDM-008`, `REQ-MDM-010`, `REQ-MDM-012` |
| `UC-MDM-09` | Maintain payment terms | `REQ-MDM-001`, `REQ-MDM-010`, `REQ-MDM-017` |
| `UC-MDM-11` | Maintain price lists, price-list entries, and supplier item prices | `REQ-MDM-013`, `REQ-MDM-015` |
| `UC-MDM-12` | Resolve sales and purchase prices | `REQ-MDM-006`, `REQ-MDM-016` |
| `UC-MFD-10` | Complete a production order | `REQ-MFD-007`, `REQ-MFD-015`, `REQ-MFD-016` |
| `UC-MFD-01` | Manage a formula revision (process) | `REQ-MFD-002`, `REQ-MFD-004` |
| `UC-MFD-11` | Close a production order with variance | `REQ-MFD-017`, `REQ-MFD-018`, `REQ-MFD-022` |
| `UC-MFD-02` | Manage a BOM revision (discrete) | `REQ-MFD-002`, `REQ-MFD-010` |
| `UC-MFD-12` | Create a rework order | `REQ-MFD-019` |
| `UC-MFD-03` | Manage a routing revision | `REQ-MFD-002`, `REQ-MFD-021` |
| `UC-MFD-13` | Cancel a production order | `REQ-MFD-020`, `REQ-MFD-022` |
| `UC-MFD-14` | Hold and resume a production order | `REQ-MFD-020`, `REQ-MFD-022`, `REQ-MFD-023` |
| `UC-MFD-04` | Run material planning (MRP) | `REQ-MFD-011`, `REQ-MFD-012`, `REQ-MFD-013`, `REQ-MFD-014` |
| `UC-MFD-05` | Create a production order | `REQ-MFD-002`, `REQ-MFD-015` |
| `UC-MFD-06` | Release a production order | `REQ-MFD-001`, `REQ-MFD-002`, `REQ-MFD-003`, `REQ-MFD-010`, `REQ-MFD-022` |
| `UC-MFD-07` | Issue material to a production order | `REQ-MFD-008`, `REQ-MFD-009` |
| `UC-MFD-08` | Report operation progress | `REQ-MFD-006`, `REQ-MFD-021`, `REQ-MFD-022` |
| `UC-MFD-09` | Record consumption, output, and scrap | `REQ-MFD-005`, `REQ-MFD-007`, `REQ-MFD-008`, `REQ-MFD-015`, `REQ-MFD-018`, `REQ-MFD-021`, `REQ-MFD-022` |
| `UC-SLS-01` | Create a quotation | `REQ-SLS-002`, `REQ-SLS-003`, `REQ-SLS-014`, `REQ-SLS-015` |
| `UC-SLS-02` | Confirm a sales order | `REQ-SLS-001`, `REQ-SLS-004`, `REQ-SLS-013`, `REQ-SLS-014`, `REQ-SLS-015`, `REQ-SLS-016` |
| `UC-SLS-03` | Run the credit check at confirmation | `REQ-SLS-004`, `REQ-SLS-005` |
| `UC-SLS-04` | Reserve stock and evaluate availability | `REQ-SLS-006`, `REQ-SLS-001` |
| `UC-SLS-05` | Create a delivery request and confirm partial delivery | `REQ-SLS-007`, `REQ-SLS-008`, `REQ-SLS-001`, `REQ-SLS-016` |
| `UC-SLS-06` | Request a customer invoice | `REQ-SLS-008`, `REQ-SLS-009` |
| `UC-SLS-07` | Authorize and receive a sales return | `REQ-SLS-011`, `REQ-SLS-012`, `REQ-SLS-016` |
| `UC-SLS-08` | Cancel a sales order | `REQ-SLS-010`, `REQ-SLS-001`, `REQ-SLS-016` |
| `UC-PLT-01` | Provision a tenant | `REQ-SYS-008`, `REQ-PLT-001`, `REQ-PLT-002`, `REQ-PLT-014` |
| `UC-QLT-01` | Define an inspection plan | `REQ-QLT-001` |
| `UC-PLT-02` | Set up the organizational structure | `REQ-PLT-001`, `REQ-PLT-002`, `REQ-PLT-003`, `REQ-PLT-011` |
| `UC-QLT-02` | Trigger an incoming inspection from a goods receipt | `REQ-QLT-002`, `REQ-QLT-003`, `REQ-QLT-004`, `REQ-QLT-005` |
| `UC-PLT-03` | Invite a user | `REQ-PLT-012`, `REQ-PLT-013` |
| `UC-QLT-03` | Trigger an in-process or final inspection from a production output | `REQ-QLT-003`, `REQ-QLT-004` |
| `UC-PLT-04` | Assign membership and role | `REQ-PLT-004`, `REQ-PLT-005`, `REQ-PLT-012` |
| `UC-QLT-04` | Record inspection results | `REQ-QLT-002`, `REQ-QLT-006`, `REQ-QLT-007` |
| `UC-PLT-05` | Sign in and manage a session | `REQ-PLT-006`, `REQ-PLT-008`, `REQ-PLT-017` |
| `UC-QLT-05` | Record a nonconformance | `REQ-QLT-006`, `REQ-QLT-008` |
| `UC-PLT-06` | Configure a document series | `REQ-PLT-015` |
| `UC-QLT-06` | Decide a disposition | `REQ-QLT-009`, `REQ-QLT-010` |
| `UC-PLT-07` | Configure approval | `REQ-PLT-016` |
| `UC-QLT-07` | Open and close a corrective action | `REQ-QLT-011` |
| `UC-PLT-08` | Review the audit log | `REQ-PLT-007`, `REQ-PLT-009` |
| `UC-QLT-08` | Query inspection history for an item or lot | `REQ-QLT-012` |
| `UC-QLT-09` | Reverse an inspection release | `REQ-QLT-010` |
| `UC-PLT-09` | Change tenant settings | `REQ-PLT-009`, `REQ-PLT-010` |
| `UC-PLT-10` | Manage outbound integrations | `REQ-PLT-018`, `REQ-PLT-019` |
| `UC-INV-10` | Record a cycle count and post its differences | `REQ-INV-007`, `REQ-INV-014`, `REQ-INV-020`, `REQ-INV-021`, `REQ-INV-022` |
| `UC-INV-01` | Post a goods receipt against a purchase order | `REQ-INV-001`, `REQ-INV-002`, `REQ-INV-010`, `REQ-INV-012`, `REQ-INV-017`, `REQ-INV-018`, `REQ-INV-022`, `REQ-INV-023` |
| `UC-INV-11` | Query lot genealogy forward and backward | `REQ-INV-001`, `REQ-INV-011` |
| `UC-INV-02` | Issue materials to a production order | `REQ-INV-003`, `REQ-INV-005`, `REQ-INV-010`, `REQ-INV-013`, `REQ-INV-017`, `REQ-INV-022`, `REQ-INV-024` |
| `UC-INV-03` | Transfer stock between warehouses | `REQ-INV-002`, `REQ-INV-008`, `REQ-INV-009`, `REQ-INV-022`, `REQ-INV-023` |
| `UC-INV-04` | Post a stock adjustment with reason and approval | `REQ-INV-001`, `REQ-INV-002`, `REQ-INV-007`, `REQ-INV-021`, `REQ-INV-022` |
| `UC-INV-05` | Reserve stock for a demand | `REQ-INV-004`, `REQ-INV-005`, `REQ-INV-015`, `REQ-INV-016`, `REQ-INV-022`, `REQ-INV-024`, `REQ-INV-025` |
| `UC-INV-06` | Release a reservation | `REQ-INV-004`, `REQ-INV-005`, `REQ-INV-015`, `REQ-INV-022` |
| `UC-INV-07` | Receive production output from a production order | `REQ-INV-002`, `REQ-INV-010`, `REQ-INV-011`, `REQ-INV-012`, `REQ-INV-018`, `REQ-INV-022` |
| `UC-INV-08` | Receive a sales return into quality hold | `REQ-INV-006`, `REQ-INV-010`, `REQ-INV-011`, `REQ-INV-018`, `REQ-INV-022` |
| `UC-INV-09` | Apply a quality disposition to held stock | `REQ-INV-006`, `REQ-INV-019`, `REQ-INV-022` |
| `UC-RPT-01` | View the inventory balance and movement report | `REQ-RPT-001`, `REQ-RPT-003`, `REQ-RPT-004`, `REQ-RPT-007`, `REQ-RPT-008` |
| `UC-RPT-02` | View stock aging and valuation | `REQ-RPT-001`, `REQ-RPT-003`, `REQ-RPT-004`, `REQ-RPT-009` |
| `UC-RPT-03` | View procurement spend and supplier performance | `REQ-RPT-001`, `REQ-RPT-003`, `REQ-RPT-008`, `REQ-RPT-010` |
| `UC-RPT-04` | View sales fulfillment and outstanding invoices | `REQ-RPT-001`, `REQ-RPT-002`, `REQ-RPT-003`, `REQ-RPT-006`, `REQ-RPT-010` |
| `UC-RPT-05` | View production output, yield, scrap, and variance | `REQ-RPT-001`, `REQ-RPT-003`, `REQ-RPT-006`, `REQ-RPT-010` |
| `UC-RPT-06` | View financial statements delegated to Accounting | `REQ-RPT-002`, `REQ-RPT-003`, `REQ-RPT-004`, `REQ-RPT-006`, `REQ-RPT-007`, `REQ-RPT-009` |
| `UC-RPT-07` | View a group summary across legal entities | `REQ-RPT-002`, `REQ-RPT-003`, `REQ-RPT-005`, `REQ-RPT-006` |
| `UC-RPT-08` | View lot genealogy and requirement traceability | `REQ-RPT-001`, `REQ-RPT-003`, `REQ-RPT-004` |
| `UC-PRC-01` | Create a purchase requisition | `REQ-PRC-014`, `REQ-PRC-015` |
| `UC-PRC-02` | Approve a purchase requisition | `REQ-PRC-015`, `REQ-PRC-016` |
| `UC-PRC-03` | Run an RFQ and compare supplier quotations | `REQ-PRC-012`, `REQ-PRC-013` |
| `UC-PRC-04` | Issue a purchase order to a supplier | `REQ-PRC-001`, `REQ-PRC-003`, `REQ-PRC-014`, `REQ-PRC-016` |
| `UC-PRC-05` | Amend an approved purchase order | `REQ-PRC-001`, `REQ-PRC-002`, `REQ-PRC-003` |
| `UC-PRC-06` | Request a goods receipt against a purchase order | `REQ-PRC-004`, `REQ-PRC-005`, `REQ-PRC-017` |
| `UC-PRC-07` | Handle a three-way match exception on a supplier invoice | `REQ-PRC-009`, `REQ-PRC-010`, `REQ-PRC-011`, `REQ-PRC-018` |
| `UC-PRC-08` | Return goods to a supplier | `REQ-PRC-008`, `REQ-ACC-027` |
| `UC-PRC-09` | Close a purchase order with waived outstanding quantity | `REQ-PRC-006`, `REQ-PRC-007` |

#### 38.13 Coverage summary

| Clause | Identifier family | Requirements | MVP | Later | Unclassified |
|---|---|---|---|---|---|
| System-wide | `REQ-SYS` | 20 | 14 | 6 | 0 |
| Platform & Administration | `REQ-PLT` | 19 | 19 | 0 | 0 |
| Master Data | `REQ-MDM` | 17 | 17 | 0 | 0 |
| Inventory & Warehouse | `REQ-INV` | 24 | 24 | 0 | 0 |
| Procurement | `REQ-PRC` | 18 | 15 | 3 | 0 |
| Manufacturing | `REQ-MFD` | 22 | 22 | 0 | 0 |
| Sales | `REQ-SLS` | 16 | 16 | 0 | 0 |
| Quality Management | `REQ-QLT` | 12 | 12 | 0 | 0 |
| Accounting | `REQ-ACC` | 27 | 27 | 0 | 0 |
| Reporting & Analytics | `REQ-RPT` | 10 | 10 | 0 | 0 |
| Non-functional | `NFR-*` | 25 | 22 | 3 | 0 |
| **Total** | | **207** | **195** | **11** | **0** |

The matrix carries 207 requirement blocks, 90 use cases, and 27 business invariants. Every invariant of §16 is cited by at least one requirement row.
