# Master Data

## Scope

Master Data owns tenant-scoped master definitions. It covers items, categories, units, conversions, item settings, partners, profiles, addresses, contacts, payment terms, tax registrations, currencies, exchange rates, price lists, entries, and supplier prices. OpenAPI tag: `MasterData`.

Identity is tenant-scoped; settings, profiles, addresses, price lists, and supplier prices are entity-scoped. It owns no stock quantity, balance, posting, or journal amount. It queries Inventory, Procurement, and Sales. It does not own legal entities, warehouses, stock policy, tax codes, or accounting periods. It resolves prices through `IPriceResolver` and publishes outbox events. Master Data registers bulk CSV import handlers for units, items, business partners, price lists, and price-list entries.

## Domain model

### Aggregates

- `Item`: tenant identity with `code`, `name`, optional `description`, `itemType`, `baseUomCode`, optional `categoryId`, `lotTracked`, `serialTracked`, `expiryRequired`, optional `shelfLifeDays`, `isActive`, `createdAt`, and `updatedAt`. Response exposes `trackingPolicy`.
- `ItemBarcode`: item identifier with `type` (`gtin-8`, `gtin-12`, `gtin-13`, `gtin-14`, or `barcode`), normalized `value`, `isPrimary`, `version`, and `createdAt`. Values are unique per tenant; an item has at most one primary barcode.
- `ItemCategory`: `code`, `name`, optional `parentId`, `defaultTrackingPolicy`, `defaultReceiptStockStatus`, and `isActive`.
- `Uom`: `code`, `name`, and `isActive`.
- `ItemUomConversion`: item alternate unit with base-anchored eight-decimal `factor`.
- `ItemCompanySetting`: item and entity settings with `purchasable`, `sellable`, `stockManaged`, `defaultTaxCode`, `purchasingUomCode`, `purchasingTaxCode`, `buyerGroup`, `salesUomCode`, `priceListId`, `salesTaxCode`, `defaultWarehouseId`, `defaultStorageLocationId`, `receiptStockStatus`, `baseSalesPrice`, `basePurchasePrice`, `safetyStockQuantity`, `minimumOrderQuantity`, and `lotMultipleQuantity`.
- `PriceList`: legal-entity list with `code`, `name`, `currencyCode`, and `isActive`; unique code per entity.
- `PriceListEntry`: entry with `itemId`, base-unit `uomCode`, `unitPrice`, `effectiveFrom`, optional `effectiveTo`, and `isActive`; responses include its ordered quantity price breaks.
- `PriceBreak`: entry-scoped quantity threshold with `minimumQuantity`, break `unitPrice`, `version`, and UTC timestamps. Minimum quantities strictly increase within an entry and break prices are zero or greater.
- `SupplierItemPrice`: entity, supplier, and item price with base-unit `uomCode`, `unitPrice`, `currencyCode`, effective dates, and `isActive`.
- `Currency`: tenant currency with `code`, `minorUnits`, and `isActive`.
- `ExchangeRate`: tenant pair with `fromCurrency`, `toCurrency`, eight-decimal `rate`, and `effectiveFrom`.
- `BusinessPartner`: tenant identity with `code`, `name`, two-letter `countryCode`, `isCustomer`, `isSupplier`, `isActive`, optional intercompany `legalEntityId`, `createdAt`, and `updatedAt`.
- `BusinessPartnerBankAccount`: partner-owned bank account with `bankName`, `accountNumber`, `accountHolderName`, optional `branch`, `swiftCode`, and `currencyCode`, `isPrimary`, `isActive`, `version`, `createdAt`, and `updatedAt`. Account numbers are stored trimmed uppercase.
- `PartnerAddress`: address with `role`, `legalEntityId`, `line1`, optional `line2`, `city`, optional `postalCode`, `countryCode`, `isDefault`, and `isActive`.
- `PartnerContact`: contact with `name`, optional `email`, `phone`, and `role`, plus `isActive`.
- `CustomerProfile`: partner and entity profile with `creditLimit`, `paymentTermId`, `taxCode`, `salesCurrencyCode`, `priceListId`, `creditLimitReference`, and `isActive`.
- `SupplierProfile`: partner and entity profile with `paymentTermId`, `purchasingCurrencyCode`, `taxRegistrationId`, and `isActive`.
- `PaymentTerm`: terms with `code`, `name`, `netDays`, optional `discountDays`, `discountPercent`, `dueDateRule`, and `isActive`.
- `TaxRegistration`: partner row with `countryCode`, `taxType`, `registrationNumber`, and `isActive`. Numbers use data protection at rest when configured.
- `OutboxMessage`: event row with `id`, `tenantId`, `type`, JSON `payload`, `occurredAt`, `correlationId`, and optional `dispatchedAt`.

### States

- Rows use `isActive`; deactivated rows stay stored and readable.
- Bank accounts are active or inactive; an inactive account is never primary. A partner has at most one active primary account and one active account per account number.
- Item types are `raw_material`, `packaging`, `component`, `semi_finished`, `finished_good`, `consumable`, `service`, and `non_stock`.
- Tracking policies are `none`, `lot`, and `serial`; expiry needs `lot`; lot and serial are exclusive.
- Receipt stock statuses are `available` and `quality_hold`. Address roles are `billing`, `shipping`, and `registered`.
- Tax types are `VAT`, `EXCISE`, and `OTHER`. Due-date rules are `invoice_date` and `end_of_month`.
- Units reactivate through a dedicated route; price-list entries and supplier prices reactivate through their update routes.
- Partners, addresses, contacts, tax registrations, currencies, and profiles reactivate through update routes.

### Invariants

