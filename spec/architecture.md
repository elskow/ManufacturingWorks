# Architecture

## Scope
This file defines the ManufacturingWorks runtime, module ownership, dependency rules, integration patterns, data ownership, and HTTP and UI boundaries. Module specification files define module behavior. The OpenAPI contract is generated from endpoint metadata and is normative for HTTP paths, payloads, and success responses.

## Runtime shape
- The system is a .NET 10 modular monolith in `ManufacturingWorks.slnx`. It uses one PostgreSQL database with one schema per module.
- The database has nine module schemas: `platform`, `masterdata`, `inventory`, `procurement`, `manufacturing`, `sales`, `quality`, `accounting`, and `reporting`.
- The system is shared SaaS. One deployment serves multiple tenants, and every tenant-owned table carries a tenant boundary.
- Each module is one project under `src/Modules/<Name>/ManufacturingWorks.<Name>`. Each module has one `*DbContext`. Business modules use `Data`, `Features`, `Shared`, and `Migrations` folders. Platform uses `Access`, `Control`, `Data`, `Identity`, `Integrations`, `Migrations`, and `Tenancy` folders.
- Every module project references only `ManufacturingWorks.SharedKernel` and `ManufacturingWorks.Contracts`. No module project references another module project.
- `ManufacturingWorks.Contracts` contains cross-module interfaces and records grouped by module namespace. `ManufacturingWorks.SharedKernel` contains shared primitives: `Rejection`, `RejectionCodes`, `RejectionProblem`, outbox types and feeds, request conventions, rounding in `Amounts`, `SnakeCaseNaming`, session claims, and view records.
- `ManufacturingWorks.Api` is the HTTP host. It references all nine modules and registers module services with `Add*Module`. It maps module endpoints with `Map*Module`, JWT bearer authentication, authorization, rate limiting, correlation IDs, problem responses, and module background workers. `BackgroundWorkers:Enabled=false` removes in-process background workers for stateless API replicas while retaining startup validators; the default is `true`. `--migrate-only` applies all module migrations and exits before binding the host, which production pre-deploy Jobs use.
- In Development, `ManufacturingWorks.Api` applies migrations for all nine DbContexts, ensures the bootstrap operator, and can run the demo seeder.
- `ManufacturingWorks.Web` is the Blazor Server UI host. It references no module or contract project. It uses the `mw_auth` cookie, Ant Design components, and `ApiClient` HTTP calls to `Api:BaseUrl` under `/api/v1/` with a 30-second timeout.
- Docker Compose runs the `web`, `api`, and PostgreSQL 17 services as separate containers for development; it is not the production availability topology.
- Production topology target is 99.99999% monthly availability: stateless API and Web replicas behind health-checked load balancing, a singleton worker host for periodic module workers, PostgreSQL HA with synchronous replication and automated failover, encrypted backups with point-in-time recovery (RPO ≤ 5 minutes), and rolling expand/contract migrations. Operational assets live under `deploy/` (`helm/manufacturingworks` chart and backup/DR runbook). A single-node Compose deployment does not claim this target.

### Availability and production readiness
- API `/health/live` is database-independent and returns process liveness; API `/health/ready` and `/health/startup` probe every module database, return 503 until all contexts connect and no pending migrations remain, and must be used by load balancers and orchestrators. Web exposes `/health/live` and `/health/ready` for its own orchestration probes.
- API and Web images declare container health checks; production orchestrators run at least two replicas of each and replace failed instances automatically.
- Hosts drain in-flight requests with a bounded shutdown timeout. Deployments must roll replicas without taking the service offline; schema migrations follow expand/contract so old and new replicas can coexist during rollout.
- Production requires synchronous replicated PostgreSQL, automated failover, encrypted off-site backups, periodic restore drills, structured JSON logs with correlation IDs, and alerting on readiness, error rate, latency, replication lag, and backup freshness.
- Production persists each host's Data Protection key ring at `DataProtection:KeysPath`; API and worker share the API ring, and Web uses a separate ring on shared ReadWriteMany storage. Losing the API ring makes encrypted provider credentials, payment callback verification snapshots, and tax registrations unreadable; losing the Web ring invalidates Web cookies. Periodic module workers have no cross-instance leader election, so the worker runs as a single replica with `Recreate` rollout.

