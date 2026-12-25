# Platform

## Scope

Platform owns tenant boundary, provisioning, organizational hierarchy, identities and sessions, OIDC sign-in, invitations and memberships, roles and permission decisions. It also owns document series and numbering, approval configuration and workflow, tenant settings, attachments, audit log, outbound webhooks, integration service accounts and API keys, external entity references, the idempotent inbound integration inbox, integration activity logs, and the bulk-import job framework. It owns no business document lifecycle, stock, accounting posting, or master data. Platform endpoints carry the `Platform` tag in the generated OpenAPI contract under `/api/v1`.

## Domain model

### Aggregates

- Tenant: unique `ProvisioningRequestKey`, legal name, country, time zone, base currency, status.
- Organization: one per tenant, code unique per tenant; provisioning creates `HQ`.
- Legal entity: one organization, code unique per tenant; provisioning creates `LE1`; country, base currency, time zone, `LegalHold`, status, optional `TaxRegistrationNumber` (≤32), `IsVatRegistered` (default false), optional `TaxOfficeCode` (≤8), optional `RegisteredAddress` (≤512).
- Facility: one legal entity, code unique per legal entity, address.
- Warehouse: one legal entity and facility, code unique per legal entity, `DefaultStorageLocationId`.
- Storage location: one warehouse, code unique per warehouse, `IsDefault`, zone, capacity, priorities.
- Department: one legal entity, optional facility, code unique per legal entity, optional cost-center code.
- Document series: unique `(TenantId, LegalEntityId, Module, DocumentType, Year)` with prefix, `NextNumber`, `Financial`.
- Approval configuration: active single-step rule per legal entity and document type. Band: minimum amount, effective date, 1-5 ordered role steps. Instance: document approval with instance number, status, steps, requester, amount, currency.
- User, membership, assignment, invitation: user has email, password hash, active flag, lock, TOTP. Membership `(TenantId, UserId)` unique. Assignment has role, scope, `EffectiveFrom`. Invitation has email, token hash, expiry, `ConsumedAt`, `RevokedAt`.
- Password reset token: one user, SHA-256 token hash, creation and expiry times, optional `RequestedByIp`, and `ConsumedAt`.
- Session, external identity, OIDC code: session has user, optional tenant/membership, scope, refresh hash, expiries, activity, `RevokedAt`. External identity links issuer, subject. OIDC code is hashed, single-use, two-minute.
- Tenant settings: version, MFA policy, time zone, session limits, MIME allowlist.
- Attachment: tenant, entity type/id, file name, type, size, SHA-256, storage key, uploader, time.
- Audit record: tenant, legal entity, actor, scope, action, entity, before/after JSON, correlation ID, timestamp.
- Webhook subscription: name, URL, secret, event types, active flag, version, timestamps. Delivery: subscription/module/event, payload, status, attempts, retry times, response, error, completion, optional `ReplayOfDeliveryId`, `Sandbox` flag. Dispatch mark: tenant/module/event, outcome, failure reason, evaluation time. Processed event: tenant, consumer, event id, payload hash, processed time; unique `(TenantId, Consumer, EventId)`. Outbox lease: tenant, module, event id, owner, lease times.
- Service account: tenant, name, optional description, status, catalog permissions, all-legal-entities flag, restricted legal entity ids, IP/CIDR allowlist, timestamps, version.
- API key: tenant, service account, name, unique key prefix, SHA-256 secret hash, optional expiry, optional revocation and last-used timestamps, version.
- Integration request log: tenant, API key, service account, method, path, response status code, occurrence time.
- Integration external reference: tenant, module, entity type, entity id, external system, external id, timestamps, version; unique `(TenantId, Module, EntityType, ExternalSystem, ExternalId)`.
- Integration inbox message: tenant, source, optional external id and idempotency key, payload JSON and SHA-256 hash, status, optional response JSON and error, received/processed timestamps, version. Unique `(TenantId, Source, IdempotencyKey)` when the key is non-null and unique `(TenantId, Source, ExternalId)` when the external id is non-null.
- Bulk import job: tenant, handler kind, status, original file name, optional legal entity, raw CSV payload, row/valid/error/imported counts, JSON validation issues, creator, timestamps, optional commit time and commit idempotency key. Unique commit idempotency key per tenant while non-null.

### States

- Hierarchy nodes are `active` or `inactive` with `DeactivatedAt`; provisioning creates them active; organizations cannot deactivate.
- Membership is `active` or `suspended`. User is active or inactive. Session is active, revoked, or expired.
- Invitation status is computed as `pending`, `expired`, `consumed`, or `revoked`; acceptance sets `ConsumedAt`; revocation sets `RevokedAt` on an unconsumed invitation and leaves a retained record.
- Password reset token is active while unconsumed and unexpired; consumption is terminal.
- Approval configuration is active or inactive. Approval instance and steps are `pending`, `approved`, or `rejected`.
- Webhook subscription is active or inactive. Delivery is `pending`, `succeeded`, or `failed`; replay deliveries copy a terminal delivery into a new pending row carrying `ReplayOfDeliveryId`, and sandbox deliveries carry `Sandbox=true` without contributing to subscription production metrics or failure counters. Dispatch outcome is `delivered`, `existing`, `unmatched`, `unknown_event`, `invalid_payload`, or `failed`; a retrying delivery is `pending` with attempts above zero, and a disabled delivery is a non-succeeded delivery whose subscription is inactive or removed.
- Service account is `active` or `revoked`; revocation is terminal. API key is active while unrevoked and unexpired, expired once `ExpiresAt` passes, and revoked when `RevokedAt` is set; revocation is terminal. Integration request logs are append-only.
- Integration inbox message is `received`, `processed`, or `failed`; `processed` and `failed` are terminal. External reference mappings are upserted with a version and never deleted by the integration API.
- Bulk import job is `previewed`, `committing`, `committed`, or `failed`. Commit claims a previewed or failed job into `committing`, then sets it `committed` after the handler succeeds; validation or handler failure returns it to `failed`.

### Invariants

- Every transaction belongs to one tenant, one legal entity.
- A transaction must not combine records from different tenants or legal entities unless an intercompany process allows.
- Facility belongs to one legal entity; warehouse to one legal entity and facility; storage location to one warehouse and inherits its legal entity.
- Every warehouse has one default location; location needs warehouse; warehouse needs facility.
- Role assignment grants at its scope and descendants only, never ancestor or sibling.
- Membership belongs to one tenant. Tenant session has one tenant and membership; platform session has none.
- A user has at most one unconsumed password reset token; issuing a new token marks prior unconsumed tokens consumed.
- Deactivation preserves rows and identifiers; it never deletes. Warehouse deactivation changes location status only.
- A tenant keeps at least one active administrator: deleting, suspending, or deactivating the last active assignment granting `platform.role.assign` or active `tenant-admin` membership returns 409 `PLATFORM_LAST_ADMIN`.
- Evaluation uses tenant, organization, legal entity, facility, warehouse, storage location. Role assignments use the first five.
- Provisioning creates `MAIN` facility before warehouse.
- Base currency changes only without posted journals; drafts do not lock it.
- Audit is append-only and records actor, tenant, before/after values, correlation ID.
- Integration events enter outbox in state-change transaction; request trace ID is correlation ID.
- Provisioning consumer records `ProcessedEvent` and `AccountingProvisioningMark` before acknowledging an outbox row; replaying a processed event id returns success without re-applying, while conflicting payload for the same idempotency key returns 409 `PLATFORM_PROVISIONING_KEY_REUSED`.
- Webhook dispatcher leases every fresh outbox event; expired leases are reclaimed after `Platform:OutboxLeaseSeconds`; every evaluated event has one dispatch mark.
- A tenant has at most 20 service accounts; one service account has at most 10 active API keys. Every service account permission must exist in the role catalog; restricted accounts carry at least one legal entity belonging to the tenant; allowlist entries must be valid IPv4 or IPv6 addresses or CIDR ranges.
- API key tokens use `mwk_<keyId:N>.<secret>`; only the SHA-256 hash of the secret is stored. API-key requests evaluate permissions from the account and enforce its legal-entity restriction through the session principal; they never pass through user-session JWT validation.
- External references resolve uniquely per tenant, module, entity type, external system, and external id; changing the mapped entity updates the existing row and increments its version.
- Inbox messages require at least one of idempotency key or external id; reusing either key with a different payload or conflicting key mapping returns 409 `PLATFORM_INTEGRATION_INBOX_CONFLICT`. Received payloads must be valid JSON and are hashed with SHA-256.
- Webhook replay rows are excluded from the production delivery unique key so a replay can preserve the original subscription, module, event id, event type, and payload.
- Bulk import preview validates rows without creating imported records. Commit requires an idempotency key, claims the job before invoking the handler, and treats the same key on the same committed job as a replay while rejecting a key used by another import.

### Workflows

### Provision a tenant

1. Operator -> `POST /api/v1/tenants` with `Idempotency-Key` -> tenant, `HQ`, `LE1`, `MAIN` facility/warehouse, `MAIN-DEFAULT` location, `tenant-admin` assignment, settings, series, events, audits.
2. Platform -> enqueues `TenantProvisioningRequested`; consumer -> processed event + `ITenantAccountingProvisioning` -> completion mark; replaying a processed event id returns success without re-applying.
3. Operator -> attaches signed order.

### Configure the structure

1. Administrator -> creates facility, warehouse, locations, departments -> events, audits.
2. Administrator -> patches/deactivates with `If-Match` -> state, event, audit; open documents/dependents block.

### Invite and accept a user

1. Administrator -> creates invitation -> token once, email if enabled, audit.
2. Invitee -> accepts within seven days with token and password -> user, zero-role membership, consumed invitation, audit.

### Assign roles and check authorization

