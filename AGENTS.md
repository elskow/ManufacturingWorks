# AGENTS.md

How code in this repository is written. `SRS.md` maps the specification; `spec/` carries the domain model, architecture, and behavior rules; `api/openapi.yaml` carries the HTTP contract.

## The specification is a guide, not a cage

- Build what the product needs. When the requirement is silent, incomplete, or wrong, make the better product decision and carry on; a missing requirement never blocks work.
- Enhancements beyond the specification are welcome: extra endpoints, extra fields, extra validation, better defaults.
- When a decision changes a statement in `spec/` or `api/openapi.yaml`, update it in the same change. Do not leave the documents contradicting the code.
- Behavior that a reader would not predict from the domain belongs in the matching `spec/` file, in the same change that adds it.

## Code rules

- **No comments.** No `//`, no `/* */`, no XML doc comments. A name that needs a comment needs a better name; a block that needs a comment needs to become two functions.
- **No stubs.** No `NotImplementedException`, no `TODO`, no empty body, no endpoint that answers nothing, no seeded fake data. If a behaviour is not built, it is absent.
- **No boilerplate.** No layers, base classes, empty folders, generic repositories, or seams before the first caller exists. The first caller writes the shape; the second generalises it.
- **Readability, then scalability.** A reader who knows the domain follows the code without the author present. When the two conflict, prefer the version the next engineer can change safely.
- **Abstraction on the second repetition.** Delete wrappers that only forward arguments, and interfaces with one implementation and no second caller.
- **Calculations are pure functions.** Availability, valuation, rounding, tax, netting, matching: static functions over records, no I/O, no ambient state. Persistence and transport sit at the edge.
- **Validate once, at the boundary.** A guard that duplicates a type, a database constraint, or an earlier check is deleted.
- **Records and `switch` over hierarchies.** Composition before inheritance. Discriminated results and pattern matching before class trees.
- **Styling is inline utilities.** Tailwind utilities live on the markup, including `[&_descendant]` variants for rules a container owns. Only four stylesheets exist: `theme.css` (tokens), `base.css` (element defaults, focus, scrollbars, motion), `components/antd.css` (Ant Design overrides), and `app.css` (layer order and imports). There are no component stylesheets; a new one needs a reason a reviewer can see.
- **Money and quantity are `decimal`**, never `double` or `float`. Timestamps are UTC `DateTimeOffset`.

## No tests, no helper scripts

- The repository ships no test project. Verification is manual end-to-end against the running API and database; automated tests are not part of this codebase.
- No hand-written validation scripts, generators, or checker tools. If something needs checking, run the existing CLI (`dotnet build`, `dotnet ef`, `curl`, `redocly`) instead of writing code for it.
- A change is done when the built application exercises it, not when a script reports on it.

## Module boundaries

- A module owns its schema, its rules, and its migrations. No module reads or writes another module's tables.
- Cross-module work goes through the owning module's contract, synchronously where the caller needs the answer before its transaction commits.
- Tenant identity comes from the authenticated session, never from a request field. A record of another tenant answers 404.
- Inventory owns stock quantity; Accounting owns financial records. Commercial modules hold read models and never mutate stock or ledger state.

## Contract rules

- `api/openapi.yaml` is the HTTP surface, OpenAPI 3.1 under `/api/v1`. Rejections are `application/problem+json` carrying `code` and optional `fields`.
- `Idempotency-Key` is required on any POST that creates a stock or financial effect.
- Versioned aggregates carry `version` and honour `If-Match`; a mismatch answers 409 with the current version.
- Lists use cursor pagination with a page size ceiling of 200.
- When the code and the contract disagree, fix both in the same change.

## Commits

- One slice per commit. The subject names the capability it adds, not the file it touched.
- Code, its migration, and any specification or contract line it changes ship together.
