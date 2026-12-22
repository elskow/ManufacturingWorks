# ManufacturingWorks Specification

ManufacturingWorks is a multi-tenant manufacturing ERP. It covers master data, inventory, procurement, manufacturing, sales, quality, accounting, and reporting in one modular monolith. The HTTP contract is generated from endpoint metadata.

This specification states current behavior only. Writing rules and canonical terms are in `spec/glossary.md`.

## Reading map

| Document | Contents |
|---|---|
| `spec/glossary.md` | Canonical terms, preferred terms, and specification writing rules. |
| `spec/architecture.md` | Runtime shape, module ownership, dependency directions, cross-module contracts, integration, storage, and HTTP and UI boundaries. |
| `spec/system.md` | Cross-cutting rules: tenancy, identity, sessions, approvals, numbering, audit, precision, time, idempotency, pagination, errors, attachments, retention, accessibility, localization, performance, security, availability, and operations. |
| `spec/workflows.md` | End-to-end Procure-to-Pay, Plan-to-Produce, Order-to-Cash, Record-to-Report, and Lot Traceability flows. |
| `spec/modules/platform.md` | Tenancy, organization structure, users, sessions, OIDC, roles, numbering, approvals, settings, attachments, audit, and webhooks. |
| `spec/modules/masterdata.md` | Items, categories, units, currencies, exchange rates, partners, payment terms, tax registrations, price lists, and supplier prices. |
| `spec/modules/inventory.md` | Stock ledger, balances, availability, reservations, transfers, picking, adjustments, cycle counts, status, valuation, and genealogy. |
| `spec/modules/procurement.md` | Requisitions, RFQs, supplier quotations, purchase orders, amendments, goods receipts, matching, returns, and supplier performance. |
| `spec/modules/manufacturing.md` | Production definitions, revisions, work centers, calendars, material planning, production orders, reports, completion, and costing. |
| `spec/modules/sales.md` | Quotations, sales orders, pricing, discounts, credit, reservations, deliveries, invoice requests, returns, and intercompany links. |
| `spec/modules/quality.md` | Inspection plans, inspections, results, nonconformances, dispositions, corrective actions, and reason codes. |
| `spec/modules/accounting.md` | Chart of accounts, posting rules, journal entries, periods, payables, receivables, tax, bank reconciliation, FX, fixed assets, and statements. |
| `spec/modules/reporting.md` | Live operational and financial reports, group summaries, intercompany review, and lot traceability. |
| Generated OpenAPI contract | HTTP contract under `/api/v1`: paths, payloads, schemas, and responses. Development serves it at `/openapi/v1.json` with Scalar at `/scalar`; the build emits it for CI artifacts and the API image. |

## Authority

- `spec/modules/<module>.md` defines the module domain model, states, invariants, workflows, rules, and contracts.
- `spec/system.md` applies to every module. A module file adds narrower rules.
- `spec/architecture.md` defines module ownership, dependency directions, runtime flow, storage, and integration boundaries.
- `spec/workflows.md` connects modules through end-to-end flows. Module files hold the detailed rules.
- `spec/glossary.md` defines terms used across the specification.
- The generated OpenAPI contract is normative for HTTP paths, payloads, and success responses. Rejection rules live in this specification and the module files.
- When behavior changes, update the owning specification file and endpoint metadata together. Do not leave the documents contradicting the code.

## Reading order

1. Read `spec/glossary.md` for terms.
2. Read `spec/architecture.md` for boundaries and contracts.
3. Read `spec/system.md` for system-wide rules.
4. Read `spec/workflows.md` for cross-module flow.
5. Read the module files for the modules in scope.
6. Generate the OpenAPI contract at `/openapi/v1.json` in Development, or open Scalar at `/scalar`, for HTTP details.
