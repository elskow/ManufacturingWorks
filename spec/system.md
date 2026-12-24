# System-Wide Rules

## Scope
These rules bind every module and the `Platform` OpenAPI tag. Platform owns tenancy, structure, identity, access, numbering, approvals, attachments, audit. Module files add narrower rules referencing these.

## Domain model
### Aggregates
- `Tenant`, `Organization`, `LegalEntity`, `Facility`, `Warehouse`, `StorageLocation`, `Department`.
- `AppUser`, `Membership`, `Invitation`, `PasswordResetToken`, `RoleAssignment`, `UserSession`, `ExternalIdentity`, `OidcLoginCode`, `ServiceAccount`, `ApiKey`, append-only `IntegrationRequestLog`.
- `TenantSettings`, `DocumentSeries`, `ApprovalConfiguration`, `ApprovalBand`, `ApprovalBandStep`, `ApprovalInstance`, `ApprovalStep`.
- `Attachment`, append-only `AuditRecord`, `Money`, `Quantity`; scope chain `tenant` → `organization` → `legal_entity` → `facility` → `warehouse` → `storage_location`.

### States
- Structure nodes, `AppUser`, `ApprovalConfiguration` are `active` or `inactive`.
- `Membership` is `active`/`suspended`; `Invitation` pending, consumed, revoked.
- `PasswordResetToken` active while unconsumed and unexpired; consumption terminal.
- `UserSession` active, expired, revoked; expiry/revocation terminal. `ServiceAccount` active or revoked; `ApiKey` active while unrevoked and unexpired, revoked or expired otherwise; both revocations terminal.
- `ApprovalInstance`, `ApprovalStep` are `pending`/`approved`/`rejected`.
- Module documents define states locally.

### Invariants
- Every transaction must belong to one tenant, legal entity; references must match its legal entity unless authorized cross-entity.
- Users must hold scope permission and derive tenant identity only from the authenticated session.
- Service-account API keys store only a SHA-256 secret hash, authenticate without user-session JWT validation, and derive tenant and legal-entity restrictions only from server-side account state.
- Scoped reads and reports must intersect requested scope with permitted scope; unpermitted or unknown identifiers reject with the owning module's forbidden problem, never appear in results, and missing claims never default to all scope.
- Documents must follow permitted transitions; approvals must be authorized and segregation-compliant.
- Cancellation must respect downstream receipts, deliveries, invoices, payments, postings.
- Reversal must reference original; posted financial records must not be edited or deleted.

## Workflows
### Tenant provisioning
1. Operator (`platform.tenant.provision`) → submits legal name, country, zone, base currency, `Idempotency-Key`.
2. Platform → commits tenant, `HQ` organization, `LE1` entity, `MAIN` facility/warehouse, default location, `tenant-admin`, settings, 27 series atomically.
3. Failure → leaves no rows; Platform emits events; `ProvisioningConsumer` calls `ITenantAccountingProvisioning.Provision` only for events not in `platform.processed_events`.
4. Accounting → adds chart, posting rules, 12 current-year periods.
5. Replay same key/payload or processed event id → returns IDs or skips without re-applying; different payload rejects `PLATFORM_PROVISIONING_KEY_REUSED`; accounting failure keeps tenant, retries.

### Session sign-in and refresh
1. User → submits email, password, TOTP, tenant, scope → Platform checks lockout, membership, MFA → issues tokens.
2. User → refreshes → Platform verifies session/policy expiry → rotates refresh, issues access.

### API-key authentication
1. Client → presents `Authorization: Bearer mwk_<keyId>.<secret>` or `X-API-Key` → middleware parses key id, verifies SHA-256 secret hash in constant time, checks active key, active account and tenant, expiry, revocation, IP allowlist, and per-key fixed-window limit.
2. Success → principal with service-account, tenant, scope, permission, and optional legal-entity restriction claims → permission evaluator reads account permissions directly and enforces the legal-entity restriction.
3. Response → best-effort update of `LastUsedAt` and insertion of one integration request log row; authentication rejections return 401, 403, or 429 problem JSON.

### Password recovery and session administration
1. Anonymous caller → requests reset by email → Platform always answers 202 with no body; an active account gets a one-hour hashed token and prior unconsumed tokens are consumed; mail sends the token or logs it when SMTP is unset.
2. Caller → confirms email, token, and new password → token consumed, password hash replaced, all user sessions revoked, `password.reset` audited.
3. User or tenant administrator → lists/revokes sessions through own or `/users/{userId}/sessions` endpoints → revocation takes effect immediately for access and refresh.

### Approval decision
1. Module → calls `IApprovalWorkflow` with entity, type, rounded amount, currency, date → Platform resolves rule, opens instance.
2. Decider → approves/rejects current step → Platform checks requestor, role scope, order → records decision.
3. Module → applies document state.

