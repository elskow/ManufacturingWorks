# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

Staff at a small or mid-sized manufacturer running the day: sales orders, purchasing, warehouse receipts, production, quality, and finance — often one person covering several of those roles at once. The initial market is Indonesian manufacturers; Singapore follows with the same workspace and entity model.

## Product Purpose

A manufacturing ERP in one workspace: master data, inventory, procurement, production, sales, quality, and accounting for a manufacturer that operates one or more legal entities. Success is a document that travels from quote to order to production to delivery to invoice to payment without leaving the product or re-entering data.

## Positioning

Two claims hold together: the manufacturing flow is native and visible end to end, and multiple legal entities and currencies are first-class rather than an afterthought. Each entity keeps its own documents, numbering, and books — today IDR and SGD side by side — while the operator works from one screen. The product is Indonesian-first: local language, tax identity, statutory retention, document format, and integrations are product scope, not localization afterthoughts.

## Operating Context

Operators work from document lists, a flow board that groups documents by stage, and drag-or-click actions that post the next step. Quality gates hold received and produced stock until a human records results and releases it. Approvals are separate from creation, and the API refuses self-approval. Posting dates follow the legal entity's time zone. The responsive web surface includes barcode/GTIN scan-or-type floor execution for receiving, picking, packing, cycle counts, and production reporting.

## Capabilities and Constraints

- Availability target for the managed service is 99.99999% monthly. This is a production-topology commitment: multi-replica stateless API and Web hosts behind health-checked load balancing, PostgreSQL high availability with synchronous replication and automated failover, point-in-time recovery with RPO ≤ 5 minutes, zero-downtime rolling migrations, and multi-zone failure domains. The single-node Docker Compose file is a development profile and does not satisfy that target.
- Readiness probes check every module schema and refuse traffic while migrations are pending; liveness probes stay database-independent so a database incident does not trigger a restart storm. Production deployments drain requests with a bounded shutdown timeout.

- Modular monolith: .NET 10 API, Blazor Server web app, PostgreSQL, migrations per module.
- Tenancy is per legal entity; a record from another tenant answers 404.
- Money and quantity are decimal; timestamps are UTC; dates are per-entity local.
- Document numbering is per entity and year with an eight-digit sequence; approvals, posting, and reversals are explicit endpoints.
- Inventory valuation defaults to moving weighted average per legal entity, item, ownership, and owner; per-entity policy can instead use FIFO cost layers or standard cost. Standard cost uses item standard cost cards, posts purchase-price variance on procurement receipts and purchase returns, revalues on-hand stock with recorded ledger adjustments when a standard cost changes, and posts conversion variance at production close; FIFO retains landed-cost capitalization and layer reconciliation.
- The UI ships in Bahasa Indonesia (`id-ID`, default) and English (`en-US`), with a language switch in sign-in and the authenticated shell. Numbers and quantities follow the active locale through `Display`, while dates stay ISO `yyyy-MM-dd` and money uses currency-specific symbols and separators. It is one responsive web surface; native apps and offline-first sync are not part of the product.
- Integration is a live product surface: scoped service accounts and API keys, idempotent versioned endpoints, external-reference mapping, inbound sales-order, marketplace order-connector, goods-receipt, and bank-statement flows, plus outbound webhooks with replay, sandbox delivery, and tenant-visible logs. Marketplace connectors bind provider shops to a legal entity, default customer, warehouse, location, and delivery lead days, then resolve SKUs through external references or item codes and record every delivery in the inbound inbox.
- Bulk onboarding is live for master data (units, items, partners, price lists, and price-list entries), opening balances, chart-of-accounts, opening stock, and BOMs with CSV preview, per-row issues, idempotent commit, audit, and domain events. Server-side CSV/JSON exports cover every report plus general ledger and tax reports. Item barcodes and GTINs validate check digits and resolve through scan lookup in floor execution.
- Tenant data exit is a first-class archive: `GET /api/v1/tenant-exports/archive` and the Tenant settings page download a ZIP containing a versioned manifest, one NDJSON file per tenant-scoped table, and stored attachment files. Credentials, secrets, hashes, and operational queues are redacted or excluded, every export is audited, and missing attachment content is reported in the manifest instead of failing the archive.
- Compliance defaults serve Indonesia first: audit/financial retention configurable per tenant with a ten-year default; NPWP/NIK tax identities are normalized on master data and legal entities; tax invoices snapshot seller/buyer identity types and print Indonesian documents; an export-only e-Faktur boundary emits JSON or CSV payloads; and a Coretax submission queue snapshots the e-Faktur payload, publishes adapter events, tracks claim and accepted/rejected/failed results, and keeps duplicate and failed deliveries visible without claiming direct DJP submission. Singapore export adapters provide InvoiceNow JSON and UBL 2.1 PINT SG XML, PayNow instruction references, and SGD GST return reports without automatic IRAS/access-point submission or payment collection; entities remain isolated.
- Indonesian QRIS and virtual account collection is live through tenant-configurable per-entity Midtrans Snap, Xendit Payment Sessions, DOKU Checkout, and direct BCA Virtual Account for Biller adapters: provider credentials and callback verification secrets are write-only, encrypted at rest, and never returned; credential versions and environment-separated settings are retained; payment instructions are created for open whole-rupiah IDR customer invoices; and signed or token-verified settlement callbacks idempotently post the matching customer receipt and update the invoice. Direct BCA virtual account creation allocates the BCA virtual account number locally, and BCA's SNAP access-token, inquiry, and payment-flag endpoints verify RSA and HMAC-SHA512 signatures before posting the receipt. Provider settings, callback URLs, copyable BCA virtual account numbers, and instruction status remain visible in the Accounting workspace.