- Codes are unique per tenant for items, categories, units, partners, payment terms, and currencies on the trimmed uppercase value. Price-list codes are unique per tenant and entity.
- Tax registrations are unique per partner, country, and type; exchange rates per tenant, pair, and date.
- A code is never reused after deactivation; rows stay within their tenant and entity.
- An item has one base unit and one conversion per alternate unit.
- An item has one settings row per entity; a partner has one profile of each type per entity.
- A partner has one default address per entity and role.
- Price-list entries and supplier prices use positive prices, base currency, and non-overlapping active ranges per item, base unit, and pricing identity.
- Price breaks belong to one price-list entry, use at most 100 rows, ascending unique positive minimum quantities, and non-negative unit prices in the entry base unit.
- Master-data writes never change stock, balances, or journal amounts.
- Item shelf life is optional and lies between 1 and 36500 days when present.
- A partner's active bank accounts have unique normalized account numbers; a partner has at most one active primary bank account.

## Workflows

### Create and maintain an item
1. Administrator creates an item; system validates, stores active version 1, and publishes `ItemCreated`.
2. Administrator updates fields or tracking policy with `If-Match`; base unit, item type, tracking policy, and expiry requirement cannot change while stock movements or active purchase/sales documents reference the item.
3. Administrator deactivates with `If-Match`; system checks stock and open orders, then publishes `ItemDeactivated`.

 ### Maintain item barcodes and scan lookup
1. Administrator adds a barcode or GTIN to an active item; GTIN values are validated for length and GS1 check digit, custom barcodes are trimmed uppercase printable ASCII, and a duplicate tenant value returns `MASTERDATA_CODE_DUPLICATE`.
2. Setting a barcode primary clears the previous primary on the same item. Removing a barcode deletes the identifier and writes an audit entry.
3. Scanning calls `GET /api/v1/item-scan?code=...`; the lookup checks tenant barcodes first, then active item codes, and returns the active item plus match source. Unknown or inactive matches return 404 `PLATFORM_RESOURCE_NOT_FOUND`.
4. Receiving, picking, packing, cycle counts, and production reporting accept scan-or-type item input through the shared scanner and resolve to an item before applying the execution action.

### Maintain item categories
1. Administrator creates a category; system validates uniqueness, parent, and defaults.
2. Administrator updates or deactivates with `If-Match`; update rejects parent cycles.

### Maintain units and conversions
1. Administrator creates a unit; system stores it active and unique. Update, deactivate, and reactivate use `If-Match` and return `ETag`.
2. Administrator sends item, base unit path, alternate unit, and factor; system validates and stores one conversion.
3. System publishes `UomConversionChanged`; administrator replaces or deletes the conversion with `If-Match`.

### Maintain item company settings
1. Administrator supplies settings for an item and entity in scope.
2. System validates references, creates version 1 without `If-Match`, or updates with `If-Match`.

### Maintain business partners, addresses, and contacts
1. Administrator creates a partner with optional addresses and contacts; system stores one identity row.
2. Administrator patches the partner with `If-Match`; system guards role flags against active profiles and blocks deactivation while open AR/AP or active documents reference the partner.
3. Administrator adds, updates, or deactivates addresses and contacts.
4. Administrator adds, updates, or deletes bank accounts; a primary account clears the previous primary in the same transaction, and partner detail responses include the accounts.

### Maintain item shelf life
1. Administrator creates an item with optional `shelfLifeDays` between 1 and 36500, or patches it with `If-Match`; explicit null clears the value.
2. Item snapshots and responses expose `shelfLifeDays` so Inventory can derive lot expiry when a receipt or production output line omits an explicit expiry.

### Maintain customer and supplier profiles
1. Actor selects an active partner with matching role and puts the profile for an entity.
2. System validates references and stores the profile.

### Maintain payment terms
1. Administrator enters terms; system validates code, days, discount, and rule.
2. Administrator updates or deactivates with `If-Match`; deactivation is blocked while active profiles reference the term, and the update publishes `PaymentTermsChanged`.

### Maintain tax registrations
1. Administrator enters partner, country, tax type, and number; system validates and stores it.
2. Administrator updates or deactivates with `If-Match`.

### Maintain currencies and exchange rates
1. Administrator creates a currency; system validates ISO 4217 code, minor units, and uniqueness.
2. Administrator updates, reactivates, or deactivates with `If-Match`, and records or corrects exchange rates.

### Maintain price lists and supplier item prices
1. Administrator creates a legal-entity price list in base currency and adds dated entries with optional quantity price breaks.
2. System normalizes prices and breaks to the item base unit, persists breaks atomically with the entry, and rejects overlapping active ranges.
3. Administrator records supplier prices and deactivates price-list rows with `If-Match`. Updating an entry with `breaks` replaces the set under the entry version check and increments the entry version.

### Resolve sales and purchase prices
1. Sales calls `IPriceResolver.ResolveSales(PriceQuery)` with item, entity, partner, date, optional unit, and requested quantity.
2. Resolver tries the customer profile price list, then settings price list, then `BaseSalesPrice` with source `item_base`.
3. For a matching entry, resolver converts the requested quantity to the entry unit and selects the highest break whose `minimumQuantity` is at or below that quantity, otherwise the entry `unitPrice`; it returns the price-list code and selected break minimum for audit.
4. Procurement calls `ResolvePurchase`; supplier pricing ignores quantity breaks and tries the latest supplier price with source `supplier`, then `BasePurchasePrice` with source `item_default`.

### Import master data in bulk
1. Administrator previews `masterdata.uoms`, `masterdata.items`, `masterdata.partners`, `masterdata.price_lists`, or `masterdata.price_list_entries` through the Platform bulk-import framework.
2. Each handler validates row values with the same rules as its create endpoint, batches reference lookups across the file, and reports per-row `ImportIssue` values without writing records.
3. Commit repeats validation inside the Master Data transaction, inserts all valid rows, writes creation audits, and emits `ItemCreated` or `BusinessPartnerUpdated` outbox events where the create endpoint does.