1. Administrator -> creates membership with tenant role -> assignment, event, audit.
2. Administrator -> creates assignment -> containment check.
3. Caller -> contract or `/api/v1/authorization/check` -> decision, scope, reason.

### Sign in and manage a session

1. User -> enrolls/confirms TOTP.
2. User -> `POST /api/v1/sessions` with credentials, optional tenant/scope/TOTP -> tokens.
3. User -> protected call -> validation, idle extension.
4. User -> refresh/sign-out -> rotate/revoke.

### Recover a password and administer sessions

1. Anonymous caller -> `POST /api/v1/auth/password-reset/request` with email -> 202 with generic outcome; an active account gets a one-hour token by mail, or the token is logged when mail is disabled.
2. Caller -> `POST /api/v1/auth/password-reset/confirm` with email, token, new password -> password replaced, token consumed, all user sessions revoked, audit written.
3. User -> `GET /api/v1/sessions` or `DELETE /api/v1/sessions/{sessionId}` -> own session list or revocation.
4. Administrator -> `GET /api/v1/users/{userId}/sessions`, `DELETE /api/v1/users/{userId}/sessions/{sessionId}`, or `POST /api/v1/users/{userId}/sessions/revoke-all` -> target-user session administration with audit and immediate revocation.

### Sign in through OIDC

1. User -> `GET /api/v1/auth/oidc/login` -> state, nonce, tenant cookies.
2. Provider -> callback -> validate, link/create user, two-minute code, redirect.
3. User -> `POST /api/v1/sessions/exchange` -> session.

### Configure series and numbering

1. Administrator -> create/patch series -> event, audit.
2. Module -> `IDocumentNumbering` -> `{PREFIX}-{YEAR}-{NNNNNN}`.

### Configure approval and decide

1. Administrator -> save rule/band -> prior rule inactive; rule, event, audit.
2. Module -> `IApprovalWorkflow` -> rule.
3. Approver -> approve/reject -> step, instance, audit.

### Change settings and manage attachments

1. Administrator -> patch with `If-Match` -> version, audit, events.
2. Caller -> upload file -> validation, content, metadata, audit.
3. Caller -> list/read/download -> scope enforced; cross-tenant absent.

### Query audit and manage webhooks

1. Auditor -> query/export -> scoped rows; export count, checksum.
2. Administrator -> create subscription -> version 1, secret.
3. Administrator -> patch/rotate/test/sandbox/list/retry/replay -> state, audit.
4. Sandbox -> marked delivery sent immediately, no production metrics; replay -> new pending row preserving subscription, event, payload, and sandbox flag.
5. Dispatcher -> deliveries; worker signs, retries; attempt 8 fails.

### Manage service accounts and API keys

1. Administrator -> create, list, read, patch, or revoke service accounts under `/api/v1/service-accounts` -> tenant-scoped validation, version/ETag checks, limits, audit.
2. Administrator -> create, list, revoke, or rotate API keys under `/api/v1/service-accounts/{serviceAccountId}/api-keys` -> secret and token returned once; list views never expose them.
3. Revoke account -> status becomes `revoked` and every unrevoked key is revoked in the same transaction.

### Call the API with an API key

1. Client -> `Authorization: Bearer mwk_...` or `X-API-Key` -> API-key middleware parses the key id, verifies the SHA-256 secret hash in constant time, and checks key, service account, tenant, expiry, revocation, IP allowlist, and per-key rate limit.
2. Middleware -> service-account principal with `sub`/`sa`, `tenant`, `scope=tenant`, `perm`, and restricted `le` claims -> permission evaluator checks account permissions and legal entity scope.
3. Success -> response plus `LastUsedAt` and one integration request log row written best-effort after the response; failures answer a Problem with the owning code.

### Link external references, receive inbox messages, and read integration logs

1. Caller or module -> `POST /api/v1/integration/external-references` or `IExternalReferenceRegistry.UpsertAsync` -> validate mapping fields, lock the mapping key, create or update the row, increment version when the entity changes, audit.
2. Caller -> `GET /api/v1/integration/external-references` or `/resolve` -> tenant-scoped filter or unique resolution by external system, entity type, and external id; ambiguous unqualified resolution returns 409.
3. Caller -> `POST /api/v1/integration/inbox` -> validate at least one key and JSON payload -> `IInboundIntegrationInbox.ReceiveAsync` returns existing duplicate receipt or stores a `received` message with payload hash and audit.
4. Caller -> `GET /api/v1/integration/inbox` or `/integration/logs` -> newest-first cursor pages merging API-key request logs, inbox messages, and webhook deliveries with source/status/date filters.

### Bulk import master data

1. Caller -> `GET /api/v1/imports/kinds` -> registered handler kinds, titles, required permissions, columns, and required columns.
2. Caller -> `POST /api/v1/imports/{kind}/preview` with CSV body or multipart file -> UTF-8 parse, header check, row limit, handler validation, stored job and per-row issues; returns 201 with job id and counts.
3. Caller -> `GET /api/v1/imports/{jobId}` -> stored job status and issues while the caller holds the handler permission.
4. Caller -> `POST /api/v1/imports/{jobId}/commit` with `Idempotency-Key` -> reparse and revalidate stored payload, claim commit key, invoke handler inside its module transaction, write `import.committed` audit, return commit response.

## Rules

### Shared request conventions

- Backend authorizes every protected operation. Protected endpoints need an active session. Tenant operations need a session tenant else `PLATFORM_TENANT_CONTEXT_MISSING`.
- Session chooses tenant; `tenantId` header or query cannot switch a tenant session.
- Missing or foreign records return 404 `PLATFORM_RESOURCE_NOT_FOUND` unless stated.
- Mutable records carry a version; updates need `If-Match`; missing or invalid returns 428 `PLATFORM_PRECONDITION_REQUIRED`, stale returns 409 `PLATFORM_CONCURRENCY_CONFLICT`.
- Successful mutation sets `ETag` when result has version; document-series patch returns `PLATFORM_CONCURRENCY_CONFLICT` for invalid `If-Match`.
- Lists use cursor pagination, default 50, range 1-200; invalid limit returns `PLATFORM_PAGE_SIZE_EXCEEDED`, invalid cursor returns `PLATFORM_CURSOR_INVALID`.
- Codes trim uppercase, 1-32 chars; invalid returns `PLATFORM_CODE_INVALID`, duplicate returns `PLATFORM_CODE_CONFLICT`.
- Names trim 1-200 chars; invalid returns `PLATFORM_SETTING_VALUE_INVALID`.
- Country is two ASCII letters, currency three ASCII letters (ISO 4217); invalid currency returns 422 `PLATFORM_CURRENCY_INVALID`; time zone must exist in IANA.
- Address needs line 1 (≤200), optional line 2 (≤200), city (≤100), optional postal (≤32), country (2 letters).
- Zone is optional uppercase ≤32 letters, digits, `-`, `_`; capacity optional, non-negative, ≤6 decimals; priorities 0-999, lower preferred.
- Cost-center code is optional ≤32 chars.

### Workspace scope

- The web workspace resolves one active legal entity from the session's permitted active entities and stores the selection in browser `localStorage` under a key scoped to the tenant and user.
- On sign-in, token or permission refresh, tenant switch, and sign-out the scope revalidates against the legal-entity directory: a stored entity is restored only when it is still permitted and active, a stale entity is cleared and removed from storage, and the first permitted active entity is selected when no valid selection exists.
- Scope changes notify subscribed pages through the scope `Changed` event; entity-scoped pages resolve the scope before loading, and an invalid, foreign, inactive, or missing `entity` query value is cleared or answers the standard access-denied state instead of loading all tenant entities.
- Web mutations use the resolved active legal entity or send an explicit entity in the request.

### Tenants and provisioning

- `POST /api/v1/tenants` needs `platform.tenant.provision`; `Idempotency-Key` is 1-200 chars else `PLATFORM_SETTING_VALUE_INVALID`.
- Platform validates legal name, country, IANA time zone, ISO 4217 currency.
- Provisioning creates active tenant, `HQ` organization, `LE1` legal entity, `MAIN` facility/warehouse, `MAIN-DEFAULT` location, actor `tenant-admin` assignment.
- Facility `MAIN` uses `Main Facility`, address line 1 legal name, city `Headquarters`, request country.
- Defaults: MFA `optional`, requested time zone, 15-minute access, 8-hour refresh, 30-minute idle, allowlist `application/pdf`, `image/png`, `image/jpeg`.
- Provisioning creates default series for current tenant-time-zone year.
- Provisioning writes `TenantProvisioned`, `OrganizationStructureChanged` per node, `DocumentSeriesConfigured` per series, `RoleAssignmentChanged`, `TenantProvisioningRequested`.
- Provisioning audits membership, tenant, organization, legal entity, facility, warehouse, each series.
- Same-key replay with identical legal name, country, time zone, currency returns 200 with original ids and re-enqueues `TenantProvisioningRequested`.
- Different payload returns 409 `PLATFORM_PROVISIONING_KEY_REUSED`; missing replay scope returns `PLATFORM_PROVISIONING_INCOMPLETE`.
- Concurrent unique violation rolls back and replays by key; without key tenant, returns `PLATFORM_CODE_CONFLICT`.
- Provisioning consumer selects unprocessed `TenantProvisioningRequested` and `LegalEntityProvisioningRequested` outbox events in batches, retries failures, and processes each under an advisory lock on the event.
- Consumer persists `ProcessedEvent` keyed `(TenantId, Consumer, EventId)` with the event payload hash and `AccountingProvisioningMark` in the same Platform transaction as completion; replayed event ids return success without re-applying, and a conflicting payload for a processed event id or the same tenant `Idempotency-Key` returns 409 `PLATFORM_PROVISIONING_KEY_REUSED`.
- Consumer calls `ITenantAccountingProvisioning` once per tenant and legal entity without `AccountingProvisioningMarks`; Accounting seeds accounts, rules, 12 monthly periods idempotently.
- Tenant reads need `platform.tenant.read`; tenant sessions see own tenant, platform operators see all, non-operator requests for another tenant or without a tenant scope return `PLATFORM_RESOURCE_NOT_FOUND`; tenant list is cursor paginated.