## Module ownership
| Module | Owns | Must not own |
|---|---|---|
| Platform & Administration | Tenant and organization structure, legal entities, facilities, warehouses, storage locations, departments, users, invitations, memberships, roles, permissions, sessions, approval workflow, document series and numbering, attachments, audit trail, webhook subscriptions, and webhook deliveries | Item, partner, stock, production, sales, purchase, or ledger business records |
| Master Data | Items and company item settings, item categories, UOMs and conversions, currencies and exchange rates, business partners, customer and supplier profiles, customer credit settings, payment terms, price lists, and supplier prices | Stock balances, purchase orders, sales orders, production orders, or accounting balances |
| Inventory & Warehouse | Stock ledger entries, stock postings and balances, availability, reservations and consumption, lots, serials, lot genealogy, stock transfers, pick tasks, adjustments, cycle counts, stock status application, valuation records, inventory settings | Purchase order commercial terms, production order instructions, quality disposition decisions, or GL journal entries |
| Procurement | Purchase requisitions, RFQs, supplier quotations, purchase orders and amendments, goods receipts, purchase returns, supplier invoice matching, procurement settings, and supplier delivery facts | Stock ledger, stock balances, AP ledger, supplier payments, or GL journal entries |
| Manufacturing | Production definitions and revisions, work centers, calendars and rates, production orders and lifecycle, production reports, material consumption, output, scrap, material plans, planned orders, and WIP cost facts | Authoritative stock balances, quality disposition decisions, or GL journal entries |
| Sales | Quotations, sales orders, delivery requests, pick tasks, packing, shipment tracking and proof of delivery, delivery confirmation orchestration, sales returns and authorization, customer invoice requests, and pricing decisions | Authoritative stock balances, AR ledger, or GL journal entries |
| Quality Management | Inspection plans and revisions, inspections and results, source event records, nonconformances, disposition decisions, corrective actions, and quality reason codes | Stock ledger or valuation quantities, and stock status mutation |
| Accounting | Chart of accounts, posting rules and versions, journal entries and reversals, fiscal periods and close, AP and AR subledgers, invoices, credit notes, receipts, payments, online payment provider settings and instructions, tax codes and tax reports, bank statements, FX revaluation, fixed assets, reconciliation, and financial statements | Operational purchasing, production, warehousing, or sales source documents |
| Reporting & Analytics | Report endpoints, live report queries, report definitions, and KPI definitions in the `reporting` schema | Authoritative operational or financial transaction records, and any write to another module schema |

## Workflows
### Cross-module request
1. The API host receives an authenticated `/api/v1` request and routes it to the owning module endpoint.
2. The owning module validates its rules and calls synchronous contracts when it needs a decision from another module.
3. The module writes its business records, idempotency record, and outbox rows in one transaction in its own schema.
4. The module commits. Platform webhook dispatch and module inbox workers process outbox rows asynchronously.

### Reporting request
1. A Reporting endpoint checks `reporting.view` and authorizes every requested legal entity through `IPermissionEvaluator`.
2. Reporting obtains financial statements, trial balance, control balances, and AP or AR open items through `IAccountingReporting` at request time.
3. Reporting runs read-only SQL across module tables for live operational reports. This SQL includes Accounting tables such as `accounting.fiscal_periods` and `accounting.customer_invoices`.
4. Reporting returns a live report envelope. Reporting writes no table.

### UI request
1. A browser sends a request to the Web host. The Web host uses the `mw_auth` cookie for its session.
2. `ApiClient` sends the request under `/api/v1/` with the bearer token and required `Idempotency-Key` or `If-Match` header.
3. The API host returns the result or a problem response. The Web host renders the page.