## Rules

### Authorization, scope, and concurrency

- Every operation needs an authenticated tenant session; client tenant identifiers must not change scope.
- `masterdata.item.read` grants item, category, unit, settings, pricing, currency, exchange-rate, and supplier-price reads.
- `masterdata.item.manage` grants writes for items, settings, pricing, currencies, and exchange rates.
- `masterdata.uom.manage` grants unit and conversion writes. `masterdata.category.manage` grants category writes.
- `masterdata.partner.read` grants partner, profile, address, contact, and tax-registration reads. `masterdata.partner.manage` grants their writes.
- `masterdata.payment-term.read` grants term reads. `masterdata.payment-term.manage` grants term writes.
- Legal-entity operations confirm tenant ownership and caller scope. A foreign entity returns `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- An entity outside caller scope returns `PLATFORM_SCOPE_FORBIDDEN`; a missing entity returns `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- Versioned updates and deactivations need `If-Match`; a missing header returns `PLATFORM_PRECONDITION_REQUIRED`.
- A stale or non-matching version returns `PLATFORM_CONCURRENCY_CONFLICT`. Mutations increment version and return it in `ETag`.
- No-change requests return current row and version; writes append an audit entry through `IAuditTrail`.
- Lists without an entity filter hide rows outside caller scope; address lists filter by readable entity.

### Codes and values

- A code trims and uppercases, uses 1 to 32 ASCII letters, digits, dot, underscore, or hyphen, or returns `MASTERDATA_CODE_INVALID`.
- Duplicate codes in their uniqueness scope return `MASTERDATA_CODE_DUPLICATE`.
- A name is non-empty after trim and at most 200 characters unless a smaller limit applies; invalid names return `MASTERDATA_VALUE_INVALID`.
- A description trims empty text to null and must not exceed 2000 characters.
- A country code has two ASCII letters and stores uppercase; invalid codes return `MASTERDATA_VALUE_INVALID`.
- Item settings prices are non-negative, price-list and supplier prices are positive, all are below 100,000,000,000,000 and rounded to four decimals away from zero; invalid prices return `MASTERDATA_VALUE_INVALID`.
- A date range has `effectiveTo` on or after `effectiveFrom`; invalid ranges return `MASTERDATA_VALUE_INVALID`.

### Items

- `shelfLifeDays` is optional on creation and must be an integer from 1 to 36500, else `MASTERDATA_VALUE_INVALID`; item update accepts explicit null to clear it and preserves the stored value when omitted.
- An item type outside the eight values returns `MASTERDATA_ITEM_TYPE_UNKNOWN`.
- Creation needs an active base unit (`MASTERDATA_UOM_UNKNOWN`) and an active category when supplied (`MASTERDATA_CATEGORY_NOT_FOUND`).
- Omitted tracking policy inherits category `defaultTrackingPolicy`, otherwise `none`.
- Tracking policy outside `none`, `lot`, or `serial` returns `MASTERDATA_TRACKING_POLICY_INVALID`.
- `expiryRequired=true` needs policy `lot`; other combinations return `MASTERDATA_TRACKING_POLICY_INVALID`.
- Creation stores `isActive=true`, version 1, and publishes `ItemCreated` in the same transaction.
- Item update needs `If-Match` and one mutable field; an empty patch returns `MASTERDATA_VALUE_INVALID`.
- Item update validates active base units, item type, and expiry; explicit null clears `description` and `categoryId`; no change returns the current item without an event.
- A base-unit change needs an active unit and returns `MASTERDATA_BASE_UOM_LOCKED` while stock movements or conversions exist; active documents also return `MASTERDATA_ITEM_IN_USE`.
- Item update increments version and publishes `ItemUpdated` with the before snapshot when a field changes.
- Tracking-policy change needs `If-Match` and validates policy and expiry; no change returns the current item.
- Tracking-policy or expiry-requirement change with any stock ledger entry returns `MASTERDATA_TRACKING_POLICY_LOCKED`, and active documents return `MASTERDATA_ITEM_IN_USE`; success increments version and publishes `ItemUpdated`.
- Item deactivation needs `If-Match`; an already inactive item returns unchanged.
- Deactivation returns `MASTERDATA_ITEM_IN_USE` for non-zero on-hand or in-transit stock in any settings entity, or any open purchase-order or sales-order line.
- Deactivation clears `isActive`, increments version, and publishes `ItemDeactivated` with the before snapshot.
- Item GET with `legalEntityId` authorizes the entity and returns it with that entity settings or null.
- Item list with `legalEntityId` authorizes the entity and returns only items with settings for it.
- Item list with `sellable=true` needs `legalEntityId`, filters on `sellable=true`, or returns `MASTERDATA_SETTINGS_SCOPE_INVALID` when missing.
- Inactive items cannot enter new price-list entries or supplier prices; the save returns `MASTERDATA_VALUE_INVALID`.

### Item categories

- Omitted defaults are `defaultTrackingPolicy=none` and `defaultReceiptStockStatus=available`.
- A category parent must be active; a missing parent returns `MASTERDATA_CATEGORY_NOT_FOUND`.
- Category update and deactivation need `If-Match`; update needs at least one field. An explicit null `parentCategoryId` clears the parent.
- A self-parent or descendant parent returns `MASTERDATA_CATEGORY_CYCLE`.
- Items without tracking policy inherit the category default. Item settings without receipt status inherit the category default.

### Units and conversions