## Rules
### Tenancy and isolation
- Tenant and membership must come only from session claims, not path, query, header, or body.
- Missing tenant context must reject `PLATFORM_TENANT_CONTEXT_MISSING` before reads; platform-scope calls name tenant where required.
- Foreign records must return 404 `PLATFORM_RESOURCE_NOT_FOUND`, like absence, without field echo.
- Tenant-owned tables must store non-null `tenant_id`; unique and access indexes must lead with `tenant_id`.
- Only code catalogs and seeded Reporting `kpi_definitions` can hold tenant-free data.

### Organization hierarchy and base currency
- A tenant must have one organization; a second rejects `PLATFORM_HIERARCHY_DEPTH_INVALID`.
- Legal entities must belong to organization; facilities/departments to entity; warehouses to entity and active facility; locations to warehouse.
- Departments can attach to facility.
- Broken links must reject `PLATFORM_HIERARCHY_INVALID`; codes trim uppercase to 1–32 characters; names 1–200; duplicate siblings reject `PLATFORM_CODE_CONFLICT`.
- Each legal entity must store one ISO 4217 base currency, IANA zone, ISO 3166-1 country.
- Base-currency change must reject `PLATFORM_BASE_CURRENCY_LOCKED` after any posted journal; drafts do not lock it.
- Legal-entity deactivation must need no active facility, warehouse; facility deactivation needs no active warehouse.
- Warehouse deactivation must need no open scope transaction, deactivate all locations; default location must not deactivate under active warehouse (`PLATFORM_DEFAULT_LOCATION_REQUIRED`).
- Warehouse reactivation must restore or create `{warehouseCode}-DEFAULT`.
- `IOpenScopeTransactionReader` documents must reject deactivation with `PLATFORM_SCOPE_IN_USE`; `fields.documents` lists `Module:Type:Number`.
- Structure changes must bump version, audit, emit `OrganizationStructureChanged`.

### Outbox processing and webhooks
- Platform must lease fresh outbox events in `platform.outbox_leases`; leases left by a crashed dispatcher must be reclaimed after `Platform:OutboxLeaseSeconds` (default 60).
- Every evaluated outbox event must record one dispatch mark with outcome and failure reason; a failure in one event must not leave its source pending or stop other events in the batch.
- Webhook event names must resolve through `WebhookCatalog`. Unknown names reject 422 `PLATFORM_WEBHOOK_EVENT_UNKNOWN` with the unknown entries and allowed catalog values; structurally invalid selections reject 400 `PLATFORM_WEBHOOK_EVENT_INVALID`.
- Webhook deliveries must retry non-2xx responses, transport failures, and timeouts with bounded backoff up to `Platform:WebhookMaxAttempts` (default 8); permanent payload or URL failures fail on the first attempt. Failed deliveries are dead-lettered, visible in the admin view, and retryable only while their subscription is active.
- Provisioning consumers must persist processed event ids and accounting completion marks; replays must not re-apply effects, and conflicting payloads for the same idempotency key reject 409 `PLATFORM_PROVISIONING_KEY_REUSED`.

### Tenant settings
- Get, patch must require `platform.settings.manage` at tenant scope; patch needs current `If-Match`.
- `mfaPolicy` must be `optional` (default) or `required`; `defaultTimeZone` IANA.
- `accessTokenMinutes` 1–1440, `refreshTokenHours` 1–720, `idleTimeoutMinutes` 1–10080 must store; defaults 15, 8, 30.
- `attachmentMimeAllowlist` must hold ≤20 unique lower-case types matching `^[a-z]+/[a-z0-9.+-]+$`; defaults PDF, PNG, JPEG.
- Unknown keys must reject `PLATFORM_SETTING_UNKNOWN`; bad values reject `PLATFORM_SETTING_VALUE_INVALID`.
- No-op must return row, version; change must bump version, return `ETag`, emit one `TenantSettingsChanged`, audit per key.
- New policy must apply every request; shorter limits must expire sessions once elapsed.