### Organizational hierarchy

- One organization per tenant; second returns `PLATFORM_HIERARCHY_DEPTH_INVALID`.
- Legal-entity creation needs `platform.structure.manage` at tenant scope and organization in tenant else `PLATFORM_HIERARCHY_INVALID`; it creates default series, enqueues `LegalEntityProvisioningRequested`.
- Legal-entity create and patch accept optional `taxRegistrationNumber` (trimmed, blank stores null), `isVatRegistered` (create defaults false), optional `taxOfficeCode` (trimmed, up to 8 chars), and optional `registeredAddress` (trimmed, up to 512 chars). For `countryCode = ID`, `taxRegistrationNumber` is the Indonesian NPWP/NIK: punctuation (`.`/`-`/space) is removed and the stored value is exactly 15 or 16 digits; malformed values return 400 `PLATFORM_SETTING_VALUE_INVALID` with `fields.taxRegistrationNumber`. Other countries accept up to 32 chars. Overlong values return 400 `PLATFORM_SETTING_VALUE_INVALID` with the field.
- Legal-entity patch changes name, time zone, base currency, tax fields, status, `legalHold`. Omitted tax strings leave the stored value; an empty string clears a nullable tax field. Base currency after posted journal returns 409 `PLATFORM_BASE_CURRENCY_LOCKED`; drafts do not lock.
- Structure patches and deactivations need `platform.structure.manage` at the owning scope, resolve tenant and parents from the session and records, require `If-Match` against the stored version, and set `ETag` on every successful response including idempotent no-ops; stale versions return 409 `PLATFORM_CONCURRENCY_CONFLICT`.
- Legal-entity GET/list responses include `taxRegistrationNumber`, `isVatRegistered`, `taxOfficeCode`, and `registeredAddress`.
- `ILegalEntityDirectory` snapshots carry the tax fields and legal entity name after the existing fields; existing snapshot construction remains valid.
- Legal-entity deactivation is blocked by active facilities or warehouses, or active memberships holding scoped role assignments in the legal entity, with 409 `PLATFORM_STRUCTURE_IN_USE`; open documents still return 409 `PLATFORM_SCOPE_IN_USE`.
- Deactivating legal entity, facility, warehouse, or storage location is blocked by open documents with 409 `PLATFORM_SCOPE_IN_USE`.
- `fields["documents"]` lists distinct sorted `Module:Type:Number`; blank number uses document id.
- Inventory blocks: in-transit transfers, pending adjustments, cycle counts, active reservations, non-zero balances.
- Procurement blocks: draft/submitted requisitions, open orders, open goods receipts, draft returns.
- Manufacturing blocks: open orders not completed, closed, cancelled; open material plans.
- Sales blocks: orders not completed, cancelled, rejected; open delivery requests, draft returns, unposted invoice requests.
- Accounting blocks: draft journals, draft invoices, notes, payments, receipts; open bank statements.
- Quality blocks: pending/in-progress inspections, open nonconformances, open corrective actions.
- Posted, completed, closed, cancelled, rejected history does not block. Open fiscal period alone does not block.
- Facility creation needs legal entity in tenant, valid address; duplicate code returns `PLATFORM_CODE_CONFLICT`. Facility deactivation is blocked while active warehouses reference it with 409 `PLATFORM_STRUCTURE_IN_USE`.
- Warehouse creation needs active facility of same legal entity else `PLATFORM_HIERARCHY_INVALID`, and structure permission at legal entity or facility.
- Warehouse creation stores warehouse and default location `<code>-DEFAULT`, `Default`, `IsDefault=true` in one transaction.
- Warehouse patch accepts optional `facilityId`; explicit null clears the facility and is recorded in audit, while a non-null facility must be active and belong to the same tenant and legal entity else `PLATFORM_HIERARCHY_INVALID`.
- Storage-location creation needs active warehouse, warehouse permission; duplicate code returns `PLATFORM_CODE_CONFLICT`; new locations have `IsDefault=false`.
- Default location cannot deactivate while warehouse active else `PLATFORM_DEFAULT_LOCATION_REQUIRED`.
- Warehouse deactivation is blocked by active non-default storage locations with 409 `PLATFORM_STRUCTURE_IN_USE`; the default location deactivates with the warehouse, and open documents still return 409 `PLATFORM_SCOPE_IN_USE`.
- Warehouse reactivation restores default location; if missing, creates `<code>-DEFAULT`.
- Department creation needs legal entity in tenant; optional facility must belong to it else `PLATFORM_HIERARCHY_INVALID`.
- Department management needs structure permission at legal entity or facility else `PLATFORM_SCOPE_FORBIDDEN`; codes are unique per legal entity; cost center normalizes on create and patch. Department patch accepts optional `facilityId`; explicit null clears it and is recorded in audit, while a non-null facility must belong to the same tenant and legal entity else `PLATFORM_HIERARCHY_INVALID`.
- Department deactivation has no open-document guard; needs `If-Match`, sets `inactive`, audits, and is idempotent with the current ETag.
- Created, updated, deactivated, reactivated nodes publish `OrganizationStructureChanged` with node type, parent, legal entity, change type, effective time.
- Structure mutations audit in state-change transaction, including cleared nullable parent values.

### Identity, sessions, and MFA

- Email trims/lowercases; 3-254 chars, one `@`, no spaces. Password 12-256 chars; invitation acceptance rejects weak passwords with `PLATFORM_SETTING_VALUE_INVALID` and password reset confirmation rejects them with 422 `PLATFORM_PASSWORD_POLICY_INVALID` and `fields`. Argon2id: 65536 KiB, 3 iterations, parallelism 4, 16-byte salt, 32-byte hash.
- TOTP enrollment: 20-byte Base32 secret, `otpauth://` URI; SHA1, six digits, 30 seconds, issuer `ManufacturingWorks`.
- Code: six digits; matches 30-second step ±1; exceeds `LastTotpStep`.
- Enrollment/confirmation after confirmation returns 409 `PLATFORM_MFA_ALREADY_ENROLLED`; confirmation before enrollment returns 409 `PLATFORM_MFA_NOT_ENROLLED`; bad/replayed code returns `PLATFORM_MFA_INVALID`.
- `platform.user.manage` resets TOTP (secret, confirmation, last step), revokes user sessions.
- Sign-in needs email and password; unknown/inactive user or wrong password returns 401 `PLATFORM_CREDENTIALS_INVALID`.
- Five failed password/MFA attempts in 15 minutes lock 15 minutes with 401 `PLATFORM_AUTHENTICATION_LOCKED`; success clears failures.
- `mfaPolicy=required` needs confirmed TOTP else 401 `PLATFORM_MFA_REQUIRED` (no failure counted). Invalid/replayed code returns 401 `PLATFORM_MFA_INVALID`, counts.
- Tenant sign-in needs active membership and tenant; multiple without tenant returns 409 `PLATFORM_MEMBERSHIP_SELECTION_REQUIRED`.
- Tenant id without active membership returns `PLATFORM_RESOURCE_NOT_FOUND`; valid tenant binds that membership.
- Platform scope without platform role returns `PLATFORM_SCOPE_FORBIDDEN`; no membership/platform role returns `PLATFORM_CREDENTIALS_INVALID`.
- Platform sessions: scope `platform`, null tenant/membership. Tenant sessions: scope `tenant`, one tenant/membership.
- Tenant settings set access, refresh, idle limits; defaults 15 minutes, 8 hours, 30 minutes.
- Access tokens are JWTs with user, scope, session, optional tenant/membership, permissions. Refresh tokens are random 64-byte values stored as SHA-256.
- Missing session returns 401 `PLATFORM_SESSION_EXPIRED`. Revoked session, inactive user/tenant, suspended membership, mismatch returns 401 `PLATFORM_SESSION_REVOKED`.
- Stored/policy expiry returns 401 `PLATFORM_SESSION_EXPIRED`; valid request updates activity, idle expiry.
- Refresh rotates refresh hash, issues token with current roles, applies tenant policy.
- Unknown/expired refresh returns `PLATFORM_SESSION_EXPIRED`; revoked session returns `PLATFORM_SESSION_REVOKED`.
- Sign-out sets `RevokedAt`; read returns `PLATFORM_SESSION_REVOKED` after revocation, `PLATFORM_SESSION_EXPIRED` after expiry.
- User deactivation revokes active sessions, publishes `UserDeactivated` with revoked session ids, and is rejected with 409 `PLATFORM_LAST_ADMIN` when it would remove the tenant's last active administrator.
- Reactivation audits, issues no session. Update changes email or sets `unlock=true` to clear failures; duplicate email returns 409 `PLATFORM_USER_EXISTS`.
- `POST /api/v1/users/{userId}/unlock` needs `platform.user.manage` at tenant scope and target membership in tenant; clears `FailedAttempts`, `LockedUntil`, and `LastFailedAttemptAt`, audits `user.unlocked`, and returns the current user view idempotently.
- Membership and user views expose `failedAttempts` and `lockedUntil`; user management needs `platform.user.manage` at tenant scope, target membership in tenant.
- Password reset request requires a non-empty email, normalizes it, and always returns 202 with no body; unknown or inactive accounts create no token and send no mail.
- Password reset tokens are 32 random bytes encoded base64url, stored as SHA-256 hex, expire one hour after creation, and record the optional requesting IP; issuing a new token marks any prior unconsumed tokens consumed.
- Password reset confirm normalizes email, requires the active user and a matching unconsumed unexpired token, and validates the password with the shared 12-256 character policy. Invalid, expired, or reused tokens return 400 `PLATFORM_PASSWORD_RESET_INVALID`; weak passwords return 422 `PLATFORM_PASSWORD_POLICY_INVALID` with `fields`. Success consumes the token, replaces the Argon2id hash, revokes all active sessions, audits `password.reset`, and returns 204.
- `SmtpPasswordResetMailer` sends the one-time token using the `Email` settings. When mail is not configured it logs the token and still returns 202; mail transport failures are logged and never fail the request.
- `GET /api/v1/sessions` returns the caller's sessions cursor-paginated by id with `id`, `userId`, `tenantId`, `scope`, `issuedAt`, `lastActivityAt`, `accessExpiresAt`, `refreshExpiresAt`, and `revokedAt`, never token material. `DELETE /api/v1/sessions/{sessionId}` revokes one owned session, audits `session.revoked`, and returns 204.
- Admin `GET /api/v1/users/{userId}/sessions`, `DELETE /api/v1/users/{userId}/sessions/{sessionId}`, and `POST /api/v1/users/{userId}/sessions/revoke-all` need `platform.user.manage` at tenant scope and target membership in that tenant; missing or cross-tenant targets return 404. Session lists use the same view and pagination; revocations set `RevokedAt` immediately so access and refresh reject with `PLATFORM_SESSION_REVOKED`. Admin actions audit `user.sessions_viewed`, `session.revoked`, and `user.sessions_revoked`.
- OIDC needs authority, client id, redirect URI, web base URL else login returns 422 `PLATFORM_SETTING_VALUE_INVALID`.
- Discovery caches one hour; login redirects with code flow, `openid email profile`, state, nonce, optional tenant.
- OIDC cookies: HTTP-only, secure on HTTPS, SameSite Lax, 10 minutes, path `/api/v1/auth/oidc`.
- Callback needs matching state and error-free code; failure redirects to web sign-in with `error=OIDC_FAILED`.
- ID token validates provider JWKS signature, issuer, client audience, lifetime with two-minute skew, nonce, subject, email, verified email when present.
- OIDC links provider issuer/subject; inactive linked user is rejected. Otherwise find user by lowercase email or create active user with random password.
- Callback stores two-minute single-use bridge code with user, optional tenant, selection flag; picks requested tenant, sole active membership, or marks selection required.
- Exchange rejects missing/consumed/expired code with 401 `PLATFORM_CREDENTIALS_INVALID`; ambiguity returns 409 `PLATFORM_MEMBERSHIP_SELECTION_REQUIRED`.
- Exchange tenant without active membership returns `PLATFORM_RESOURCE_NOT_FOUND`; no membership/platform role returns `PLATFORM_CREDENTIALS_INVALID`. Exchange consumes code atomically, issues session.

