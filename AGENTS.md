# AGENTS.md

How code in this repository is written. Product scope, entities, and behaviour come from `SRS.md`; that document is normative, this file governs the code.

## Source of truth

- `SRS.md` Part II holds 196 requirement blocks (`REQ-*`, `NFR-*`), 89 use cases (`UC-*`), 30 decisions (`DEC-01`…`DEC-30`), 27 invariants (§16), and the traceability matrix (§38).
- Build only what a requirement block states. When a behaviour has no block, write the block first, then the code, then its matrix row (§24.11).
- A `DEC-*` row outranks convenience. Changing a decision means editing §24.2 and the §20 record in the same change.
- Error codes follow §24.9: `SCREAMING_SNAKE`, one condition per code, module prefix from §24.4.

## Code rules

- **No comments.** No `//`, no `/* */`, no XML doc comments. A name that needs a comment needs a better name; a block that needs a comment needs to become two functions. This is not negotiable and is checked in review.
- **No stubs, ever.** No `NotImplementedException`, no `TODO`, no empty method body, no placeholder response, no seeded fake data in a production path. If a behaviour is not built, its endpoint and its type are absent from the surface.
- **No boilerplate first.** Do not create layers, base classes, empty folders, generic repositories, or abstraction seams before the first real caller exists. The first caller writes the shape; the second caller generalises it.
- **Readability, then scalability.** A reader who knows the domain should follow the code without the author present. When the two conflict, prefer the version the next engineer can change safely.
- **Add the abstraction on the second repetition.** Delete any wrapper that only forwards its arguments, and any interface with one implementation and no test double.
- **Calculations are pure functions.** Availability, valuation, rounding, tax, MRP netting, three-way match arithmetic: static functions over records, no I/O, no ambient state. Persistence and transport live at the edge.
- **Validate once, at the boundary.** A guard that duplicates a type, a database constraint, or an earlier check is deleted, not kept for comfort.
- **Records and `switch` over hierarchies.** Prefer a discriminated result and pattern matching to a class tree with one implementation. Composition before inheritance, always.
- **Money and quantity are `decimal`** with the precision of DEC-06, never `double` or `float`. Timestamps are UTC `DateTimeOffset`; business dates come from the legal-entity timezone (DEC-08).

## Module boundaries

- A module owns its schema, its rules, and its migrations. No module reads or writes another module's tables (§13.2, §13.3).
- Cross-module work goes through the contracts of the owning module, synchronously where a decision is needed before the caller's transaction commits (DEC-15).
- Tenant identity comes from the session claim only; a client-supplied tenant is ignored (DEC-02). A record of another tenant answers 404, never 403.
- Quantity authority is Inventory, financial authority is Accounting (DEC-14, DEC-15). A commercial module stores a projection and never mutates stock or ledger state.

## Verification

- `dotnet build` and `dotnet test` for code; `python3 tools/doc_gates.py` and `python3 tools/contract_gates.py` for the document and the contract; `npx @redocly/cli lint api/openapi.yaml` for OpenAPI validity.
- Every test that proves a requirement carries its identifier in the test name, `[Req:REQ-INV-004]`, and asserts at least one acceptance bullet of that block (§36.2).
- A skipped test is not a green test. A build whose traceability extract misses a `Test` requirement is red (§36.4).
- Run the narrowest check that covers the change, then stop. No full-suite runs to confirm a rename.

## Contract rules

- `api/openapi.yaml` is OpenAPI 3.1 under `/api/v1` (DEC-26). Errors are `application/problem+json` with `code` and optional `fields`.
- `Idempotency-Key` is required on any POST that creates a stock or financial effect; its value is `<module>:<docType>:<docId>:<version>` (DEC-15).
- Versioned aggregates carry `version` and honour `If-Match`; a mismatch answers 409 with the current version.
- Lists use cursor pagination with a page size ceiling of 200. No offset pagination.
- Every operation cites the requirement it satisfies in its `x-requirement` field and the codes it can return in `x-error-codes`.

## Commits

- One requirement set per commit. The subject names the requirement or decision it advances, not the file it touched.
- The SRS change, its matrix row, and the code ship together. Never split them across commits.