- Unit creation needs valid code and name of 1 to 80 characters; a duplicate code returns `MASTERDATA_CODE_DUPLICATE`. Update, deactivate, and reactivate require `If-Match`; update validates code uniqueness and active references.
- Deactivation rejects units referenced by any item base unit, item company setting, item conversion, or active purchase/sales document line with `MASTERDATA_UOM_IN_USE`; reactivation changes only `isActive`.
- Conversion writes need an active base unit and a tenant item; the path unit must equal the item base unit.
- A missing base unit, item, or specified conversion returns `MASTERDATA_CONVERSION_NOT_FOUND`.
- Conversion units must differ and include the base unit; other pairs return `MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED`.
- `fromUom` defaults to the path base unit; one unit must be base and the other the stored alternate.
- Factor is a decimal string above zero with at most eight decimals; invalid factors return `MASTERDATA_CONVERSION_FACTOR_INVALID`.
- A base-last request inverts the factor to eight decimals away from zero; non-invertible factors return `MASTERDATA_CONVERSION_FACTOR_INVALID`.
- The stored factor must round-trip 10 alternate units within `0.000001`; a larger deviation returns `MASTERDATA_CONVERSION_ROUNDTRIP_MISMATCH`.
- The alternate unit must be active in the tenant catalog; a missing unit returns `MASTERDATA_UOM_UNKNOWN`.
- One conversion exists per item and alternate unit; a duplicate returns `MASTERDATA_CONVERSION_DUPLICATE`.
- Conversion create and update publish `UomConversionChanged` with `deleted=false`; update increments version when the factor changes.
- Conversion delete needs base unit path, `itemId`, and `toUom`; it removes the row and publishes `UomConversionChanged` with `deleted=true`.
- Conversion list returns conversions of items whose base unit equals the path unit.
- `IUomConverter.Convert` returns equal units unchanged and needs an item plus an anchored base-to-alternate pair.
- `IUomConverter.Convert` returns `MASTERDATA_CONVERSION_NOT_FOUND` for a missing item or conversion and `MASTERDATA_CONVERSION_CHAIN_UNSUPPORTED` for an unanchored pair; results round to eight decimals away from zero.

### Item company settings

- Settings GET by query returns the item and entity settings or null; a missing query returns `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- Settings GET by path returns the row only; an absent row returns `PLATFORM_RESOURCE_NOT_FOUND`.
- Settings PUT needs `purchasable`, `sellable`, and `stockManaged`; other fields are optional and omitted or null values clear stored optional fields. Negative base prices return `MASTERDATA_VALUE_INVALID`.
- Tax codes must be active in the entity tax-code catalog; a miss returns `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- Purchasing and sales units must be active tenant units; a missing unit returns `MASTERDATA_UOM_UNKNOWN`.
- A unit different from the item base unit needs an item conversion; a missing conversion returns `MASTERDATA_CONVERSION_MISSING`.
- `buyerGroup` is optional text of at most 64 characters.
- A supplied price list must be active and belong to the entity; a mismatch returns `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- A warehouse must belong to the entity and be active. A location must be active and belong to the warehouse.
- A location without a warehouse must belong to an active entity warehouse; a mismatch returns `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- A supplied receipt status is `available` or `quality_hold`; omitted status inherits category default, or null without a category.
- Base prices need an active entity base currency; otherwise return `MASTERDATA_CURRENCY_UNKNOWN`.
- Planning quantities are non-negative with at most six decimals.
- Settings creation needs no `If-Match`; a concurrent duplicate returns `PLATFORM_CONCURRENCY_CONFLICT`.
- Settings update needs `If-Match` and increments version on change; a no-change update returns the current row and version.

### Business partners