### Mailer configuration

- Platform mailers use `Email` configuration keys `SmtpHost`, `SmtpPort` (port 587 enables TLS), `SmtpUsername`, `SmtpPassword`, `FromAddress`, `FromName`, and `WebBaseUrl`; mail is enabled only when host, from address, and web base URL are present.
- Invitation mail sends the acceptance link and reports `emailSent`; password reset mail sends the one-time token. A disabled mailer logs the password reset token without failing the 202 request, while mail transport failures are logged without failing the request.

### Invitations, memberships, and users

- Invitation creation needs `platform.user.manage` at tenant scope only.
- Existing membership email returns 409 `PLATFORM_MEMBERSHIP_EXISTS`; creating an invitation revokes any live pending invitations for the same email in the tenant (`RevokedAt`, audited `invitation.revoked`) before storing the replacement.
- Token: random 32-byte URL-safe; SHA-256 hash stored, constant-time compare; expires after seven days.
- Create returns token once, `emailSent`. Email needs SMTP host, from address, web base URL; link holds invitation id, token.
- Email failure keeps invitation, reports `emailSent=false`; list returns invitations with computed status, never tokens, and accepts optional `status` filter `pending`, `revoked`, `consumed`, `expired`, or `all`.
- Revoke `POST /api/v1/invitations/{invitationId:guid}/revoke` needs `platform.user.manage` at tenant scope; consumed returns 409 `PLATFORM_INVITATION_CONSUMED`; revokes an unconsumed invitation, audits `invitation.revoked`, and returns the invitation view; repeat returns the same revoked view.
- Acceptance is anonymous; wrong token returns 401 `PLATFORM_CREDENTIALS_INVALID`, consumed 409 `PLATFORM_INVITATION_CONSUMED`, revoked 409 `PLATFORM_INVITATION_REVOKED`, expired 409 `PLATFORM_INVITATION_EXPIRED` with no membership.
- Existing membership email returns `PLATFORM_MEMBERSHIP_EXISTS`; existing nonmember user returns `PLATFORM_USER_EXISTS`.
- Acceptance creates active user, zero-role active membership, sets `ConsumedAt`, audits `invitation.accepted`.
- Membership creation needs `platform.user.manage`, `platform.role.assign` at tenant scope, active user, one tenant role; stores tenant assignment, publishes `RoleAssignmentChanged`, audits.
- Suspension needs `platform.user.manage`, sets `suspended`, revokes sessions, publishes `MembershipSuspended`, audits, and is rejected with 409 `PLATFORM_LAST_ADMIN` when it would remove the tenant's last active administrator.
- Own membership or platform-scope user membership returns 409 `PLATFORM_MEMBERSHIP_PROTECTED`.
- Reactivation sets `active`, audits, publishes no event, keeps sessions revoked; repeat returns current view.

### Roles, permissions, and authorization

- Catalog is fixed with `catalogVersion` `24.2`. `POST /api/v1/permissions` returns 409 `PLATFORM_PERMISSION_CATALOG_READ_ONLY`.
- Permission key is `<resource>.<action>`, kebab-case resource and lowercase action. Tenants assign roles and cannot define permissions.
- Platform permissions include `platform.tenant.provision`, `platform.tenant.read`, `platform.structure.manage`, `platform.user.manage`, `platform.role.assign`, `platform.role.read`.
- Platform permissions also include `platform.audit.read`, `platform.series.manage`, `platform.approval.configure`, `platform.settings.manage`, `platform.integration.manage`.
- Catalog includes `procurement.match.override`, `procurement.requisition.approve`, `sales.credit.override`, `sales.discount.override`, and `accounting.tax.submit`; the accountant and controller roles include tax submission.
- Roles include `platform-operator`, `tenant-admin`, `viewer`, `procurement-buyer`, `procurement-manager`, `production-planner`, `shop-floor`, `quality-inspector`.
- More roles include `quality-manager`, `sales-representative`, `sales-manager`, `accountant`, `controller`.
- `platform-operator` is platform role; tenant assignment returns `PLATFORM_SCOPE_FORBIDDEN`. Unknown role returns `PLATFORM_ROLE_UNKNOWN`.
- Catalog reads need `platform.role.assign` at tenant scope or a platform session.
- Assignment needs membership or user id, role, scope. Missing ids return `PLATFORM_MEMBERSHIP_REQUIRED`; missing membership returns `PLATFORM_RESOURCE_NOT_FOUND`.
- Scopes are `tenant`, `organization`, `legal_entity`, `facility`, `warehouse`; missing non-tenant scope id returns `PLATFORM_SETTING_VALUE_INVALID`.
- Target must exist in tenant; caller must hold `platform.role.assign` at target scope else `PLATFORM_SCOPE_FORBIDDEN`.
- Duplicate membership, role, scope type, scope id returns 409 `PLATFORM_ROLE_ASSIGNMENT_EXISTS`. `EffectiveFrom` defaults now; future assignments grant nothing early.
- Create and delete publish `RoleAssignmentChanged` (`created` or `deleted`) and audit; delete needs permission at assignment scope.
- Deleting, suspending, or deactivating the last active administrator (assignment granting `platform.role.assign` or `tenant-admin` membership) returns 409 `PLATFORM_LAST_ADMIN`; deleting an assignment on a suspended membership or inactive user does not count as active administration.
- Unknown permission returns 400 `PLATFORM_PERMISSION_UNKNOWN`. Evaluation loads session membership or platform assignments with `EffectiveFrom` ≤ now.
- Evaluation resolves chain through organization, legal entity, facility, warehouse, storage location. Missing or foreign scope returns not permitted with `PLATFORM_RESOURCE_NOT_FOUND`.
- Assignment covers target when scope is in chain; deepest covering granting assignment decides. Denial with a covering assignment returns `PLATFORM_ACCESS_DENIED` and nearest scope; without one, deciding scope is null.
- `EvaluateForUser` uses one membership's effective assignments. `EvaluateCovering` needs one assignment covering all legal entities; empty list returns `PLATFORM_SETTING_VALUE_INVALID`.
- `IScopeAuthorizer.DemandScope` returns 403 `PLATFORM_PERMISSION_DENIED` for no granting assignment, 404 for missing scope, 403 `PLATFORM_SCOPE_FORBIDDEN` for uncovered scope.
- `POST /api/v1/authorization/check` needs permission, scope type, scope id, optional `userId`; returns `permitted`, `decidingScopeType`, `decidingScopeId`, `reasonCode`.
- Omitting `userId` or naming caller evaluates caller. Another user needs `platform.role.read` at requested scope and membership in caller tenant.
- Unknown target membership returns `PLATFORM_RESOURCE_NOT_FOUND`. Scope types are `tenant`, `organization`, `legal_entity`, `facility`, `warehouse`, `storage_location`.

### Document series and numbering