### Passwords, TOTP, and lockout
- Passwords must store Argon2id v19 hashes (64 MiB, 3 iterations, parallelism 4, 16-byte salt, 32-byte hash); invitation and password reset passwords need 12–256 chars.
- Password reset request needs a non-empty email, normalizes it, and always returns 202 even for unknown or inactive accounts; active users receive a 32-byte base64url token stored as SHA-256 hex that expires after one hour and records the optional requesting IP. Issuing a token marks prior unconsumed tokens consumed; one unconsumed token per user.
- Password reset confirm needs email, token, and new password; invalid, expired, or reused token rejects 400 `PLATFORM_PASSWORD_RESET_INVALID`; weak password rejects 422 `PLATFORM_PASSWORD_POLICY_INVALID` with `fields`; success consumes the token, replaces the hash, revokes all sessions, and audits `password.reset`.
- Wrong password, inactive account, unknown user must return 401 `PLATFORM_CREDENTIALS_INVALID` without disclosure.
- Five consecutive password/TOTP failures in 15 minutes must lock 15 minutes with 401 `PLATFORM_AUTHENTICATION_LOCKED`; success clears.
- TOTP must use RFC 6238 HMAC-SHA1, 6 digits, 30-second steps, accepting current ±1; used steps reject replay.
- Enrollment must return `secret`, `otpauthUri` (issuer `ManufacturingWorks`); confirmation must need valid code.
- Re-enrollment must reject `PLATFORM_MFA_ALREADY_ENROLLED`; confirmation without enrollment rejects `PLATFORM_MFA_NOT_ENROLLED`.
- `required` policy must reject missing code or unconfirmed enrollment with 401 `PLATFORM_MFA_REQUIRED`, without failure count.
- Invalid or replayed code must reject 401 `PLATFORM_MFA_INVALID` and count failure; `optional` allows omitted code.
- Admin TOTP reset (`platform.user.manage`) must clear enrollment, revoke user sessions, audit.
- Multiple active memberships without `tenantId` must reject 409 `PLATFORM_MEMBERSHIP_SELECTION_REQUIRED`; invalid tenant rejects `PLATFORM_RESOURCE_NOT_FOUND`.
- Platform scope without platform role must reject `PLATFORM_SCOPE_FORBIDDEN`; no membership or platform role rejects `PLATFORM_CREDENTIALS_INVALID`.

### OIDC
- Login must require `Authority`, `ClientId`, `RedirectUri`, `WebBaseUrl`; missing config rejects `PLATFORM_SETTING_VALUE_INVALID`.
- Login must set HTTP-only SameSite Lax state, nonce, tenant cookies on `/api/v1/auth/oidc` for 10 minutes.
- Callback must validate state, exchange, JWKS signature, issuer, audience, lifetime, nonce, subject, email, `email_verified` when present.
- Callback must link issuer/subject or create user by verified email; inactive users fail.
- Callback must store hashed single-use 2-minute code; exchange consumes it atomically without TOTP.
- Multi-membership exchange without tenant must reject `PLATFORM_MEMBERSHIP_SELECTION_REQUIRED`; invalid/reused code rejects `PLATFORM_CREDENTIALS_INVALID`.

### Sessions and revocation
- Access tokens must be HMAC-SHA256 JWTs (user, scope, session, optional tenant/membership, permission claims); refresh tokens store SHA-256 hashes.
- Defaults must be 15-minute access, 8-hour refresh, 30-minute idle; platform uses deployment, tenant uses tenant settings.
- Requests must verify stored/policy expiries and active user, tenant, membership.
- API-key requests must bypass user-session validation, carry `sub`/`sa` equal to the service account, `tenant`, `scope=tenant`, `perm` claims, and `le` claims only when legal entities are restricted; they must never receive platform scope.
- Absent or expired sessions must return 401 `PLATFORM_SESSION_EXPIRED`; revoked rejects `PLATFORM_SESSION_REVOKED`.
- Requests must update `last_activity_at`, `idle_expires_at` to now plus current idle limit.
- Refresh must rotate token, use earlier stored/current expiry; revoke sets `revoked_at` idempotently (204).
- Own session list returns cursor-paginated sessions by id with `id`, `userId`, `tenantId`, `scope`, `issuedAt`, `lastActivityAt`, `accessExpiresAt`, `refreshExpiresAt`, `revokedAt`, never token material; own delete revokes only an owned session, audits `session.revoked`, and returns 204.
- Admin user-session list/delete/revoke-all need `platform.user.manage` at tenant scope and target membership in that tenant; missing or cross-tenant targets return 404. List uses the same view and pagination; revocation sets `revoked_at` immediately, refresh rejects `PLATFORM_SESSION_REVOKED`; admin actions audit `user.sessions_viewed`, `session.revoked`, and `user.sessions_revoked`.
- Membership suspension must revoke membership sessions; deactivation, TOTP reset, and password reset revoke all sessions.
- No instance can hold session state; claims refresh at issue; scope checks load assignments.

### Mailer configuration
- Platform mailers use `Email` keys `SmtpHost`, `SmtpPort` (port 587 enables TLS), `SmtpUsername`, `SmtpPassword`, `FromAddress`, `FromName`, `WebBaseUrl`; mail is enabled only when host, from address, and web base URL are present.
- Invitation mail reports `emailSent` and keeps the invitation on failure; password reset mail sends the one-time token, logs the token without failing the 202 request when mail is disabled, and logs transport failures without failing the request.