## Rules
### Module boundaries
- A module owns its schema and `*DbContext`. A module must not write another module's tables.
- Reporting is the only cross-module SQL reader. Reporting runs read-only SQL across module tables, including Accounting, and never writes.
- A module project must reference only `ManufacturingWorks.SharedKernel` and `ManufacturingWorks.Contracts`. It must not reference another module project or its `DbContext`.
- Every business record must carry a clear tenant scope. A legal-entity record must also carry its legal-entity scope. Tenant identity must come from the session claim, not a request parameter.
- A module must not bypass another module's contract with direct table access. A stored identifier, snapshot, or copy does not replace the owner record.
- Platform answers who can use the system and which scope they can access. Master Data answers which items, units, partners, prices, and reference values apply.
- Platform must not own item, stock, production, sales, purchase, or ledger business rules.
- Master Data must not own stock balances, purchase orders, sales orders, production orders, or accounting balances.
- Inventory must not own purchase order terms, production instructions, quality disposition decisions, or GL journals.
- Procurement must not own the stock ledger, AP ledger, supplier payments, or GL journals.
- Manufacturing must not own authoritative stock balances, quality disposition policy, or GL journals.
- Sales must not own authoritative stock balances, AR ledger, or GL journals.
- Quality must not write stock quantities or stock status. Quality decides the disposition and calls `IStockStatusApplier`; Inventory validates and applies the change.
- Accounting must not own operational source documents. Accounting owns journal entries, ledgers, online payment provider settings and instructions, and financial statements.
- Process and discrete production definitions must remain distinct. Production orders, reports, and execution must use shared production records.
- Approval, posting, release, receipt, issue, and cancellation transitions must write audit entries through `IAuditTrail`.
- Reporting must not own operational or financial transaction records, and must not become a write path.

### Dependency directions
- Business modules consume Platform contracts for authorization, legal entities, facilities, warehouses, departments, numbering, approvals, attachments, and audit. Platform must not read operational module tables.
- Platform consumes `ITenantAccountingProvisioning` from Accounting in `ProvisioningConsumer`. Platform also consumes `IOpenScopeTransactionReader` implementations from Accounting, Inventory, Procurement, Manufacturing, Quality, and Sales.
- Master Data consumes `IStockAvailabilityReader` and `IItemStockMovementReader` from Inventory, `ITaxCodeDirectory` from Accounting, `IOpenPurchaseOrderLineReader` from Procurement, and `IOpenSalesOrderLineReader` from Sales to validate item, partner, and settings changes.
- Inventory consumes `IAccountingPosting` from Accounting, `IInspectionGate` and `IQualityReferenceReader` from Quality, and Master Data and Platform contracts.
- Procurement consumes `IStockMovementPostings` from Inventory and Accounting contracts `IAccountingPosting`, `IPurchaseReturnCrediting`, and `ISupplierInvoiceReader`.
- Manufacturing consumes Inventory contracts for availability, reservations, postings, settings, tracking, and lots. It consumes `IPurchaseRequisitionSuggester` and `IProcurementSupplyReader` from Procurement, `ISalesDemandReader` from Sales, `IInspectionGate` from Quality, and Accounting posting.
- Sales consumes Inventory contracts for reservations, availability, movements, lots, and settings. It consumes `ICreditExposureReader`, `ICustomerInvoicing`, and `ICustomerReturnCrediting` from Accounting, plus Master Data and Platform contracts.
- Quality consumes Inventory `IStockAvailabilityReader`, `IStockStatusApplier`, and `IQualitySourceEventReader`, plus Master Data and Platform contracts. Quality provides `IInspectionGate` and `IQualityReferenceReader` to Inventory and Manufacturing.
- Accounting consumes Platform, Master Data, Inventory, Manufacturing, Procurement, and Sales reader contracts. Examples are `IWipControlFactsReader`, `IInventoryControlFactsReader`, `IProcurementMatching`, and `ISalesOrderCommitmentReader`.
- Reporting consumes `IAccountingReporting`, `IPermissionEvaluator`, `ILegalEntityDirectory`, and `IExchangeRateReader`. It also reads module schemas with read-only SQL.
- A caller must use the contract owner for cross-module decisions. A synchronous contract call must return a result or throw `Rejection`.
- A module must publish only integration facts that other modules or webhook subscribers need. Internal domain facts must stay internal.