- Management needs `platform.series.manage` at legal entity; creation needs active legal entity, module 1-48 chars, type 1-64 chars, year at or after legal-entity current year.
- Duplicate key returns 409 `PLATFORM_DOCUMENT_SERIES_DUPLICATE`; prefix 1-8 uppercase ASCII letters/digits, invalid returns `PLATFORM_DOCUMENT_SERIES_PREFIX_INVALID`.
- Create/patch publish `DocumentSeriesConfigured`, audit in state-change transaction; patch needs `If-Match`, invalid version returns `PLATFORM_CONCURRENCY_CONFLICT`.
- Prefix change with `NextNumber` above 1 returns 409 `PLATFORM_DOCUMENT_SERIES_IN_USE`.
- `NextNumber`: 1-99999999; above returns `PLATFORM_DOCUMENT_SERIES_EXHAUSTED`, below current after allocation returns `PLATFORM_DOCUMENT_SERIES_IN_USE`; no-op returns current.
- Provisioning/legal-entity creation creates default current-year series for Inventory, Procurement, Sales, Manufacturing, Accounting, Quality.
- Accounting series `journal_entry`, `supplier_invoice`, `customer_invoice`, `payment`, `receipt`, `customer_credit_note`, `supplier_credit_note`, `supplier_debit_note`, `tax_invoice` are financial. Default prefixes include `FKT` for `tax_invoice`.
- Allocation resolves legal-entity time zone, year; missing year copies latest prior year with `NextNumber=1`, conflict-safe insert; no prior returns `PLATFORM_DOCUMENT_SERIES_MISSING`.
- Allocation increments `NextNumber` under row lock in caller/own transaction, returns sequence; caller rollback releases it.
- Sequence above 99999999 returns `PLATFORM_DOCUMENT_SERIES_EXHAUSTED`; format `{Prefix}-{Year:D4}-{Sequence:D8}`.

### Approval configuration and workflow

- Configuration needs `platform.approval.configure` at active legal entity. Invalid document type, negative/finer-than-four-decimal amount, missing effective date returns `WORKFLOW_APPROVAL_CONFIGURATION_INVALID`.
- Single-step rule needs exactly one tenant catalog role; missing, multiple, mismatched, platform, unknown roles return `WORKFLOW_APPROVAL_CONFIGURATION_INVALID`.
- With `segregationRequired=true`, caller's effective roles must exclude approver role else 403 `WORKFLOW_SELF_APPROVAL_FORBIDDEN`.
- Saving deactivates prior active rows for tenant/legal entity/type, publishes `ApprovalConfigurationChanged`, audits in transaction; unique race returns 409 `PLATFORM_CONCURRENCY_CONFLICT`.
- Band needs 1-5 ordered tenant roles, non-negative four-decimal minimum, effective date; duplicate key returns `WORKFLOW_APPROVAL_CONFIGURATION_INVALID`.
- Band creation stores ordered steps, publishes `ApprovalBandChanged`, audits in transaction.
- `Decide` rounds amount; highest band by `MinAmount`, effective date, creation time wins over single-step rule.
- Band filter: `EffectiveFrom` ≤ date and `MinAmount` ≤ amount; returns `RequiresApproval=true`, threshold `MinAmount`, ordered roles.
- Otherwise latest single-step rule with `EffectiveFrom` ≤ date applies by effective date, creation time. Approval needs rounded amount ≥ threshold. No config returns false, threshold zero.
- `Open` opens only when approval required or band applies; `OpenRequired` returns `WORKFLOW_APPROVAL_CONFIGURATION_INVALID` when none opens.
- Instance needs non-empty legal entity, non-negative rounded amount, three-letter uppercase currency; invalid returns `PLATFORM_SETTING_VALUE_INVALID`/`WORKFLOW_APPROVAL_CONFIGURATION_INVALID`.
- Instance numbers increment per tenant, document type, document id under advisory lock.
- Band instance creates pending ordered steps, `CurrentStepOrder=1`, requester session user; single-step starts pending, `TotalSteps=1`, no step rows.
- Decision locks instance; non-pending returns 409 `WORKFLOW_APPROVAL_INSTANCE_NOT_PENDING`; requester on own instance returns 403 `WORKFLOW_SELF_APPROVAL_FORBIDDEN`.
- Rejection needs reason 1-512 chars else `PLATFORM_SETTING_VALUE_INVALID`.
- Band decision targets first pending step; same user cannot decide two approved steps else `WORKFLOW_SELF_APPROVAL_FORBIDDEN`.
- Decider needs step role at tenant/organization/legal entity scope else 403 `PLATFORM_PERMISSION_DENIED`.
- Rejected step rejects instance; final approved step approves; intermediate approval advances `CurrentStepOrder`, keeps pending.
- Single-step needs configured approver role at tenant/organization/legal entity scope; without config, only `stock_adjustment`, `cycle_count`, `purchase_requisition` valid.
- Without config, `purchase_requisition` needs `procurement.requisition.approve` at legal entity; the other two need `inventory.adjust.approve`. Other types return `WORKFLOW_APPROVAL_CONFIGURATION_INVALID`.
- Decisions store decider, reason, time, version, audit `platform.approval.approve` or `platform.approval.reject` in transaction.
- `Get` returns tenant instance with steps for module callers. `RequiresSegregation` returns active config flag for legal entity, type, date. Inbox detail and decision endpoints use the visibility rule below.
- `ApprovalInstanceSnapshot` includes `version`. `Approve` and `Reject` accept an optional expected version; a mismatch under the row lock returns 409 `PLATFORM_CONCURRENCY_CONFLICT` with the current `version` field.
- `GET /api/v1/approval-instances` is tenant scoped and returns approval instances newest first (`CreatedAt` desc, id desc), with optional filters `status` (`pending`, `approved`, `rejected`), `documentType`, `legalEntityId`, `documentId`. Unknown status or invalid UUID returns `PLATFORM_SETTING_VALUE_INVALID`; invalid document type returns `WORKFLOW_APPROVAL_CONFIGURATION_INVALID`; limits follow the shared 1-200 page ceiling; cursor encodes created timestamp and id, invalid cursor returns `PLATFORM_CURSOR_INVALID`.
- Approval-inbox visibility includes instances requested by the caller and instances whose legal entity is covered by the caller's active role assignment matching a step approver role or a configured approver role for the document type. Config-less `purchase_requisition` needs `procurement.requisition.approve` at the legal entity; config-less `stock_adjustment` and `cycle_count` need `inventory.adjust.approve`. Other instances are omitted from list and detail. The legality check for approval decisions still applies the exact pending, self-approval, step-role, and fallback rules.
- `GET /api/v1/approval-instances/{instanceId}` returns a visible instance with steps and `ETag`; missing, foreign-tenant, or non-visible returns 404 `PLATFORM_RESOURCE_NOT_FOUND`.
- `POST /api/v1/approval-instances/{instanceId}/approve` accepts optional `{reason}`; `POST /api/v1/approval-instances/{instanceId}/reject` requires `{reason}` 1-512 chars else 400 `PLATFORM_SETTING_VALUE_INVALID`. Both need `If-Match` for the current instance version (428 `PLATFORM_PRECONDITION_REQUIRED` when missing, 409 `PLATFORM_CONCURRENCY_CONFLICT` when stale), apply the existing pending/self-approval/step-role/fallback rules, write the existing approval audit action, return the updated instance with `ETag`, and reject non-visible instances as 404.

### Tenant settings

- Read and patch need `platform.settings.manage` at tenant scope. Fields: `mfaPolicy` (`optional` or `required`), IANA `defaultTimeZone`, `accessTokenMinutes` 1-1440, `refreshTokenHours` 1-720, `idleTimeoutMinutes` 1-10080, `auditRetentionYears` 1-30 (default 10).
- `attachmentMimeAllowlist` holds at most 20 unique lowercase types matching `^[a-z]+/[a-z0-9.+-]+$`. Invalid values return `PLATFORM_SETTING_VALUE_INVALID`; unknown JSON fields return 400 `PLATFORM_SETTING_UNKNOWN`.
- Patch needs `If-Match`; no-op returns current without audit or event.
- Change increments version once, writes one audit and one `TenantSettingsChanged` per changed key with previous and new values, actor, timestamp, event id.
- MFA applies at next sign-in. Shortened limits expire existing sessions on next request with `PLATFORM_SESSION_EXPIRED`; longer limits do not extend stored expiry.

### Attachments

- Upload is `multipart/form-data`: non-empty file, entity type 1-64 chars, UUID entity id; invalid returns 422 `PLATFORM_ATTACHMENT_INVALID`.
- Tenant session needs `platform.settings.manage` at tenant scope; platform session needs `platform.tenant.provision`, existing tenant `tenantId` form value; mismatch returns `PLATFORM_RESOURCE_NOT_FOUND`.
- Max size 26,214,400 bytes; larger returns 413 `PLATFORM_ATTACHMENT_TOO_LARGE` without metadata.
- Entity resolves via `IAttachmentEntityValidator`; unsupported/missing returns `PLATFORM_ATTACHMENT_INVALID`; built-in supports `tenant`, `organization`, `legal_entity`, `facility`, `warehouse`, `storage_location`.
- Allowlist from settings or defaults `application/pdf`, `image/png`, `image/jpeg`; sniff PNG/JPEG/PDF magic bytes; sniffed type overrides declared.
- Unsniffed bytes declaring PNG/JPEG/PDF, or type outside allowlist, returns 415 `PLATFORM_ATTACHMENT_TYPE_NOT_ALLOWED`.
- Store under `Storage:AttachmentRoot` key `{tenantId:N}/{attachmentId:N}`; outside Development missing root fails startup, Development uses temp fallback.
- Failure removes content and metadata; metadata stores basename ≤255, type, size, lowercase SHA-256, uploader, time; upload audits `created`, entity `Attachment`.
- List needs entity type/id, resolves owning scope, demands `platform.settings.manage`; missing entity returns `PLATFORM_RESOURCE_NOT_FOUND`.
- Metadata/content reads enforce owning scope; cross-tenant or missing content returns `PLATFORM_RESOURCE_NOT_FOUND`; download returns type, filename, range support.
- `IAttachmentDirectory.Get` returns tenant-scoped attachment snapshot.
- `DELETE /attachments/{attachmentId}` requires `platform.settings.manage` at the owning scope (or `platform.tenant.provision` for a platform session), returns 404 for cross-tenant or missing attachments, and deletes only while the owning document is `draft`; platform entities and non-draft documents return 409 `PLATFORM_ATTACHMENT_NOT_DRAFT`.
- Draft attachment deletion removes metadata and content, writes a `deleted` audit record with the attachment snapshot before deletion, returns 204, and logs content-removal failures after the metadata transaction commits.
- `IAttachmentEntityValidator.ResolveAsync` reports `CanDelete` only for draft `accounting.journal_entry`, `accounting.supplier_invoice`, `accounting.customer_invoice`, `procurement.purchase_order`, `procurement.purchase_return`, `sales.quotation`, `sales.order`, `sales.return`, and `manufacturing.production_order` records.