- Partner creation needs code, name, and country. Omitted role flags default to false; the partner starts active.
- A supplied `legalEntityId` must belong to the tenant; a missing entity returns `PLATFORM_RESOURCE_NOT_FOUND`.
- Nested addresses and contacts follow their rules; a duplicate request default address returns `MASTERDATA_ADDRESS_DEFAULT_CONFLICT`.
- Partner creation stores one identity row and publishes `BusinessPartnerUpdated` in the same transaction.
- Partner responses include `isCustomer`, `isSupplier`, `hasCustomerProfile`, `hasSupplierProfile`, `createdAt`, `updatedAt`, `version`, and `legalEntityId`; the partner detail response also includes `bankAccounts`.
- Partner patch needs `If-Match`, at least one field, and authorizes a newly supplied linked entity; explicit null `legalEntityId` clears the link. Partner codes are unique per tenant.
- Partner deactivation is blocked with `MASTERDATA_PARTNER_IN_USE` (409) while open receivable/payable balances or active procurement/sales documents reference the partner.
- Clearing `isCustomer` while an active customer profile exists returns `MASTERDATA_PARTNER_PROFILE_REQUIRED`.
- Clearing `isSupplier` while an active supplier profile exists returns `MASTERDATA_PARTNER_PROFILE_REQUIRED`; inactive profiles do not block clearing.
- Partner patch increments version and publishes `BusinessPartnerUpdated` with the before snapshot when a field changes.
- Partner list with `legalEntityId` authorizes the entity and, unfiltered, returns partners with an active customer or supplier profile.
- Partner list with `customer=true` or `supplier=true` needs `legalEntityId` and filters on the matching active profile; a missing entity returns `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- Both roles share one partner identity row; profile creation never creates another partner row.

### Partner addresses and contacts

- Address create and update need an entity, `line1` of 1 to 200 characters, `city` of 1 to 120 characters, and a two-letter country code.
- Address `line2` is at most 200 characters; `postalCode` is at most 20 characters.
- Role outside `billing`, `shipping`, or `registered` returns `MASTERDATA_ADDRESS_ROLE_INVALID`; a registered address is never default.
- Both default billing and shipping flags on one address return `MASTERDATA_ADDRESS_DEFAULT_CONFLICT`.
- A second default address for a partner, entity, and role returns `MASTERDATA_ADDRESS_DEFAULT_CONFLICT`.
- Address update needs `If-Match` and at least one field; changing entity authorizes old and new scopes.
- Address deactivation needs `If-Match`, authorizes the entity, and clears `isDefault` and `isActive`.
- Contact creation needs a name of 1 to 120 characters and at least one of email or phone.
- Email needs non-empty local and domain parts around `@`, no whitespace or comma, and at most 254 characters.
- Phone allows ASCII digits, `+`, `-`, `(`, `)`, space, and dot only, with at most 32 characters.
- Contact role is optional text of at most 32 characters; invalid email, phone, or role returns `MASTERDATA_VALUE_INVALID`.
- Contact update needs `If-Match`, at least one field, and a final email or phone. Contact deactivation needs `If-Match`.
- Address and contact writes publish `BusinessPartnerUpdated` in the same transaction.

### Business partner bank accounts

- List and single-account reads need `masterdata.partner.read`; create, patch, and delete need `masterdata.partner.manage`.
- Every operation resolves the tenant from the session and requires the partner in that tenant; a missing or cross-tenant partner returns `PLATFORM_RESOURCE_NOT_FOUND` (404). A bank account must belong to the partner and tenant, else 404.
- Create and patch validate `bankName` (1 to 120 characters), `accountNumber` (1 to 64 characters, trimmed uppercase), `accountHolderName` (1 to 200 characters), optional `branch` (at most 120 characters), optional `swiftCode` (8 or 11 characters with six leading ASCII letters and the rest alphanumeric, stored uppercase), and optional `currencyCode` (three ISO letters active in the tenant currency catalog, else `MASTERDATA_CURRENCY_UNKNOWN`). Invalid values return `MASTERDATA_VALUE_INVALID`.
- Active accounts are unique per partner and normalized account number; creating or activating a duplicate returns `MASTERDATA_BANK_ACCOUNT_DUPLICATE` (409).
- At most one active primary account exists per partner. Creating or patching an account as primary clears `isPrimary` on every other account of the partner in the same transaction and increments their versions. An inactive account cannot be primary, and deactivating a primary account clears the flag.
- Create returns 201 with `ETag`; list uses cursor pagination ordered by ID; get returns `ETag`; patch requires `If-Match`, increments version, and returns the updated row and `ETag`; delete requires `If-Match` and removes the row with 204. A stale version returns `PLATFORM_CONCURRENCY_CONFLICT`.
- Bank account writes append audit entries and publish `BusinessPartnerUpdated` in the same transaction, like the other partner subresources. Partner detail responses include `bankAccounts` ordered primary first, then creation time and ID.
- No commercial module consumes partner bank accounts yet.

### Customer and supplier profiles

- Profile GET needs `masterdata.partner.read` and an existing partner.
- Without `legalEntityId`, GET returns the sole profile; multiple profiles return `MASTERDATA_SETTINGS_SCOPE_INVALID`, and none returns `PLATFORM_RESOURCE_NOT_FOUND`.
- Profile PUT needs `masterdata.partner.manage`, an active partner, and the matching role. Missing role returns `MASTERDATA_PARTNER_PROFILE_REQUIRED`; inactive partner returns `MASTERDATA_PARTNER_INACTIVE`.
- Profile entity comes from query or body; conflicting or missing values return `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- Profile entity must belong to the tenant and caller scope under `masterdata.partner.manage`.
- A payment term id must reference an active tenant term; a code must resolve to an active tenant term.
- Absent or inactive payment terms return `MASTERDATA_PAYMENT_TERM_UNKNOWN`; conflicting id and code return `MASTERDATA_VALUE_INVALID`.
- Customer `taxCode` must be active in the entity tax-code catalog; a miss returns `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- Profile currency must be active in the tenant catalog; an absent or inactive code returns `MASTERDATA_CURRENCY_UNKNOWN`.
- Customer `priceListId` must be active and belong to the entity; a mismatch returns `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- Customer `creditLimit` is non-negative with at most two decimals; `creditLimitReference` is at most 64 characters.
- Supplier `taxRegistrationId` must be active, belong to the partner, and match the entity country; a mismatch returns `MASTERDATA_TAX_REGISTRATION_MISMATCH`.
- Profile creation needs no `If-Match`; profile update needs `If-Match` and increments version.
- Omitted `isActive` preserves the existing value or defaults to true. PUT replaces supplied fields and clears omitted optional fields.
- Profile PUT publishes `BusinessPartnerUpdated`. Customer responses include `paymentTermCode` and `dueDatePreview`; supplier responses include `paymentTermCode`.
- Profile reads keep an inactive stored term code.

### Payment terms

- Payment-term creation needs valid unique code, non-empty name, net days from 0 to 365, and rule `invoice_date` or `end_of_month`.
- A net-day or rule failure returns `MASTERDATA_PAYMENT_TERMS_INVALID`; a missing name returns `MASTERDATA_VALUE_INVALID`.
- Discount days and percent must both exist or both be omitted; a partial pair returns `MASTERDATA_PAYMENT_TERMS_INVALID`.
- Discount days are 0 to net days inclusive; percent rounds to four decimals and is 0 to 100 inclusive.
- A bad discount pair returns `MASTERDATA_PAYMENT_TERMS_INVALID`.
- `discountPercentage` is a text alias for `discountPercent`, parsing a decimal number with optional trailing `%`.
- Conflicting percent fields return `MASTERDATA_PAYMENT_TERMS_INVALID`.
- Payment-term update needs `If-Match` and at least one field; any discount input needs both discount fields, and explicit null on both clears the discount.
- Payment-term deactivation is blocked while active customer or supplier profiles reference the term with `MASTERDATA_PAYMENT_TERM_IN_USE`.
- Payment-term deactivation needs `If-Match`; an already inactive term returns unchanged.
- Create, update, and deactivation publish `PaymentTermsChanged` in the same transaction.
- Inactive terms remain readable but must not be selectable for new profile saves.
- An `invoice_date` due date equals invoice date plus net days.
- An `end_of_month` due date equals the last day of the month containing invoice date plus net days.