### Reporting rules
- Every report must identify its source, legal entity scope, currency, as-of date, freshness, and `retainedFrom`.
- Reporting scope authorization must resolve the intersection of requested and permitted legal entities before querying; an envelope or result never carries an unpermitted entity. A requested unknown, cross-tenant, or unpermitted legal entity answers `403 REPORTING_SCOPE_FORBIDDEN` with only permitted entities in the empty report payload. Missing authorization claims reject rather than defaulting to all entities.
- Financial statements, control balances, trial balances, and AP or AR open items must use `IAccountingReporting` data. Operational reports run live read queries and label their source.
- A Report request that cannot read Accounting answers `503 REPORTING_SOURCE_UNAVAILABLE` with the report payload. Missing closed periods or retained history answer `503 REPORTING_DATA_UNAVAILABLE`.
- Group financial reports and intercompany conversions are read-only live calculations in group currency (first permitted entity base currency); missing exchange rates answer `422 ACCOUNTING_CURRENCY_UNSUPPORTED`. A `consolidate=true` request answers `REPORTING_CONSOLIDATION_UNSUPPORTED`.
- Intercompany reporting converts both sides to group currency, shows symmetric proposed elimination amounts, and must not post them.
- Reporting must recompute live from posted source records. It must not keep a projection that becomes a write path.
- Reporting must not write any module table, including `accounting` and `inventory`.

### Transaction and outbox rules
- Keep each module aggregate update atomic in its own `DbContext` transaction. Do not span a cross-module workflow in one database transaction.
- Write the business change and outbox row in the same transaction. When the operation carries an idempotency key, include its idempotency record in that transaction.
- `OutboxWriter<TMessage>` creates outbox rows with `Id`, `TenantId`, `Type`, `Payload`, `OccurredAt`, `CorrelationId`, and `DispatchedAt`. `OutboxFeed<TContext,TMessage>` reads pending or cursor rows and marks them dispatched.
- Platform `WebhookDispatcher` sweeps all `IOutboxFeed` registrations every 10 seconds by default (`Platform:WebhookDispatchSeconds`), in batches of 200. It claims fresh events by lease in `platform.outbox_leases` (expired leases reclaimed after `Platform:OutboxLeaseSeconds`, default 60), creates `WebhookDelivery` rows for active subscriptions matching `WebhookCatalog`, and records one `WebhookDispatchMark` per evaluated event with outcome and failure reason.
- `WebhookDeliveryWorker` locks pending deliveries with `FOR UPDATE SKIP LOCKED`, in batches of 20. It retries non-2xx, transport failures, and timeouts with bounded backoff of 1, 5, 15, 60 minutes, 6, 12, and 24 hours up to `Platform:WebhookMaxAttempts` (default 8); permanent payload or URL failures fail on the first attempt. Terminal failure is `failed`.
- Sales `GoodsIssueInboxWorker` polls the Inventory feed, records `SalesInboxMessage` by tenant, module, and event ID, and handles `GoodsIssuePosted`.
- Platform `ProvisioningConsumer` polls unprocessed Platform outbox rows `TenantProvisioningRequested` and `LegalEntityProvisioningRequested`, records `ProcessedEvent` by tenant, consumer, and event ID with `AccountingProvisioningMark`, and calls `ITenantAccountingProvisioning` without re-applying processed events.
- Inbox consumers must handle duplicate delivery. A duplicate event must not repeat stock, invoice, payment, or journal effects.
- No general event-log replay or projection rebuild exists. Reporting recomputes live from immutable source records.
- Pending or failed integrations must be observable through status fields, audit records, and reconciliation workers.
- Inventory posting commits stock and then calls `IAccountingPosting.Post` when an accounting event applies. On failure, it records `AccountingStatus` `failed` and throws `INVENTORY_ACCOUNTING_PENDING`. `AccountingRetryService` retries pending or failed postings every 2 minutes by default (`Inventory:AccountingRetryMinutes`).
- Procurement goods receipt creation holds `IAccountingPeriodLock` from `LockPeriod` through stock posting.
- Accounting `IAccountingPosting.Post` validates the request, active legal entity, open fiscal period, active posting rule, active accounts, and currency rate. It writes the journal entry and returns `PostingResult` synchronously.
- A source module must keep a pending state and a retry path when downstream accounting work fails. The outbox must not replace the synchronous Accounting result.

### Idempotency rules
- A POST that creates a stock or financial effect must require `Idempotency-Key`. A missing key or a key longer than 200 characters answers `PLATFORM_SETTING_VALUE_INVALID`.
- The API contract formats the key as `<module>:<docType>:<docId>:<version>`.
- A repeated key must return the original result or reject conflicting reuse with a module conflict code, such as `INVENTORY_IDEMPOTENCY_KEY_REUSED` or `ACCOUNTING_IDEMPOTENCY_KEY_REUSED`.
- A module must use a stable key for contract requests and outbox events. A duplicate delivery must not create a second journal, stock movement, invoice, or payment.
- `IAccountingPosting.Post` must replay an existing journal for the same key and source, and it must reject conflicting key reuse.