### Invitations, memberships, and users
- Invitation actions must need `platform.user.manage` at tenant scope; platform operators need `platform.tenant.provision` with active tenant.
- Invitations must use tenant scope, lowercase email, 7-day expiry, hashed token, one pending row per email and tenant.
- Existing member must reject `PLATFORM_MEMBERSHIP_EXISTS`; pending invitation rejects `PLATFORM_INVITATION_PENDING`.
- Acceptance must need token, 12–256 char password; consumed rejects `PLATFORM_INVITATION_CONSUMED`, expired 410 `PLATFORM_INVITATION_EXPIRED`.
- Acceptance must create active user, membership, consume invitation, grant no role; existing account rejects `PLATFORM_USER_EXISTS`/`PLATFORM_MEMBERSHIP_EXISTS`.
- Revocation must delete pending row, audit; mail failure must not fail creation, reports unsent.
- Direct membership must need active user, tenant role, `platform.user.manage`, `platform.role.assign`; creates active membership, assignment.
- Suspension must need `platform.user.manage` at tenant scope; self and platform-role holders reject `PLATFORM_MEMBERSHIP_PROTECTED`.
- Suspension must revoke membership sessions, emit `MembershipSuspended`, audit; reactivation restores `active`, audits.
- Update, deactivate, reactivate, unlock, email change must need `platform.user.manage` at tenant scope, membership; email lowercases, unique.
- Deactivation must set `isActive: false`, revoke sessions, emit `UserDeactivated`, audit; reactivation restores no sessions.

### Roles, permissions, and scope
- Role/permission catalogs must be code-defined, read-only; creation rejects `PLATFORM_PERMISSION_CATALOG_READ_ONLY`; unknown role/permission rejects `PLATFORM_ROLE_UNKNOWN`/`PLATFORM_PERMISSION_UNKNOWN`.
- `platform-operator` must be sole platform role; grants to memberships reject `PLATFORM_SCOPE_FORBIDDEN`.
- Tenant assignments must cover `tenant`, `organization`, `legal_entity`, `facility`, `warehouse`; locations inherit warehouse.
- Assignment create must need `platform.role.assign`, existing target, caller coverage; missing membership/user rejects `PLATFORM_MEMBERSHIP_REQUIRED`; duplicates reject `PLATFORM_ROLE_ASSIGNMENT_EXISTS`.
- Assignments must store `effectiveFrom` (default now), apply at `effectiveFrom <= now`, have no end date.
- Permission must need an effective role granting it, covering target; ancestor scope covers descendants.
- Failures must be `PLATFORM_PERMISSION_DENIED` for no grant, `PLATFORM_SCOPE_FORBIDDEN` for scope miss, 404 `PLATFORM_RESOURCE_NOT_FOUND` for absent/foreign target.
- Create/delete must emit `RoleAssignmentChanged`, audit; delete needs coverage; last tenant `platform.role.assign` grant rejects `PLATFORM_LAST_ADMINISTRATOR`.
- Platform sessions must use platform assignments only; tenant sessions membership assignments only.

### Document numbering
- Numbers must use `{PREFIX}-{YYYY}-{NNNNNNNN}` keyed by tenant, module, type, entity, year; year uses entity time zone.
- Provisioning must create 27 series per entity, including `cycle_count` prefix `CC`; Accounting's eight types are financial.
- Missing year series must create from latest prior year at `nextNumber` 1; no prior rejects `PLATFORM_DOCUMENT_SERIES_MISSING`.
- Allocation must atomically increment `next_number` under row lock; above 99,999,999 rejects `PLATFORM_DOCUMENT_SERIES_EXHAUSTED`.
- Financial numbers must allocate inside posting transactions; rollback restores the number.
- Series management must need `platform.series.manage` at entity scope. Create needs active entity, module 1–48, type 1–64, current/future year, prefix 1–8 uppercase alphanumeric.
- Bad prefix must reject `PLATFORM_DOCUMENT_SERIES_PREFIX_INVALID`; duplicate series rejects `PLATFORM_DOCUMENT_SERIES_DUPLICATE`.
- Patch must need `If-Match` accepting `W/`; missing/invalid rejects 409 `PLATFORM_CONCURRENCY_CONFLICT`; after allocation prefix stays fixed, `nextNumber` cannot decrease (`PLATFORM_DOCUMENT_SERIES_IN_USE`); range 1–99,999,999.
- Series writes must increment version, audit, emit `DocumentSeriesConfigured`.