### Bulk imports

- Bulk-import endpoints require a tenant session; platform sessions return 403 `PLATFORM_SCOPE_FORBIDDEN`. Each handler names a permission demanded at tenant scope; unknown kinds return 404 `PLATFORM_IMPORT_KIND_UNKNOWN`.
- CSV arrives as raw `text/csv`, `application/csv`, or `text/plain` UTF-8 body, or as `multipart/form-data` with a `file` field or first file. Input is strict UTF-8; a leading BOM is stripped. Header names match handler columns case-insensitively, with no duplicates, unknown columns, or missing required columns; malformed rows return 422 `PLATFORM_IMPORT_FILE_INVALID`.
- Limits default to `Import:MaxBytes` 10 MiB and `Import:MaxRows` 20,000 rows. Oversized input returns 413 `PLATFORM_IMPORT_TOO_LARGE`; excess rows return 422 `PLATFORM_IMPORT_ROW_LIMIT`.
- Row numbers are CSV record numbers with the header on row 1; completely empty lines are skipped. Each handler returns `ImportIssue(rowNumber, field, code, message)` rows sorted by row, field, and code; preview stores the payload and issues without importing records.
- Optional `legalEntityId` query UUID is stored on preview and passed in `ImportContext`; handlers use it for entity-scoped validation where relevant.
- Preview returns 201 with `jobId`, counts, and issues. `GET /imports/{jobId}` returns the stored job; reading a job requires the handler's permission when the kind is still registered.
- Commit needs `Idempotency-Key` and reparses the stored payload. Validation issues set the job `failed`, store counts/issues, and return 422 `PLATFORM_IMPORT_VALIDATION_FAILED`.
- A valid commit session reserves the key by claiming a non-committed, unclaimed job into `committing`; a concurrent claim returns 409 `PLATFORM_IMPORT_IN_PROGRESS`, and a key already claimed by another job returns 409 `PLATFORM_IMPORT_IDEMPOTENCY_KEY_REUSED` before the handler runs.
- Handler failure or cancellation releases the claim, stores the failure issue when available, marks the job `failed`, and rethrows. Success updates counts, sets `committed` with `committedAt`, and appends an `import.committed` tenant audit record in the same Platform transaction.
- Replaying commit with the same key against a committed job returns the stored commit response; another key against a committed job returns 409 `PLATFORM_IMPORT_ALREADY_COMMITTED`. Handler-side audits and outbox events remain the owning module's responsibility.

### Tenant export archive

- `GET /api/v1/tenant-exports/archive` returns `application/zip` with `Content-Disposition: attachment; filename="tenant-export-{tenantId:N}-{yyyyMMdd-HHmmss}.zip"` and requires `platform.tenant.export`.
- Tenant sessions without platform scope export only their own tenant and a different `tenantId` query returns `PLATFORM_RESOURCE_NOT_FOUND`; platform sessions must supply a valid `tenantId` query and unknown tenants return `PLATFORM_RESOURCE_NOT_FOUND`.
- Module contributors write every tenant-scoped table to `{module}/{table}.ndjson`, one JSON object per row. Global reporting definitions may use responders explicitly without a tenant parameter; all other queries receive `@tenantId`.
- Columns `password_hash`, `totp_secret`, `token_hash`, `code_hash`, `refresh_token_hash`, `key_hash`, `secret`, `credentials_protected`, and `callback_secret_protected` are removed from exported rows. Credential, session, idempotency, outbox, lease, inbox, and provisioning-mark tables are excluded and listed in `manifest.json`.
- Attachment metadata is exported with tables and stored content is written under `platform/attachment-files/{attachmentId:N}/{filename}`; missing or unreadable files add a warning to the manifest instead of failing the export.
- `manifest.json` records `schema` (`manufacturingworks.tenant-export.v1`), `exportId`, `tenantId`, `exportedAt`, table/entry encoding, redacted columns, excluded tables, sorted entries, and warnings.
- The archive is built before the response starts and completed before the `tenant.exported` audit record is written with the export id, format, and module list; a failed build leaves no audit record and returns the standard rejection response.

### Audit and retention

- Query/export need `platform.audit.read`; platform operator supplies `tenantId`, tenant session uses own tenant.
- Tenant assignments see all tenant records; organization/legal-entity/facility/warehouse assignments expand to covered records and `LegalEntityId` values.
- Filters: `actorUserId`, exact `entityType`, `entityId`, exact `correlationId`, inclusive `from`, `to`; `from` after `to` returns `PLATFORM_AUDIT_RANGE_INVALID`.
- Limit 1-200, default 50 else `PLATFORM_PAGE_SIZE_EXCEEDED`; order `OccurredAt` desc, id desc; cursor encodes both.
- Responses include before/after JSON, actor email, legal-entity code/name, actor text when known.
- Export CSV is UTF-8 with BOM, newest first, quoted cells, leading apostrophe for values starting `=`, `+`, `@`.
- Counts above `Platform:AuditExportMaxRows` (default 100000) return `PLATFORM_AUDIT_EXPORT_LIMIT` with `rowCount`, `maxRows`.
- Export ends with `row_count,<count>` and `sha256,<hex>` over prior bytes.
- No update/delete endpoint; retention runs startup and daily, deletes records older than each tenant's `auditRetentionYears` (default 10) in batches of 5000.
- `legalHold=true` legal entities are never purged; each batch writes one summary per tenant: `audit.retention.purge`, actor `system:audit-retention`, after `{purgedCount, cutoff}` using that tenant's cutoff.

### Service accounts and API keys

- All service-account and API-key endpoints require `platform.integration.manage` at tenant scope; missing or foreign records answer 404 `PLATFORM_SERVICE_ACCOUNT_NOT_FOUND` or `PLATFORM_API_KEY_NOT_FOUND`.
- Creation requires a name 1–120 characters and optional description ≤500 characters. Names trim; empty names reject 400 `PLATFORM_SERVICE_ACCOUNT_NAME_INVALID` or `PLATFORM_API_KEY_NAME_INVALID`.
- Permissions are distinct entries from the tenant-grantable catalog (permissions granted by tenant roles, excluding platform-operator-only permissions), sorted; any blank, unknown, or platform-only permission rejects 422 `PLATFORM_SERVICE_ACCOUNT_PERMISSION_INVALID` with `fields.permissions`. An empty permission set is allowed.
- `allLegalEntities=true` requires an empty `legalEntityIds`; `allLegalEntities=false` requires a non-empty set of distinct legal entities belonging to the tenant. Invalid combinations or foreign ids reject 422 `PLATFORM_SERVICE_ACCOUNT_LEGAL_ENTITY_INVALID`. Creating with legal entity ids and omitted `allLegalEntities` infers `false`; patching with non-empty ids and omitted `allLegalEntities` also infers `false`. Setting `allLegalEntities=true` clears stored ids.
- `allowedIpRanges` accepts trimmed IPv4/IPv6 addresses or CIDR ranges with prefix `0–32` for IPv4 and `0–128` for IPv6; entries dedupe and sort; invalid entries reject 422 `PLATFORM_SERVICE_ACCOUNT_IP_RANGE_INVALID`. An empty list disables IP filtering. Matching compares the request remote address by prefix family, mapping IPv4-mapped IPv6 addresses to IPv4.
- Limits: 20 service accounts per tenant (counting revoked) and 10 active keys per account (unrevoked and unexpired) return 409 `PLATFORM_SERVICE_ACCOUNT_LIMIT_REACHED` and `PLATFORM_API_KEY_LIMIT_REACHED`. Creation and rotation take per-tenant/per-account advisory locks so concurrent requests cannot exceed limits.
- Account create, update, and revoke increment version, audit `service-account.created`, `service-account.updated`, or `service-account.revoked` with `TenancySupport.AuditAsync`, and return `ETag`. Patch requires `If-Match`, treats omitted fields as unchanged, can clear `description` with explicit null, and returns the current row without a version bump on a no-op. Revoke requires `If-Match`, marks the account `revoked`, revokes every unrevoked key with a version increment, and is idempotent when already revoked.
- Key creation accepts a name and optional future `expiresAt`; past or present expiry rejects 422 `PLATFORM_API_KEY_EXPIRES_AT_INVALID`. A key may not be created for a revoked account (409 `PLATFORM_SERVICE_ACCOUNT_REVOKED`).
- A generated key has id `{keyId}`, prefix `mwk_{keyId:N}`, random URL-safe secret, token `{prefix}.{secret}`, and stored SHA-256 secret hash. Create and rotate return `key`, `secret`, and `token` exactly once; list views return key metadata and `keyPrefix` only. Key metadata carries version and `ETag`; list pagination uses the shared cursor contract.
- Key revoke requires `If-Match`, sets `RevokedAt`, increments version, audits `api-key.revoked`, and returns the current key for repeated revocation. Rotation requires `If-Match` on the old key, only accepts an active unexpired key, revokes it, creates a replacement with the same name and expiry, audits both mutations, and returns 200 with the replacement's `key`, `secret`, `token`, and `replacedKeyId`; revoked or expired keys reject 409 `PLATFORM_API_KEY_INACTIVE`.
- API key authentication runs between `UseAuthentication` and `UseAuthorization`. `Authorization: Bearer mwk_...` takes precedence; otherwise `X-API-Key` is used when no JWT principal is authenticated. Malformed tokens, hash mismatches, missing/foreign records, revoked accounts, or inactive tenants reject 401 `PLATFORM_API_KEY_INVALID`; revoked keys reject 401 `PLATFORM_API_KEY_REVOKED`; expired keys reject 401 `PLATFORM_API_KEY_EXPIRED`.
- An allowlist miss rejects 403 `PLATFORM_API_KEY_IP_FORBIDDEN`. A fixed one-minute per-key window permits `RateLimit:ApiKeyPermitLimitPerMinute` requests (default 120); excess rejects 429 `PLATFORM_API_KEY_RATE_LIMITED` with `Retry-After` seconds.
- Successful API-key authentication produces a principal with `sub` and `sa` equal to the service account id, `tenant`, `scope=tenant`, one `perm` per account permission, and one `le` per allowed legal entity when `allLegalEntities=false`. API-key principals are not JWT sessions and carry no `sid` or membership.
- After the response, middleware best-effort updates the key's `LastUsedAt` and inserts one `IntegrationRequestLog` with tenant, key, service account, method, path, status code, and occurrence time; logging failures do not fail the request. Invalid, forbidden, or rate-limited authentication attempts do not log usage.
- Permission evaluation for service-account sessions reads account permissions directly and does not load role assignments. Tenant-scope checks are allowed; restricted accounts are denied on organization scope and on any legal entity, facility, warehouse, or storage location whose resolved legal entity is outside the allowed set. `AllowedLegalEntityIds` intersects candidate tenant entities with the account restriction. Existing user-session evaluation is unchanged.