### Tax registrations

- Tax registration creation needs an existing active partner; an inactive partner returns `MASTERDATA_PARTNER_INACTIVE`.
- Tax type outside `VAT`, `EXCISE`, `OTHER`, `NPWP`, or `NIK` returns `MASTERDATA_TAX_TYPE_INVALID`.
- A German `VAT` number has 9 digits with or without leading `DE`; the system stores `DE` plus the 9 digits.
- Indonesian `NPWP` has 15 or 16 digits after removing dot, hyphen, and space; `NIK` has exactly 16 digits. Both store digits only; `NPWP`/`NIK` outside `ID` fail `MASTERDATA_TAX_NUMBER_INVALID` with `fields.taxType`.
- An Indonesian `VAT`, `EXCISE`, or `OTHER` number has 15 or 16 digits after removing dot, hyphen, and space; the system stores only digits.
- Other numbers have 4 to 32 uppercase letters, digits, hyphen, or dot; malformed numbers return `MASTERDATA_TAX_NUMBER_INVALID`.
- Duplicate partner, country, and tax type registrations return `MASTERDATA_TAX_REGISTRATION_DUPLICATE`.
- Tax registration update needs `If-Match`, at least one field, and revalidates the resulting number.
- Tax registration deactivation needs `If-Match`; already inactive rows return unchanged.
- Tax registration create, update, and deactivation publish `BusinessPartnerUpdated` in the same transaction.

### Currencies and exchange rates

- A tenant with no currencies receives seeded rows: `USD`, `EUR`, `IDR`, `GBP`, `SGD`, `AUD`, and `CNY` with 2 minor units, and `JPY` with 0.
- Seeding runs before any currency or exchange-rate operation.
- Currency creation needs a three-letter alphabetic ISO 4217 code; invalid codes return `MASTERDATA_CURRENCY_INVALID`.
- Creation minor units default to 2 and must be 0 to 3; invalid values return `MASTERDATA_VALUE_INVALID`.
- Duplicate currency codes return `MASTERDATA_CODE_DUPLICATE`; new currencies start active unless `isActive` is false.
- Currency update needs `If-Match` and at least one of `minorUnits` or `isActive`; missing both returns `MASTERDATA_VALUE_INVALID`.
- Update minor units must be 0 to 4; invalid values return `MASTERDATA_VALUE_INVALID`.
- Update can set `isActive=true` to reactivate; a no-change update returns current row and version.
- Currency deactivation needs `If-Match` and stores `isActive=false` with an incremented version; already inactive rows return unchanged.
- Deactivated currencies remain readable; new assignments needing an active currency reject them with `MASTERDATA_CURRENCY_UNKNOWN`.
- Currency validation needs a three-letter alphabetic code active in the tenant catalog; invalid or absent codes return `MASTERDATA_CURRENCY_UNKNOWN`.
- Exchange-rate creation needs both currencies active and different; failure returns `MASTERDATA_CURRENCY_UNKNOWN` or `MASTERDATA_VALUE_INVALID`.
- Rate is a positive decimal string rounded to eight decimals; `effectiveFrom` uses `yyyy-MM-dd`; invalid values return `MASTERDATA_VALUE_INVALID`.
- Exchange rates are unique per tenant, pair, and date; duplicates return `MASTERDATA_CODE_DUPLICATE`.
- Exchange-rate update needs `If-Match` and changes only `rate`; missing header returns `PLATFORM_PRECONDITION_REQUIRED`, stale version returns `PLATFORM_CONCURRENCY_CONFLICT`.
- `IExchangeRateReader.GetRateAsync` returns 1 for equal currencies; otherwise the latest rate with `effectiveFrom` on or before the date, or null.
- Exchange-rate list supports `fromCurrency` and `toCurrency` filters and cursor pagination.

### Price lists and price-list entries