## Scope Boundaries

### Current release boundaries

- Automated Coretax, IRAS, and access-point network submission and automatic PayNow collection are out of scope; the e-Faktur export, Coretax submission queue, InvoiceNow, GST, and PayNow surfaces are export, queue, or instruction boundaries for adapters. Online QRIS and virtual account collection is supported only for Indonesian IDR invoices through the Midtrans, Xendit, DOKU, and direct BCA Virtual Account for Biller adapters, with BCA direct collection covering BCA virtual accounts only; automatic collection for Singapore PayNow, bank direct debits, provider API order polling, and marketplaces beyond the documented order connectors and intake flows remain roadmap items, and other direct bank host-to-host channels beyond BCA SNAP are a later enterprise adapter. Subcontracting is explicitly out of scope for the current release rather than silently omitted; outsourced operations require a future owned subcontract order, material issue, return, and settlement model.
- Reporting uses live module read models and read-only SQL under the documented Reporting exception; projections are added only where measured performance requires them.

### Explicit non-goals

- Payroll and HR.
- Full budgeting, planning, and group consolidation/elimination beyond the documented reporting outputs.
- Finite-capacity optimization and demand forecasting.
- Offline-first multi-device synchronization.
- Customer/supplier portals and EDI as a first release requirement.
- A proprietary payment gateway; payment providers and bank feeds integrate through adapters and reconciliation.
- Native mobile applications.

## Operations Commitment

- API and Web containers expose health checks and restart policies; API readiness verifies all module databases and pending migrations.
- Production requires at least two API replicas, two Web replicas, database replication with automated failover, encrypted off-site backups with restore drills, and rolling deployment that runs expand/contract migrations before code rollout.
- Incidents are visible through `/health/live`, `/health/ready`, structured JSON logs with correlation IDs, and module audit trails.

## Evidence on Hand

- `SRS.md` — domain model, decisions, and behaviour.
- Generated OpenAPI contract at `/openapi/v1.json` (Scalar UI at `/scalar` in Development) — the HTTP contract for `/api/v1`.
- A seeded Development workspace with two legal entities (IDR and SGD), items, partners, and documents in several flow stages.
- No customer testimonials, press, pricing pages, or brand assets exist in the repository.

## Product Principles

1. The flow is the interface: a document's next step is visible, and one action takes it.
2. One workspace, one truth: operations and accounting read the same records.
3. Every entity keeps its own books: entities and currencies are never blurred.
4. Built documents, not mockups: screens show real records, real states, and real postings.