### Schema and migration rules
- Each module owns one PostgreSQL schema and its EF Core migrations. Modules use schemas `platform`, `masterdata`, `inventory`, `procurement`, `manufacturing`, `sales`, `quality`, `accounting`, and `reporting`.
- Each `*DbContext` sets its default schema and applies `SnakeCaseNaming.Apply` to tables, columns, keys, indexes, and constraints.
- Migrations stay in the module `Migrations/` folder with Designer and model snapshot files. A module migration must change only its own schema.
- The database enforces module invariants inside the schema. Unique indexes and constraints cover idempotency keys, document numbers, and versions. The trigger `stock_ledger_entries_immutable_trigger` blocks update and delete on `inventory.stock_ledger_entries`.
- The API host applies pending migrations at startup only in Development through `MigrateDatabasesAsync`.
- A module must not use a foreign key or SQL query to bypass another module's contract. Reporting read-only SQL is the only exception.
- Posted financial and stock ledger records must be corrected by reversal or adjustment, not erased.

### HTTP and UI contract rules
- The OpenAPI contract is generated from endpoint metadata under `/api/v1` and is normative for HTTP paths, payloads, and success responses. Module specifications define behavior and rejection rules.
- Endpoint registrations declare success responses with `.Produces` or `.Produces<T>` and declare shared request conventions with the `SharedKernel` metadata helpers. In Development the API serves `/openapi/v1.json` and Scalar at `/scalar`; the build emits `obj/openapi/openapi.json` for CI artifacts and the API image.
- Each module maps its endpoints through its module registration code under `/api/v1` with `RequireAuthorization`.
- The only anonymous `/api/v1` endpoints are provider payment callbacks and direct BCA SNAP endpoints: hosted-checkout callbacks at `POST /api/v1/integration/payments/{provider}/notification` and the legacy Midtrans alias `POST /api/v1/integration/payments/midtrans/notification`; and BCA's `POST /api/v1/integration/payments/bca/v1.0/access-token/b2b`, `POST /api/v1/integration/payments/bca/v1.0/transfer-va/inquiry`, and `POST /api/v1/integration/payments/bca/v1.0/transfer-va/payment`. They use no session or API-key credential. Hosted-checkout callbacks authenticate with their provider adapter (Midtrans SHA-512 signature, Xendit `x-callback-token`, or DOKU HMAC-SHA256 signature over the raw request body and callback path) plus the instruction reference, amount, and currency before posting the customer receipt. BCA SNAP calls authenticate against BCA settings resolved by non-secret lookup keys: access-token requests resolve an active setting by client ID and verify the RSA-SHA256 signature; inquiry and payment calls resolve settings by company code (including inactive settings for outstanding instructions), require the bearer token's client ID to match, verify the encrypted 900-second token, enforce timestamp skew, and verify the HMAC-SHA512 service signature over the minified body and request path plus partner/channel headers. Unauthenticated `/health/live` and `/health/ready` orchestration probes are outside `/api/v1`.
- Errors must use `application/problem+json` with `code` and optional `fields`. `RejectionProblem.StatusFor` maps codes to HTTP status. Direct BCA SNAP endpoints are the sole exception: they return SNAP JSON envelopes with `responseCode` and `responseMessage` so BCA can process protocol failures.
- A missing, expired, or revoked session answers 401. A denied permission answers 403. A record of another tenant answers 404.
- Versioned aggregates expose `version` and require `If-Match` on mutation. A mismatch answers 409 with the current version. Collections use cursor pagination with `limit` at most 200.
- The Web host must use the API through `ApiClient`. It must not reference module projects or read module databases.
- Web requests must use the `mw_auth` cookie. The Web host forwards the bearer token and required headers to the API.
- Printable document endpoints return self-contained `text/html; charset=utf-8` with inline print CSS, no external styles, scripts, images, or other resources, HTML-escaped data, and an `ETag` from the source aggregate. Each endpoint reads through its owning module's context and contracts; no module queries another module's tables to render a document. Missing, foreign-tenant, or out-of-scope legal-entity document targets answer 404; a session lacking the read permission answers 403. The Web host fetches documents through `ApiClient` with authentication and displays API problem responses when printing fails.
 