- Price-list creation needs an entity in scope, valid unique code, name of 1 to 200 characters, and currency.
- Omitted currency defaults to the entity base currency; the currency must be active and equal that base currency.
- Inactive or absent currency returns `MASTERDATA_CURRENCY_UNKNOWN`; a different currency returns `MASTERDATA_VALUE_INVALID`.
- Duplicate price-list codes in one entity return `MASTERDATA_CODE_DUPLICATE`.
- Price-list list authorizes a supplied `legalEntityId`; without a filter it hides lists outside caller scope.
- Price-list deactivation needs `If-Match`, authorizes the entity, clears `isActive`, and increments version.
- Entries need an existing active list and entity in scope; an inactive list returns `MASTERDATA_VALUE_INVALID`.
- The list currency must be active and equal the entity base currency at entry creation.
- Entry item must exist and be active; a missing or inactive item returns `MASTERDATA_VALUE_INVALID`.
- Entry `unitPrice` is a positive price rounded to four decimals.
- Entry `uomCode` defaults to the item base unit; a different unit must be active and have an item conversion.
- An absent unit returns `MASTERDATA_UOM_UNKNOWN`; a missing conversion returns `MASTERDATA_CONVERSION_MISSING`.
- A non-base price multiplies by the conversion factor; the system stores base unit code and rounded base-unit price. Break unit prices and minimum quantities submitted with a non-base entry unit convert to the stored base unit with the same factor before validation.
- `effectiveFrom` is required and `effectiveTo` must not precede it.
- Optional entry `breaks` accepts at most 100 rows of `minimumQuantity` and `unitPrice`. Minimum quantities must be positive, rounded to six decimals, and strictly increasing without duplicates or overlaps; break prices are zero or greater, rounded to four decimals. Invalid break sets return `MASTERDATA_PRICE_BREAK_INVALID` (422) with fields.
- Entry creation persists breaks atomically with the entry. Entry update treats an explicit `breaks` array or null as the replacement set (null or empty clears), requires `If-Match`, increments entry version, writes audit snapshots with breaks, and preserves stored breaks when `breaks` is omitted. A no-change update returns the current entry and version.
- Active entries must not overlap another active entry for the same list, item, and base unit; overlap returns `MASTERDATA_PRICE_WINDOW_OVERLAP` (422). An inactive price row skips overlap checks.
- A database exclusion constraint enforces non-overlapping active entry ranges per list, item, and base unit.
- Entry update, deactivation, and reactivation need `If-Match`; update authorizes the list entity, validates dates, price, unit, overlap, and breaks, and increments version. Already inactive deactivation returns unchanged.

### Supplier item prices

- Supplier price creation needs an entity in scope, non-empty `supplierId`, and non-empty `itemId`.
- Supplier must exist, carry `isSupplier=true`, be active, and hold an active supplier profile for the entity.
- Missing supplier role or active profile returns `MASTERDATA_PARTNER_PROFILE_REQUIRED`; inactive partner returns `MASTERDATA_PARTNER_INACTIVE`.
- Item must exist and be active; a missing or inactive item returns `MASTERDATA_VALUE_INVALID`.
- Currency defaults to the entity base currency, must be active, and must equal that base currency.
- Inactive or absent currency returns `MASTERDATA_CURRENCY_UNKNOWN`; a different currency returns `MASTERDATA_VALUE_INVALID`.
- Price and unit normalization follows entry rules, including base-unit storage and conversion errors.
- Active supplier prices must not overlap another active price for the tenant, entity, supplier, item, base unit, and currency; overlap returns `MASTERDATA_PRICE_WINDOW_OVERLAP` (422). An inactive price row skips overlap checks.
- A database exclusion constraint enforces non-overlapping active supplier price ranges.
- Supplier price update, deactivation, and reactivation need `If-Match`; update authorizes the entity and validates price, dates, units, currency, and overlap. Already inactive deactivation returns unchanged.
- Supplier price list supports optional `legalEntityId`, `supplierId`, and `itemId` filters; without `legalEntityId` it hides rows outside caller scope.

### Price resolution

- `PriceQuery` carries tenant, entity, partner, item, date, optional unit, and optional quantity. `ResolvedPrice` carries price, currency, source, reference id, optional price-list code, and optional selected break minimum quantity.
- Sources are `price_list`, `item_base`, `supplier`, and `item_default`.
- Resolve methods need an existing tenant item and item settings for the entity; missing item returns `PLATFORM_RESOURCE_NOT_FOUND`, missing settings return `MASTERDATA_ITEM_SETTINGS_MISSING`.
- The entity must belong to the tenant; a miss returns `MASTERDATA_SETTINGS_SCOPE_INVALID`.
- `ResolveSales` validates the query unit or, when blank, settings `salesUomCode`; a non-base unit needs a conversion or `MASTERDATA_CONVERSION_MISSING`.
- `ResolvePurchase` validates only the query unit; a non-base unit needs a conversion or `MASTERDATA_CONVERSION_MISSING`.
- Sales candidates are the active customer profile price list for the partner and entity, then settings `priceListId` when different.
- A candidate price list must be active and match the entity; otherwise the resolver skips it.
- The first candidate with a matching active entry covering the item and date returns its list currency, source `price_list`, entry id, and price-list code.
- When the query carries a quantity, the resolver converts it from the requested unit (or the settings sales unit/item base unit) to the entry unit through item conversions; a missing conversion returns `MASTERDATA_CONVERSION_MISSING`. Without a quantity the entry `unitPrice` applies.
- The selected price is the highest break whose `minimumQuantity` is at or below the converted quantity in the entry unit, returning its `unitPrice` and `minimumQuantity`; otherwise the entry `unitPrice` applies with no selected break.
- The resolver selects the latest `effectiveFrom`, then the latest id.
- Without an entry, non-null `baseSalesPrice` returns rounded price, entity base currency, source `item_base`, settings id, and null price-list code and break minimum.
- Without entry or base price, `ResolveSales` returns `SALES_PRICE_NOT_FOUND`.
- `ResolvePurchase` selects the latest active effective supplier price covering the entity, partner as supplier, item, and date.
- A match returns price, stored currency, source `supplier`, and price id; selection uses latest `effectiveFrom`, then latest id.
- Without a supplier price, non-null `basePurchasePrice` returns rounded price, entity base currency, source `item_default`, and settings id.
- Without supplier price or base price, `ResolvePurchase` returns `PROCUREMENT_PRICE_NOT_FOUND`.
- The resolver must not mutate master data or documents.