### Approval configurations and ordered steps
- Configuration must need `platform.approval.configure` at active entity.
- Single-step config must store type, threshold ≥0 (≤4 decimals), one role, `effectiveFrom`; creation deactivates prior entity/type rows.
- `segregationRequired: true` must reject `WORKFLOW_SELF_APPROVAL_FORBIDDEN` if configured role matches a creator role.
- Band config must store type, `minAmount` ≥0 (≤4 decimals), `effectiveFrom`, 1–5 ordered roles; duplicate rejects `WORKFLOW_APPROVAL_CONFIGURATION_INVALID`.
- Resolution must pick greatest band `minAmount <= amount` effective by date; ties use latest `effectiveFrom`, then creation.
- Bands must override single-step; else latest effective single-step applies at threshold.
- Opening must lock per tenant, type, document ID, assign next `instanceNumber`, store rounded amount, currency, ordered pending steps, start step 1.
- Decisions must lock pending instances; non-pending rejects 409 `WORKFLOW_APPROVAL_INSTANCE_NOT_PENDING`; `OpenRequired` rejects `WORKFLOW_APPROVAL_CONFIGURATION_INVALID` when none opens.
- Requestor must not decide (`WORKFLOW_SELF_APPROVAL_FORBIDDEN`); decider must hold current role covering entity via tenant, organization, entity scope (`PLATFORM_PERMISSION_DENIED`).
- Same user must not approve two steps (`WORKFLOW_SELF_APPROVAL_FORBIDDEN`).
- Rejection must need non-empty reason ≤512 chars; approval reason optional ≤512.
- Approval must advance step; final approval ends `approved`; rejection ends `rejected`.
- Decisions must audit `platform.approval.approve` or `platform.approval.reject` with actor, scope, step order, before/after.
- `ITenantAccountingProvisioning.Provision` must idempotently create accounts, active posting rules, and missing monthly periods.

### Numeric precision and currency
- Money must store `decimal(19,4)` with ISO 4217; quantity `decimal(18,6)`; rate `decimal(18,8)`; percent 4 decimals.
- Rounding must be half away from zero to 4, 6, 8, 4 decimals; conversion multiplies then rounds money to 4.
- Stored values must reproduce from inputs and currency; database enforces precision.
- Unknown currency outside tenant catalog must reject `MASTERDATA_CURRENCY_UNKNOWN`; non-base postings must store effective rate, transaction currency; journals store base currency.
- No effective rate must reject `ACCOUNTING_CURRENCY_UNSUPPORTED`.
- `JPY` must display 0 decimals; `IDR`, `SGD`, `USD`, `EUR`, `GBP`, `CNY`, `AUD` 2 with symbols; others 2 plus code.

### Time and time zones
- Stored, API timestamps must be UTC `DateTimeOffset`; no non-UTC offset can store.
- Legal-entity, tenant zones must be IANA names; invalid rejects `PLATFORM_SETTING_VALUE_INVALID`.
- Business dates, document dates, fiscal boundaries, number year must use entity time zone; `DateOnly` has no zone.
- A 2026-03-31 23:30 `Asia/Jakarta` posting must have business date 2026-03-31, UTC 2026-03-31T16:30Z.

### Lifecycle, concurrency, and idempotency
- Posted journal edits must reject `ACCOUNTING_POSTED_IMMUTABLE`; reposts and non-draft reversals reject `ACCOUNTING_ENTRY_IMMUTABLE`.
- Reversal must post new journal referencing original with reason and open reversal-date period.
- Stock trigger must reject `UPDATE` and `DELETE`; stock changes need posted sources.
- Master data must deactivate, not delete; historical references stay; guarded deactivations return lock codes.
- Versioned aggregates must return quoted `ETag`; mutations need current `If-Match`; missing/invalid rejects 428 `PLATFORM_PRECONDITION_REQUIRED`.
- Stale versions must reject 409 `PLATFORM_CONCURRENCY_CONFLICT` with `fields.version`; mutations bump version; no-ops return state, version.
- Stock and financial POSTs must require `Idempotency-Key` (8–200 chars, `<module>:<docType>:<docId>:<version>`); missing/too long rejects `PLATFORM_SETTING_VALUE_INVALID`.
- Same request must return original result; different operation or request payload rejects `ACCOUNTING_IDEMPOTENCY_KEY_REUSED` or `INVENTORY_IDEMPOTENCY_KEY_REUSED`. Accounting stores a lowercase SHA-256 fingerprint of the deterministic full request projection; legacy empty fingerprints match any payload and are not backfilled.
- Intra-module references must use foreign keys; cross-module references validate by contract at write; no unresolved IDs store.

