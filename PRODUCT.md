# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

Staff at a small or mid-sized manufacturer running the day: sales orders, purchasing, warehouse receipts, production, quality, and finance — often one person covering several of those roles at once.

## Product Purpose

A manufacturing ERP in one workspace: master data, inventory, procurement, production, sales, quality, and accounting for a manufacturer that operates one or more legal entities. Success is a document that travels from quote to order to production to delivery to invoice to payment without leaving the product or re-entering data.

## Positioning

Two claims hold together: the manufacturing flow is native and visible end to end, and multiple legal entities and currencies are first-class rather than an afterthought. Each entity keeps its own documents, numbering, and books — today IDR and SGD side by side — while the operator works from one screen.

## Operating Context

Operators work from document lists, a flow board that groups documents by stage, and drag-or-click actions that post the next step. Quality gates hold received and produced stock until a human records results and releases it. Approvals are separate from creation, and the API refuses self-approval. Posting dates follow the legal entity's time zone.

## Capabilities and Constraints

- Modular monolith: .NET 9 API, Blazor Server web app, PostgreSQL, migrations per module.
- Tenancy is per legal entity; a record from another tenant answers 404.
- Money and quantity are decimal; timestamps are UTC; dates are per-entity local.
- Document numbering is per entity and year; approvals, posting, and reversals are explicit endpoints.
- The UI is English, utility-first Tailwind with Ant Design components, and ships as one web surface (no native apps).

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