### Bulk import handlers
- `masterdata.uoms` requires `masterdata.uom.manage`; columns `code,name`; rejects duplicate codes within the file or tenant; creates active units and `uom.create` audits.
- `masterdata.items` requires `masterdata.item.manage`; columns `code,name,itemType,baseUom,categoryCode,trackingPolicy,expiryRequired,shelfLifeDays,description`; required `code,name,itemType,baseUom`. It validates active base unit and category, file/tenant code uniqueness, tracking policy, expiry/lot compatibility, and shelf life 1-36500 days; creates active items, `item.create` audits, and `ItemCreated` events.
- `masterdata.partners` requires `masterdata.partner.manage`; columns `code,name,countryCode,isCustomer,isSupplier,legalEntityId`; required `code,name,countryCode`. It validates the country code, existing legal entity link, and file/tenant code uniqueness; creates active partners, `business-partner.create` audits, and `BusinessPartnerUpdated` events.
- `masterdata.price_lists` requires `masterdata.item.manage`; columns `legalEntityId,code,name,currencyCode`; required `legalEntityId,code,name`. It authorizes the legal entity, requires an active base-currency match (defaulting to the entity base currency), rejects duplicate code per legal entity, and creates active price lists with `price-list.create` audits.
- `masterdata.price_list_entries` requires `masterdata.item.manage`; columns `legalEntityId,priceListCode,itemCode,uomCode,unitPrice,effectiveFrom,effectiveTo,isActive`; required `legalEntityId,priceListCode,itemCode,unitPrice,effectiveFrom`. It authorizes the entity, requires an active price list and item in matching base currency, normalizes alternate units to the base unit, rejects overlapping active file/existing ranges per list, item, and unit, and creates entries with `price-list.entry.create` audits.
- Preview validation in these handlers is read-only; currency-catalog seeding occurs only when committing price-list or price-list-entry imports, matching the lazy catalog behavior of their create endpoints.
- Handler import transactions add rows plus module outbox events atomically; audit entries append before committing the module transaction. A commit-time race on uniqueness or a price-window exclusion constraint surfaces as a handler rejection and fails the job.

### Events and outbox

- Each event inserts one `OutboxMessage` with a new event id in the same transaction as the entity change.
- Payloads use camelCase and include `eventId`, `tenantId`, and the entity snapshot.
- Item events include the item snapshot (including `shelfLifeDays`) and optional `before` snapshot; deactivation carries `active=false`.
- Partner events include identity fields, role flags, active flag, and optional `before` snapshot.
- The module publishes `ItemCreated`, `ItemUpdated`, `ItemDeactivated`, `BusinessPartnerUpdated`, `UomConversionChanged`, and `PaymentTermsChanged`.
- Category, settings, pricing, currency, and exchange-rate writes publish no outbox event.

## Contracts

| Contract or event | Direction | Counterpart | Meaning |
|---|---|---|---|
| `ItemCreated` | Outbound | Platform outbox/webhooks | Item snapshot. |
| `ItemUpdated` | Outbound | Platform outbox/webhooks | Item snapshot with before. |
| `ItemDeactivated` | Outbound | Platform outbox/webhooks | Item snapshot, active false, before. |
| `BusinessPartnerUpdated` | Outbound | Platform outbox/webhooks | Partner identity, roles, active flag, optional before. |
| `UomConversionChanged` | Outbound | Platform outbox/webhooks | Conversion id, item, code, units, factor, deleted flag. |
| `PaymentTermsChanged` | Outbound | Platform outbox/webhooks | Term fields and active flag. |
| `IItemCatalog` | Outbound | Inventory, Procurement, Sales, Manufacturing, Quality | Item snapshots including `shelfLifeDays`, settings; errors `PLATFORM_RESOURCE_NOT_FOUND`, `MASTERDATA_ITEM_SETTINGS_MISSING`. |
| `IUomConverter` | Outbound | Inventory, Procurement, Sales, Manufacturing, Quality | Base-to-alternate conversion; eight-decimal rounding. |
| `IPriceResolver` | Outbound | Sales, Procurement | `ResolveSales`, `ResolvePurchase` returning `ResolvedPrice`. |
| `IPaymentTermsDirectory` | Outbound | Accounting | `Find` returns snapshot with due date. |
| `ICustomerCreditSettings` | Outbound | Accounting, Sales | Credit limit, term code, active flag, tax registration preferring partner country, or null. |
| `IBusinessPartnerDirectory` | Outbound | Accounting, Procurement, Sales | Active partner snapshot; inactive returns `MASTERDATA_PARTNER_INACTIVE`. |
| `IExchangeRateReader` | Outbound | Accounting, Procurement, Reporting | Latest rate on or before a date; equal currencies return 1. |
| `ITaxCodeDirectory` | Inbound | Accounting | Active tax code for tenant and entity. |
| `ITaxCodeUsageReader` | Outbound | Accounting | Active item-setting or customer-profile reference check for tax-code deactivation. |
| `ILegalEntityDirectory` | Inbound | Platform | Entity country, base currency, timezone, active status. |
| `IWarehouseDirectory` | Inbound | Platform | Warehouse and location ownership and active status. |
| `IScopeAuthorizer` | Inbound | Platform | Entity-scope permission and visibility checks. |
| `IUomUsageReader` | Inbound | Procurement, Sales | Active procurement or sales document line reference check for unit deactivation. |
| `IBusinessPartnerUsageReader` | Inbound | Accounting, Procurement, Sales | Open balance or active document reference check for partner deactivation. |
| `IStockAvailabilityReader` | Inbound | Inventory | On-hand and in-transit quantities for deactivation. |
| `IItemStockMovementReader` | Inbound | Inventory | Any stock ledger entry for locks. |
| `IOpenPurchaseOrderLineReader` | Inbound | Procurement | Open purchase-order line existence. |
| `IOpenSalesOrderLineReader` | Inbound | Sales | Open sales-order line existence. |
| `IAuditTrail` | Inbound | Platform | Audit entries for mutations. |
| `IBulkImportHandler` | Inbound | Platform | Registers Master Data CSV import handlers. |