### Pagination and errors
- Collections must cursor-page with `limit` default 50 (1–200); invalid rejects 400 `PLATFORM_PAGE_SIZE_EXCEEDED`.
- Cursor must be base64url; invalid rejects 400 `PLATFORM_CURSOR_INVALID`; collections sort ascending ID; audit descending `occurredAt` then ID.
- Pages must return `items`, `page.hasMore`, `page.nextCursor`; offset paging must not exist.
- Rejections must use `application/problem+json` with `title`, `status`, `code`, optional `detail`, `instance`, `fields`.
- Pre-operation codes must be 404 `PLATFORM_ENDPOINT_NOT_FOUND`, 405 `PLATFORM_METHOD_NOT_ALLOWED`, 400 `PLATFORM_SETTING_VALUE_INVALID` (unreadable JSON), 500 `PLATFORM_UNEXPECTED`.
- Responses must return `X-Correlation-Id` from header or trace ID.

### Attachments
- Upload must need multipart `file`, `entityType` 1–64 chars, `entityId`; session supplies tenant.
- Platform operators must name existing tenants with `platform.tenant.provision`; tenant callers need `platform.settings.manage` at tenant scope.
- Missing/unsupported entity, empty files must reject 422 `PLATFORM_ATTACHMENT_INVALID`; files over 26,214,400 bytes reject 413 `PLATFORM_ATTACHMENT_TOO_LARGE`.
- Stored type must use lower-case declared type or PNG/JPEG/PDF signature; mismatch/non-allowlisted type rejects 415 `PLATFORM_ATTACHMENT_TYPE_NOT_ALLOWED`.
- Files must store at `{Storage:AttachmentRoot}/{tenantId:N}/{attachmentId:N}`; root required outside Development; metadata, checksum, size, filename, audit store; failures clean up.
- List/download must need owning entity scope via `IAttachmentEntityValidator`; downloads stream; no delete operation exists.

### Audit, retention, and legal hold
- Approvals, postings, reversals, stock status, roles, permissions, config must append audit with actor, tenant, scope, entity type/ID, before/after, correlation, time.
- API must expose no audit update/delete; `IAuditTrail` appends only.
- Query must need `platform.audit.read`; tenant sessions see covered assignments; operators name tenant; filters cover actor, entity type/ID, correlation, `from`, `to`.
- Inverted range must reject `PLATFORM_AUDIT_RANGE_INVALID`; limit defaults to 50 within 1–200.
- CSV export must stream newest first, cap at `Platform:AuditExportMaxRows` (default 100,000) with `PLATFORM_AUDIT_EXPORT_LIMIT`, escape formula-leading cells, end with `row_count` and `sha256`.
- Financial, stock ledger, audit records must retain 10 years by default per tenant, stay readable.
- Tenant settings control `auditRetentionYears` from 1 to 30; the default is 10 years.
- Startup/daily purge must delete audit rows older than each tenant's configured retention in 5,000-row batches, excluding legal entities with `legalHold`.
- Purge must keep null-entity rows eligible, append per-tenant `audit.retention.purge` with actor `system:audit-retention`.

### Console interaction and shared scope
- Lifecycle boards must accept only documented next-state drops; invalid drops send no request.
- Board refresh must reproduce API state.
- Valid drops must call owning transition with card `If-Match`; API state wins; rejection keeps card with code/detail; conflict reloads.
- Reserved sales-order delivery and issued purchase-order receipt must open prefilled sheet; cancel changes nothing.
- Post must create one document, post under stable keys; retry reuses it.
- Chains `Issue & receive`, `Receive all`, `Fulfil order`, `Run order` must appear only with work, list steps in order before posting.
- Dialog must mark Done, Skipped when an earlier run posted it, Failed, Waiting; stop at first rejection, keep posted steps, name resolution, never bypass hold.
- Creator's purchase order awaiting approval must offer no chain; another member can approve, issue.
- Stock board must group positive balances by active location; drop available card elsewhere posts one `stock-transfers`; same-location drop sends no request.
- Transfer must stay `in_transit` until receipt on Transfers; receipt moves source to destination once, creates no second transfer.
- Status drop must post one `stock-dispositions` with status, quantity ≤ card quantity, reference ≤64 chars; server derives source status.
- Quality-hold release must verify `IQualityReferenceReader.VerifyDisposition`.
- Allowed moves must be `quality_hold`→`available`/`blocked`/`scrap`, `available`→`quality_hold`/`blocked`/`scrap`, `blocked`→`available`/`scrap`; `in_transit`, `scrap` offer none.
- Quality gate passed/failed drop must open result sheet for remaining characteristics of pinned plan revision; API derives status from values, not lane.
- Out-of-limit result must fail, open nonconformance; passed release must post `accept` with `appliesToStockStatus` `available`, releasing held quantity.
- Failed dispose must record dispositions per open nonconformance; client must derive no status or stock.
- Production run sheet must prefill remaining material, open operations at planned quantity, remaining output; no stock or report posts before Post run.
- Post run must issue material, report operations, report output once with stable keys; retry must not repeat posted steps.
- Completion must need separate `If-Match` confirmation; rejection keeps card.
- Sales tray must stay in client memory; customer click/drag selects; item click/drag adds base-UOM line at quantity 1 or increments. Compose sends no request.
- Create must send one `sales-orders` POST with explicit unit price, warehouse default location; rejection keeps tray.
- Drag actions must have focusable keyboard actions and menus with same status moves as gates.
- Screen readers must announce card, targets, result; focus follows visual order, traps in modals.
- Cancel, journal reversal, attachment deletion must confirm target, consequences; reversal needs reason, shows original entry number.
- `WorkspaceScope` must persist for session: chosen entity becomes module default; `entity` query preselects/updates.
- Inactive/invisible entities must fall back to first active; new session starts first active.
- Remembered scope is UI default only, not tenant or auth claim; server must authorize every request.