### External references

- All `/api/v1/integration/external-references` endpoints require `platform.integration.manage` at tenant scope; missing or foreign records answer 404 `PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_NOT_FOUND`.
- Mapping fields trim: `module` 1-64, `entityType` 1-128, `entityId` non-empty UUID, `externalSystem` 1-128, `externalId` 1-256. Invalid input returns 400 `PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID` with `fields`.
- The mapping key is `(TenantId, Module, EntityType, ExternalSystem, ExternalId)` with a unique index. Upsert takes an advisory lock on that key, creates version 1 when absent, updates `EntityId` and increments `Version`/`UpdatedAt` when the mapped entity differs, and returns the existing row without a version bump when unchanged. Successful responses carry `ETag`; POST upsert answers 200 with the mapping view.
- List is cursor-paginated by id and filters by `module`, `entityType`, `entityId`, `externalSystem`, and `externalId`. Get by id returns one tenant-scoped mapping and `ETag`.
- Resolve requires `externalSystem`, `entityType`, and `externalId`, with optional `module`; zero matches return 404, multiple matches without module return 409 `PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_AMBIGUOUS`, and success returns the mapping with `ETag`.
- Mutations audit `integration.external-reference.created` and `integration.external-reference.updated` with before/after payloads. `IExternalReferenceRegistry.UpsertAsync(tenantId, module, entityType, entityId, externalSystem, externalId, cancellationToken)` exposes the same idempotent upsert to modules without HTTP and returns an `ExternalReferenceSnapshot`; when called outside an HTTP request it records an audit row with actor `integration`. `FindAsync(tenantId, module, entityType, externalSystem, externalId, cancellationToken)` returns the matching snapshot or null without writing; marketplace connectors use module `masterdata`, entityType `Item` to map provider SKUs before falling back to item codes.

### Inbound integration inbox

- `/api/v1/integration/inbox` endpoints require `platform.integration.manage` at tenant scope. Messages store source, optional external id and idempotency key, raw JSON payload and SHA-256 payload hash, status, optional response JSON and error, timestamps, and version.
- `source` trims to 1-128 characters; `externalId` and `idempotencyKey` trim to at most 256 characters and at least one is required; `payload` is valid JSON of at most 1,000,000 characters. Invalid input returns 400 `PLATFORM_INTEGRATION_INBOX_INVALID` with `fields`.
- `IInboundIntegrationInbox.ReceiveAsync` locks the supplied key(s), looks up an existing row by `(tenant, source, idempotencyKey)` or `(tenant, source, externalId)`, and returns it with `Duplicate=true` when the payload hash matches and key values do not conflict. Reusing a key with a different payload or conflicting key mapping returns 409 `PLATFORM_INTEGRATION_INBOX_CONFLICT`. New rows are `received`, version 1, with a SHA-256 hash of the exact payload text.
- `POST /api/v1/integration/inbox` returns 201 with the receipt (`duplicate=false`, `outcome=created`) for a new message and 200 with the existing receipt (`duplicate=true`, `outcome=duplicate`) for a duplicate; no duplicate reprocessing occurs. New messages audit `integration.inbox.received`; duplicate delivery returns the stored receipt without writing another audit row.
- `MarkProcessedAsync` stores optional valid JSON `responseJson`, `processedAt`, clears `error`, increments version, and is idempotent when already processed; `MarkFailedAsync` stores `error` ≤1000, `processedAt`, and increments version, idempotent when already failed. Conflicting terminal transitions return 409 `PLATFORM_INTEGRATION_INBOX_CONFLICT`; missing rows return 404 `PLATFORM_INTEGRATION_INBOX_NOT_FOUND`.
- List is cursor-paginated newest-first by `receivedAt` then id and filters by `source`, `status`, `externalId`, `idempotencyKey`, inclusive `from`/`to`; status is `received`, `processed`, or `failed` else 400 `PLATFORM_INTEGRATION_INBOX_INVALID`. Get by id returns the message and `ETag`.

### Integration activity logs

- `GET /api/v1/integration/logs` requires `platform.integration.manage` at tenant scope and returns `PageView<IntegrationLogEntry>` merging API-key request logs, inbox messages, and webhook deliveries newest-first by occurrence time then id.
- Filters: optional `source`, `status`, inclusive `from`/`to`; invalid dates or `from > to` return 400 `PLATFORM_SETTING_VALUE_INVALID`; status must be `succeeded`, `failed`, `pending`, `received`, or `processed`; invalid cursor returns `PLATFORM_CURSOR_INVALID`.
- Source matches the entry source case-insensitively; type aliases `api-key-request`/`api-key`, `inbox-message`/`inbox`, and `webhook-delivery`/`webhook` select that source family. Entry fields: `type`, `source`, `status`, `method`, `endpoint`, `statusCode`, `externalId`, `occurredAt`, and `detail`.
- API-key entries use type `api-key-request`, source service-account name, status `succeeded` for status codes below 400 or `failed` otherwise, method/path/status code from the request log, and detail containing the key prefix. Inbox entries use type `inbox-message`, source/message status/external id, and detail from error or response JSON. Webhook entries use type `webhook-delivery`, source module, delivery status, method `POST`, subscription URL endpoint, response status, and detail naming event type, target subscription, sandbox/replay marker, and last error.
- Each source query applies date, cursor, source, and status filters and takes `limit + 1`; the merged list is truncated to the page limit with `hasMore` and a timestamp-plus-id cursor.

### Outbound webhooks

