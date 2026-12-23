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

Operators work from document lists, a flow board that groups documents by stage, and drag-or-click actions that post the next step. Quality gates hold received and produced stock until a human records results and releases it. Approvals are separate from creation, and the API refuses self-approval. Posting dates follow the legal entity's time zone. The responsive web surface is being extended with barcode scan-or-type floor execution.

## Capabilities and Constraints

- Modular monolith: .NET 10 API, Blazor Server web app, PostgreSQL, migrations per module.
- Tenancy is per legal entity; a record from another tenant answers 404.
- Money and quantity are decimal; timestamps are UTC; dates are per-entity local.
- Document numbering is per entity and year with an eight-digit sequence; approvals, posting, and reversals are explicit endpoints.
- Inventory valuation defaults to moving weighted average per legal entity, item, ownership, and owner. FIFO is the next valuation policy; standard cost is a later finance-led capability.
- The UI ships in Bahasa Indonesia (`id-ID`, default) and English (`en-US`), with a language switch in sign-in and the authenticated shell. Numbers and quantities follow the active locale through `Display`, while dates stay ISO `yyyy-MM-dd` and money uses currency-specific symbols and separators. It is one responsive web surface; native apps and offline-first sync are not part of the product.
- Integration is an active product surface: scoped service accounts/API keys, versioned endpoints, idempotency, external references, inbound document flows, and outbound webhooks with delivery visibility are being delivered as roadmap slices.
- Bulk onboarding is live for master data (units, items, partners, price lists, and price-list entries), opening balances, chart-of-accounts, opening stock, and BOMs with CSV preview, per-row issues, idempotent commit, audit, and domain events. Server-side CSV/JSON exports cover every report plus general ledger and tax reports.
- Compliance defaults serve Indonesia first: audit/financial retention configurable per tenant with a ten-year default; NPWP/NIK tax identities are normalized on master data and legal entities; tax invoices snapshot seller/buyer identity types and print Indonesian documents; and an export-only e-Faktur/Coretax boundary emits JSON or CSV payloads for adapter import without claiming automatic submission. Singapore adapters are added later without changing entity isolation.

## Scope Boundaries

### Current release boundaries

- Subcontracting, marketplace connectors beyond the documented intake flows, automated Coretax submission, and Singapore-specific e-invoicing/payment adapters are roadmap items until their owning slices ship; the e-Faktur/Coretax boundary is export-only.
- Reporting uses live module read models and read-only SQL under the documented Reporting exception; projections are added only where measured performance requires them.

### Explicit non-goals

- Payroll and HR.
- Full budgeting, planning, and group consolidation/elimination beyond the documented reporting outputs.
- Finite-capacity optimization and demand forecasting.
- Offline-first multi-device synchronization.
- Customer/supplier portals and EDI as a first release requirement.
- A proprietary payment gateway; payment providers and bank feeds integrate through adapters and reconciliation.
- Native mobile applications.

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