### Localization
- `id-ID` is the default culture and `en-US` is supported via request localization middleware and the cookie provider. `GET /culture/set?culture=id-ID|en-US&returnUrl=/local` writes the one-year `.AspNetCore.Culture` cookie, ignores unsupported culture values by falling back to `id-ID`, rejects external return URLs by redirecting to `/`, and redirects locally.
- Every supported culture ships its own complete `AppStrings` resource file (`AppStrings.resx` for `en-US`, `AppStrings.id-ID.resx` for `id-ID`) with identical key sets. Shell components use `IStringLocalizer<AppStrings>` and page, dialog, code-behind, and service copy uses `UiText.T`; `Display.Label` and `AppCatalog` resolve keys at render time. A missing key throws naming the key and the selected culture resources; localized values are never cached in static fields.
- Sign-in, not-found, problem alerts, authenticated shell chrome, and every business page use resources. The root document sets `lang` from the active UI culture. Razor literal nodes must not exceed 38.
- Dates must format `yyyy-MM-dd`; UTC timestamps `yyyy-MM-dd HH:mm 'UTC'`; numbers and quantities use `Display` with the active culture separators (`1.234,5` in `id-ID`, `1,234.5` in `en-US`); money uses `Display` currency symbol and separator rules.
- The user menu and sign-in page switch between `id-ID` and `en-US`; the active language persists through the culture cookie.
- Business modules must not embed locale layout; added locales, RTL need no logic or schema change.

## Contracts
|Contract|Direction|Counterpart|Meaning|
|---|---|---|---|
|`IDocumentNumbering`|Outbound|All modules|Allocates numbers.|
|`IPermissionEvaluator`|Outbound|Platform, modules|Evaluates permissions.|
|`IScopeAuthorizer`|Outbound|All modules|Enforces scope.|
|`IApprovalWorkflow`|Outbound|Modules|Resolves approvals.|
|`IAuditTrail`|Outbound|All modules|Appends audit.|
|`ILegalEntityDirectory`|Outbound|All modules|Resolves entity.|
|`IFacilityDirectory`|Outbound|Modules|Resolves facility.|
|`IWarehouseDirectory`|Outbound|Modules|Resolves warehouse.|
|`IDepartmentDirectory`|Outbound|Modules|Resolves department.|
|`IUserDirectory`|Outbound|Modules|Resolves email.|
|`IMembershipDirectory`|Outbound|Modules|Finds membership.|
|`IAttachmentDirectory`|Outbound|Modules|Resolves owner.|
|`IAttachmentEntityValidator`|Inbound|Owning modules|Validates entity.|
|`IOpenScopeTransactionReader`|Inbound|All modules|Lists open documents.|
|`IPostedJournalReader`|Inbound|Accounting|Reports posted journal.|
|`ITenantAccountingProvisioning`|Inbound|Accounting|Creates accounting.|
|`TenantProvisioned`|Outbound|Subscribers|Tenant created.|
|`TenantProvisioningRequested`|Outbound|Provisioning consumer, Accounting|Requests accounting.|
|`LegalEntityProvisioningRequested`|Outbound|Provisioning consumer, Accounting|Requests entity accounting.|
|`OrganizationStructureChanged`|Outbound|Subscribers|Reports structure change.|
|`DocumentSeriesConfigured`|Outbound|Subscribers|Reports series change.|
|`RoleAssignmentChanged`|Outbound|Subscribers|Reports assignment change.|
|`MembershipSuspended`|Outbound|Subscribers|Reports suspension.|
|`UserDeactivated`|Outbound|Subscribers|Reports deactivation.|
|`ApprovalConfigurationChanged`|Outbound|Subscribers|Reports config change.|
|`ApprovalBandChanged`|Outbound|Subscribers|Reports band change.|
|`TenantSettingsChanged`|Outbound|Subscribers|Reports settings change.|