- All endpoints need `platform.integration.manage` at tenant scope; tenant holds at most 20 subscriptions, twenty-first returns 409 `PLATFORM_WEBHOOK_LIMIT_REACHED` under advisory lock.
- Name 1-80 chars else 400 `PLATFORM_WEBHOOK_NAME_INVALID`; URL absolute, 1-2048 chars, no userinfo/fragment else 400 `PLATFORM_WEBHOOK_URL_INVALID`.
- HTTPS required outside Development; HTTP allowed only in Development for loopback/private addresses.
- Event types: 1-64 trimmed unique entries; empty, `*` combined with another type, or more than 64 returns 400 `PLATFORM_WEBHOOK_EVENT_INVALID`. Unknown names return 422 `PLATFORM_WEBHOOK_EVENT_UNKNOWN` with `fields.eventTypes` naming unknown entries and `fields.allowedEventTypes` listing the qualified catalog values.
- `Module:Type` must exist in catalog; known unqualified types expand per publishing module; stored values are qualified, and stored unqualified values match sole owner.
- Catalog groups Accounting, Inventory, Manufacturing, MasterData, Platform, Procurement, Quality, Sales; Accounting includes `TaxInvoiceCoretaxSubmissionRequested` and `TaxInvoiceCoretaxSubmissionCompleted` for the Coretax adapter boundary, and Platform lists nine domain events, two provisioning requests.
- Create stores version 1, returns view and secret once, audits; active defaults true. Patch needs `If-Match`, updates fields/version, audits; no-op returns view.
- Rotation generates secret, increments version/time, audits, returns secret once; no read returns secret; secrets are Data Protection encrypted.
- List includes pending and failed counters excluding sandbox deliveries.
- Test creates `Platform` `WebhookTest` delivery with payload `{subscriptionId, test:true}`, sends immediately, returns `deliveryId`, `success`, `responseStatus`, `error`, updates last success/failure times, audits.
- Sandbox (`POST /api/v1/webhooks/{webhookId}/sandbox`) creates a `Platform` `Platform:WebhookSandbox` delivery with payload `{subscriptionId, sandbox:true}`, marks `Sandbox=true`, sends immediately, returns the same `WebhookTestView` shape, audits `sandbox-sent`, and does not change subscription last success/failure times or pending/failed production counters. Background retries for sandbox deliveries also do not update subscription metrics.
- Delivery log filters optional `pending`, `succeeded`, `failed` else 400 `PLATFORM_WEBHOOK_STATUS_INVALID`; newest first, limited; missing subscription returns 404 `PLATFORM_WEBHOOK_NOT_FOUND`.
- Delivery views and the admin view show pending/retrying, succeeded, failed/dead-lettered, and disabled (inactive or removed subscription) states, plus `replayOfDeliveryId` and `sandbox`; Retry is offered only for failed deliveries with an active subscription.
- Retry accepts only `failed` else 409 `PLATFORM_WEBHOOK_DELIVERY_NOT_RETRYABLE`; missing/inactive subscription returns 409 `PLATFORM_WEBHOOK_SUBSCRIPTION_INACTIVE`; foreign delivery returns 404 `PLATFORM_WEBHOOK_DELIVERY_NOT_FOUND`.
- Retry sets `pending`, attempts 0, next now, clears last attempt, error, completion.
- Replay (`POST /api/v1/webhook-deliveries/{deliveryId}/replay`) accepts only `succeeded` or `failed` deliveries else 409 `PLATFORM_WEBHOOK_DELIVERY_NOT_REPLAYABLE`; invalid payload returns 422 `PLATFORM_WEBHOOK_DELIVERY_INVALID`; missing/inactive subscription returns 409 `PLATFORM_WEBHOOK_SUBSCRIPTION_INACTIVE`; foreign/missing delivery returns 404 `PLATFORM_WEBHOOK_DELIVERY_NOT_FOUND`. It creates a new `pending` delivery with the same subscription, module, event id/type, payload, occurrence time, correlation id, and sandbox flag, attempts 0, next now, `ReplayOfDeliveryId` set to the source delivery, audits `replayed`, returns 201 with the new delivery view, and leaves the source row untouched. The production unique key `(SubscriptionId, Module, EventId)` applies only where `ReplayOfDeliveryId` is null.
- Dispatcher reads pending module outbox events via `IOutboxFeed` in batches of 200. It prunes expired leases and claims each fresh event in `platform.outbox_leases` with an owner and `LeaseUntil = now + Platform:OutboxLeaseSeconds` (default 60); unclaimed events wait, and leases left by a crashed dispatcher expire so another sweep reclaims them.
- For each claimed event, dispatcher validates payload JSON, creates a pending delivery per matching active subscription, and writes one dispatch mark per tenant/module/event with outcome `delivered`, `existing`, `unmatched`, `unknown_event`, `invalid_payload`, or `failed` and an optional failure reason. Evaluation failures are isolated per event; a failed event still records its mark and does not stop other events in the batch.
- Existing deliveries and dispatch marks are skipped on evaluation; invalid payloads create pending deliveries that fail permanently on attempt one, and unknown event types are marked without delivery unless a wildcard subscription matches.
- Source outbox is marked dispatched for every event with a recorded dispatch mark, including known unmatched events, validation and evaluation failures, and events with existing deliveries; no evaluated event remains pending.
- Inactive subscription produces no new delivery; pending delivery becomes `failed` with reason `The subscription is inactive.`.
- Request JSON `{id, type, module, occurredAt, correlationId, data}`; headers `X-ManufacturingWorks-Event`, `-Event-Id`, `-Delivery`, `-Timestamp`, `-Signature`, optional `X-Correlation-Id`.
- Signature `sha256=<lowercase hex HMAC-SHA256>` over exact body bytes under secret; client timeout 10s, no redirects/cookies/proxies.
- Outside Development, host must resolve to public addresses; blocked resolution records transport error.
- 2xx succeeds; non-2xx responses, transport failures, and timeouts retry; delays after attempts 1-7 are 1m, 5m, 15m, 1h, 6h, 12h, and 24h; `Platform:WebhookMaxAttempts` (default 8) bounds attempts and reaching it fails terminally. Invalid JSON payloads and invalid subscription URLs fail permanently on the first attempt.
- Delivery stores module, event id/type, status, attempts, next/last attempt, response status, last error ≤1000, created/completed time, replay source id, and sandbox flag; at-least-once, receivers dedupe on event id.

## Contracts

| Contract or event | Direction | Counterpart | Meaning |
|---|---|---|---|
| `IPermissionEvaluator` | Outbound | All modules | Evaluates permission; returns decision and deciding scope. |
| `IScopeAuthorizer` | Outbound | All modules | Demands scope permission; returns allowed legal-entity scopes. |
| `AuthorizationCheck` (`POST /api/v1/authorization/check`) | Outbound | All modules; clients | HTTP permission check. |
| `IDocumentNumbering` | Outbound | Inventory, Procurement, Manufacturing, Sales, Accounting, Quality | Allocates number. |
| `IApprovalWorkflow` | Outbound | Inventory, Procurement, Accounting; Web | Rule resolution, instance decisions, visible inbox list/detail. |
| `ILegalEntityDirectory` | Outbound | Accounting, Inventory, Manufacturing, MasterData, Procurement, Quality, Reporting, Sales | Country, currency, time zone, active, name, tax profile. |
| `IFacilityDirectory` | Outbound | Manufacturing | Facility snapshot. |
| `IWarehouseDirectory` | Outbound | Inventory, Manufacturing, MasterData, Procurement | Warehouse/location snapshots. |
| `IDepartmentDirectory` | Outbound | Manufacturing, Procurement | Department snapshots, active validation. |
| `IMembershipDirectory` | Outbound | Manufacturing | Finds active membership. |
| `IUserDirectory` | Outbound | Accounting, Inventory | Emails for user ids. |
| `IAuditTrail` | Outbound | Accounting, Inventory, Manufacturing, MasterData, Procurement, Quality, Sales | Appends audit entry. |
| `IBulkImportHandler` | Inbound | Platform import framework | Registers an import kind, permission, columns, row validation, and transactional import. |
| `IAttachmentDirectory` | Outbound | Inventory | Tenant-scoped attachment snapshot. |
| `IAttachmentEntityValidator` | Inbound | Module validators | Resolves entity type/id to owning scope. |
| `IOpenScopeTransactionReader` | Inbound | Inventory, Procurement, Manufacturing, Sales, Accounting, Quality | Open documents blocking deactivation. |
| `IPostedJournalReader` | Inbound | Accounting | Reports posted journal for legal entity. |
| `ITenantAccountingProvisioning` | Inbound | Accounting | Seeds accounts, posting rules, fiscal periods. |
| `IOutboxFeed` | Inbound | Accounting, Inventory, Manufacturing, MasterData, Platform, Procurement, Quality, Sales | Reads pending module events; marks dispatched. |
| `IExternalReferenceRegistry` | Outbound | Inventory, Procurement, Manufacturing, Sales, Accounting, Quality | Idempotently upserts or resolves a tenant-scoped external reference mapping and returns its snapshot. |
| `IInboundIntegrationInbox` | Outbound | All modules | Validates and stores inbound messages keyed by source plus idempotency key or external id; returns existing receipts on duplicate and exposes processed/failed transitions. |
| `TenantProvisioned` | Outbound | All modules; Reporting | `tenantId`, `organizationId`, `legalEntityId`, `defaultWarehouseId`, `baseCurrency`, `fiscalCalendarId`, `eventId`, `occurredAt`. |
| `OrganizationStructureChanged` | Outbound | All modules; Reporting | `tenantId`, `nodeType`, `nodeId`, `parentId`, `changeType`, `legalEntityId`, `effectiveFrom`, `eventId`. |
| `UserDeactivated` | Outbound | All modules | `tenantId`, `userId`, `deactivatedAt`, `revokedSessionIds`, `actorId`, `eventId`. |
| `MembershipSuspended` | Outbound | All modules | `tenantId`, `userId`, `membershipId`, `suspendedAt`, `reasonCode`, `eventId`. |
| `RoleAssignmentChanged` | Outbound | All modules | `tenantId`, `userId`, `roleCode`, `scopeType`, `scopeId`, `changeType`, `effectiveFrom`, `eventId`. |
| `DocumentSeriesConfigured` | Outbound | Procurement, Sales, Manufacturing, Accounting | `tenantId`, `legalEntityId`, `module`, `docType`, `prefix`, `isFinancial`, `seriesYear`, `eventId`. |
| `ApprovalConfigurationChanged` | Outbound | Procurement, Sales, Manufacturing, Accounting | `tenantId`, `legalEntityId`, `docType`, `threshold`, `approverRole`, `effectiveFrom`, `eventId`. |
| `ApprovalBandChanged` | Outbound | Approval-consuming modules | `tenantId`, `legalEntityId`, `docType`, `minAmount`, `steps`, `effectiveFrom`, `eventId`. |
| `TenantSettingsChanged` | Outbound | All modules | `tenantId`, `settingKey`, `previousValue`, `newValue`, `actorId`, `eventId`, `occurredAt`. |
| `TenantProvisioningRequested` | Outbound | Platform provisioning consumer; Accounting | `eventId`, `tenantId`, `legalEntityId`, `baseCurrency`, `timeZone`, `provisionDate`, `actorUserId`, `occurredAt`. |
| `LegalEntityProvisioningRequested` | Outbound | Platform provisioning consumer; Accounting | `eventId`, `tenantId`, `legalEntityId`, `baseCurrency`, `timeZone`, `provisionDate`, `actorUserId`, `occurredAt`. |