## Contracts
| Contract or event | Direction | Counterpart | Meaning |
|---|---|---|---|
| `IAccountingPosting`, `IAccountingPeriodLock` | Outbound | Inventory, Procurement, Manufacturing | Synchronous journal posting and fiscal period lock |
| `ICustomerInvoicing`, `ICustomerReturnCrediting`, `IPurchaseReturnCrediting` | Outbound | Sales, Procurement | Invoice and credit requests with idempotency keys |
| `ICreditExposureReader`, `ISupplierInvoiceReader`, `ITaxCodeDirectory` | Outbound | Sales, Procurement, MasterData | Credit exposure, supplier invoice data, and tax lookup |
| `IAccountingReporting`, `ITenantAccountingProvisioning` | Outbound | Reporting, Platform | Financial statements and control data; tenant accounting provisioning |
| `IStockAvailabilityReader` | Outbound | Manufacturing, MasterData, Quality, Sales | Stock availability reads |
| `IStockReservations`, `IStockMovementPostings` | Outbound | Manufacturing, Procurement, Sales | Reserve, release, consume stock, and post movements |
| `IStockStatusApplier`, `IQualitySourceEventReader` | Outbound | Quality | Stock disposition application and inspection source events |
| `IItemStockMovementReader`, `ITrackingDirectory`, `ILotContextReader`, `ILotGenealogyReader`, `IInventorySettingsReader`, `IInventoryControlFactsReader` | Outbound | MasterData, Manufacturing, Procurement, Sales, Accounting | Stock movement checks, tracking, lot context, genealogy, settings, and control facts |
| `IReserveDemandSource` | Inbound | Manufacturing, Sales | Reservation demand search implemented by demand owners |
| `IItemCatalog`, `IUomConverter`, `IBusinessPartnerDirectory`, `ICustomerCreditSettings`, `IPaymentTermsDirectory`, `IPriceResolver`, `IExchangeRateReader` | Outbound | Inventory, Manufacturing, Sales, Quality, Procurement, Accounting, Reporting | Item, UOM, partner, credit, payment term, price, and exchange-rate reads |
| `IPermissionEvaluator`, `IScopeAuthorizer` | Outbound | Platform, Reporting, business modules | Permission and scope authorization |
| `ILegalEntityDirectory`, `IFacilityDirectory`, `IWarehouseDirectory`, `IDepartmentDirectory`, `IUserDirectory`, `IMembershipDirectory` | Outbound | Platform, business modules, Reporting | Organization, facility, warehouse, department, and user directories |
| `IDocumentNumbering`, `IApprovalWorkflow`, `IAttachmentDirectory`, `IAttachmentEntityValidator`, `IAuditTrail`, `IPostedJournalReader` | Outbound | Platform, business modules | Numbering, approvals, attachments, audit, and posted-journal checks |
| `IInboundIntegrationInbox`, `IExternalReferenceRegistry` | Outbound | Platform, business modules | Idempotent inbound delivery tracking and external-to-internal document mapping |
| `IOpenScopeTransactionReader` | Inbound | Accounting, Inventory, Procurement, Manufacturing, Quality, Sales | Open scope transaction checks implemented by modules |
| `IProcurementMatching`, `IPurchaseOrderInvoicing`, `IOpenPurchaseOrderLineReader`, `IProcurementSupplyReader`, `IPurchaseRequisitionSuggester` | Outbound | Accounting, MasterData, Manufacturing | Supplier invoice matching, invoicing, supply, and requisition suggestions |
| `IInspectionGate`, `IQualityReferenceReader` | Outbound | Inventory, Manufacturing | Inspection requirement and disposition verification |
| `ISalesOrderCommitmentReader`, `IOpenSalesOrderLineReader`, `ISalesDemandReader`, `IShipmentReader` | Outbound | Accounting, MasterData, Manufacturing, Reporting | Sales commitments, open order checks, demand reads, and shipment reporting reads |
| `IWipControlFactsReader` | Outbound | Accounting | WIP value fact for reconciliation |
| Accounting events: `BankStatementClosed`, `BankStatementMatched`, `ControlMismatchDetected`, `CustomerCreditNotePosted`, `CustomerInvoicePosted`, `CustomerReceiptPosted`, `JournalEntryPosted`, `JournalEntryReversed`, `PaymentInstructionCreated`, `PaymentInstructionPaid`, `PeriodClosed`, `PeriodReopened`, `SupplierInvoicePosted`, `SupplierNotePosted`, `SupplierPaymentPosted` | Outbound | Webhook subscribers | Accounting posting, online payment, and closing facts |
| Inventory events: `GoodsReceiptPosted`, `GoodsIssuePosted`, `ProductionOutputRecorded`, `ProductionIssuePosted`, `SalesReturnReceived`, `PurchaseReturnIssued`, `ReservationCreated`, `ReservationReleased`, `ReservationConsumed`, `StockAdjusted`, `StockStatusChanged`, `StockTransferred`, `InventoryValuationChanged` | Outbound | Webhook subscribers, Sales inbox | Inventory posting, reservation, transfer, and valuation facts |
| Manufacturing events: `MaterialConsumed`, `MaterialPlanCompleted`, `ProductionCostFactsReady`, `ProductionDefinitionCreated`, `ProductionDefinitionRevisionActivated`, `ProductionDefinitionRevisionCreated`, `ProductionDefinitionRevisionUpdated`, `ProductionOrderCancelled`, `ProductionOrderClosed`, `ProductionOrderCompleted`, `ProductionOrderCreated`, `ProductionOrderHeld`, `ProductionOrderPlanned`, `ProductionOrderReleased`, `ProductionOrderResumed`, `ProductionOutputRecorded`, `ProductionReportRecorded`, `PurchaseRequisitionSuggested`, `ScrapRecorded` | Outbound | Webhook subscribers | Production definition, planning, execution, and scrap facts |
| Master Data events: `ItemCreated`, `ItemUpdated`, `ItemDeactivated`, `UomConversionChanged`, `PaymentTermsChanged`, `BusinessPartnerUpdated` | Outbound | Webhook subscribers | Item, UOM, payment term, and partner facts |
| Platform events: `TenantProvisioned`, `OrganizationStructureChanged`, `UserDeactivated`, `MembershipSuspended`, `RoleAssignmentChanged`, `DocumentSeriesConfigured`, `ApprovalConfigurationChanged`, `ApprovalBandChanged`, `TenantSettingsChanged`, `TenantProvisioningRequested`, `LegalEntityProvisioningRequested` | Outbound | Webhook subscribers, Platform provisioning consumer | Tenancy, access, configuration, and provisioning facts |
| Procurement events: `GoodsReceiptRequested`, `PurchaseOrderAmended`, `PurchaseOrderClosed`, `PurchaseOrderIssued`, `PurchaseRequisitionApproved`, `PurchaseReturnPosted` | Outbound | Webhook subscribers | Purchasing and receiving facts |
| Quality events: `CorrectiveActionClosed`, `CorrectiveActionOpened`, `CorrectiveActionUpdated`, `DispositionDecided`, `InspectionCompleted`, `InspectionOpened`, `InspectionPlanCreated`, `InspectionPlanDeactivated`, `InspectionPlanRevisionCreated`, `InspectionPlanRevisionUpdated`, `InspectionReleaseReversed`, `InspectionReleased`, `InspectionResultRecorded`, `NonconformanceCorrected`, `NonconformanceRecorded` | Outbound | Webhook subscribers | Inspection, disposition, nonconformance, and corrective action facts |
| Sales events: `CustomerInvoiceRequested`, `DeliveryConfirmed`, `DeliveryRequested`, `PickCompleted`, `PickTaskCreated`, `ProofOfDeliveryRecorded`, `QuotationAccepted`, `QuotationCreated`, `QuotationIssued`, `QuotationRevisionCreated`, `SalesOrderAmended`, `SalesOrderCancelled`, `SalesOrderConfirmed`, `SalesOrderCreated`, `SalesOrderLineCancelled`, `SalesOrderRejected`, `SalesOrderReserved`, `SalesReturnAuthorized`, `SalesReturnCreated`, `ShipmentCreated`, `ShipmentDelivered`, `ShipmentDispatched`, `ShipmentStatusChanged` | Outbound | Webhook subscribers | Quotation, revision, order amendment, delivery, shipment, proof of delivery, and return facts |