## Non-functional constraints
### Performance and capacity
- Reference profile: one tenant, 10,000 items, 500 warehouses, 1,000,000 stock entries, 100 users.
- Reads must answer p95 ≤300 ms, p99 ≤900 ms, max ≤3 seconds under that profile.
- Financial and stock writes must answer p95 ≤800 ms, max ≤5 seconds, including Accounting and outbox.
- 200,000-line trial balances must answer p95 ≤5 seconds from aggregates; 200-line drill-downs ≤1 second, balanced.
- A 1,000-receipt backlog must drain ≤60 seconds without duplicate posting; outbox lag stays ≤60 seconds.
- Alert must fire when oldest undispatched outbox message exceeds 60 seconds with tenant, count, age; replay must not reapply.
- Three API instances must serve without session affinity or migration; instance loss fails only in-flight requests; p95 reads within 10 percent.
- One tenant must use ≤30 percent shared capacity and database pool.
- Requests must rate-limit by tenant claim or anonymous client IP via `RateLimit:PermitLimitPerMinute` (default 600/minute); excess returns 429 `Retry-After: 60`.
- API-key requests must also rate-limit per key by fixed minute window via `RateLimit:ApiKeyPermitLimitPerMinute` (default 120/minute); excess returns 429 `PLATFORM_API_KEY_RATE_LIMITED` with `Retry-After` seconds.

### Security and data protection
- Authentication, sessions, access control, input validation must meet OWASP ASVS Level 2.
- External endpoints must use TLS 1.2 or higher, redirect HTTP to HTTPS; credentials, keys, connection strings, Data Protection keys stay outside source control.
- Tax registration numbers, webhook secrets must use Data Protection with persisted, rotatable keys that decrypt prior ciphertext; database volumes, backups, attachments encrypt at rest.
- Release must fail on critical dependency vulnerabilities, or high vulnerabilities with known fix older than 30 days.
- Intra-module references must use database constraints; cross-module references validate by contract at write; nightly orphan check reports zero.

### Availability and recovery
- Monthly availability target is ≥99.99999 percent for the production topology of multi-replica stateless hosts, PostgreSQL synchronous replication with automated failover, and rolling zero-downtime deployments. The single-node Compose development profile is excluded from this target.
- Recovery point objective must be ≤5 minutes; recovery time objective ≤15 minutes.

### Accessibility and usability
- Core workflows must work keyboard-only with visual-order focus, no hover step, modal focus containment.
- Core workflows must meet WCAG 2.1 AA: contrast ≥4.5:1 (≥3:1 at ≥18 points), labeled inputs, announced errors.
- Destructive confirmations must name target and effects; validation errors return problem JSON with code, fields.

### Operations
- API and Web must emit JSON logs with correlation/tenant scopes, exclude secrets/personal data, retain 30 days searchable.
- `/health/live` must return 200 without dependencies; `/health/ready`, `/health/startup`, and `/health` must probe all nine module contexts within 3 seconds.
- Production runs API and Web with at least three replicas and a single worker replica; API replicas set `BackgroundWorkers:Enabled=false` and the worker sets it `true`, because periodic workers do not hold a cross-instance leader lock.
- Production migrations run in a pre-deploy Job using `--migrate-only`; production API replicas do not auto-migrate. Host Data Protection keys persist under `DataProtection:KeysPath`, shared by API and worker and separately for Web; the Web key ring mounts on shared storage.
- Readiness must return 200 `ready` only when dependencies are `ok`, else 503 `not_ready` with dependency statuses.
- Migrations must be forward-only, recorded per module; readiness reports pending.
- Rolling deployment must add no 5xx or dropped requests.
- With `Demo:Enabled` in Development, startup must seed one demo workspace idempotently via API: two legal entities, distinct base currencies, Flow documents per stage.
- Failure must log, leave API serving; non-Development/disabled seeding hold no demo data; sign-in shows no credentials, hint, prefilled value.
- Development console must render only in Development with `Demo:ShowDevPanel`, credentials; dock must sit bottom of every page, sign-in included. Starts collapsed, opens via dock/`Ctrl+Shift+D`, shows Accounts, Workspace, Health.
- Tabs must sign in seeded accounts, show copyable tenant/entity IDs, report live/ready.

### Compatibility and localization
- Each legal entity must use one base currency; amounts store ISO 4217; missing rate rejects `ACCOUNTING_CURRENCY_UNSUPPORTED`, unknown currency `MASTERDATA_CURRENCY_UNKNOWN`.
- Tax codes, rates, jurisdiction, report codes, routing accounts must be per-entity; second jurisdiction needs no schema change.
- `id-ID` and `en-US` ship, with `id-ID` as default; added locales, RTL need no business logic or schema change.
