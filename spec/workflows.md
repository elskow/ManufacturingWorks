# End-to-End Workflows

These flows show the cross-module sequence and the key handoff objects. The module files hold the detailed rules.

## Procure-to-Pay

1. Procurement (requester and approver) → create and approve the purchase requisition → the approved requisition starts sourcing.
2. Procurement → request quotations, select a quotation, and create the purchase order → the order carries purchasing terms.
3. Procurement → send the purchase order to Inventory → Inventory opens a goods receipt request.
4. Inventory → post the goods receipt → stock enters the received state.
5. Quality (inspection gate) → when inspection is required, inspect received stock → Quality records the inspection result.
6. Quality → issue the disposition → Inventory applies accepted, held, or rejected stock status.
7. Inventory → provide receipt evidence to Accounting → receipt evidence supports invoice matching.
8. Accounting → receive the supplier invoice and send it for matching → Procurement receives the invoice for matching.
9. Procurement → match purchase order, receipt, and supplier invoice → a cleared match authorizes accounts payable posting.
10. Accounting → post the accounts payable entry → the supplier liability enters the ledger.
11. Accounting → record supplier payment → the payment closes or reduces the payable; when a withholding tax code applies, accounts payable is debited for the gross amount, bank for net cash, and withholding tax payable for the withheld amount, and the withholding is reported separately on the tax report.
12. Accounting → reconcile the bank statement → the payment reaches reconciled status.

## Plan-to-Produce

1. Sales or Inventory → provide demand or replenishment need → Manufacturing receives planning demand.
2. Manufacturing → run material planning → Manufacturing creates a planned production order.
3. Manufacturing → validate the definition revision and material availability with Inventory → the order is ready for release.
4. Manufacturing → release the production order → Inventory can reserve and issue materials.
5. Inventory → reserve and issue materials to production → Inventory records material issues and lot consumption.
6. Manufacturing → execute production and record actual consumption and output → Manufacturing supplies consumption and output facts.
7. Quality (inspection gate) → when inspection is required, inspect finished output → Quality records the inspection result.
8. Quality → issue the output disposition → Inventory applies accepted, held, or rejected status.
9. Inventory → post the finished-goods receipt → stock and lot genealogy records update.
10. Manufacturing → report production variances → Accounting receives variance facts.
11. Accounting → post work in process, finished-goods valuation, and production variance → production cost reaches the ledger.

## Order-to-Cash

1. Sales → create optional sales quotation, create and issue revisions, accept only the current issued revision, and create a sales order from that revision → the order captures customer terms; accepting a superseded revision is rejected.
2. Sales → request credit and availability checks, and amend a draft, confirmed, partially reserved, or reserved order before any delivery or invoice request → changed lines reprice, discounts and credit recheck, reservations adjust only by delta or changed stock key, and the amendment history records totals and reservations.
3. Inventory → when stock is available, reserve stock for the sales order → the reservation secures stock allocation.
4. Sales → create a delivery request and generate a pick task from open delivery lines and reservations → Warehouse prepares the physical pick; no stock moves.
5. Warehouse → record picked quantities with lot, serial, and storage location, then complete the pick task → delivery becomes `packed_ready`; picking validates reservations and available stock without consuming stock.
6. Warehouse → record packages within delivery quantities and reference picked lots and serials, and Sales saves shipping instructions and carrier → full packing makes the delivery `packed`.
7. Sales → create a planned shipment for a delivery with carrier, tracking number, and optional estimated delivery, or cancel a planned shipment or unposted `open` delivery → one active shipment exists per delivery; cancellation releases reservations and planned shipments, while a posted or delivered delivery is corrected through returns.
8. Sales → dispatch the shipment → requires a completed pick task, packing complete when `Sales:RequirePacking` is enabled (default), and a carrier; Inventory posts the goods issue once and delivery becomes `delivered`, with an idempotent `ShipmentDispatched` event and the customer invoice request prepared.
9. Sales → append tracking milestones while the shipment is `in_transit` → events record occurrence time, status, optional location and description; timestamps before dispatch and events after delivery or cancellation are rejected.
10. Sales → record proof of delivery with recipient, received time, signature or note, and photo or document references → the shipment becomes `delivered`, no stock or financial effect is posted, and `ShipmentDelivered` and `ProofOfDeliveryRecorded` publish.
11. Inventory → post the goods issue → stock leaves inventory and Accounting receives the issue fact.
12. Accounting → recognize cost of goods sold at goods issue → the issue value reaches the ledger.
13. Sales → request the customer invoice from delivery and sales facts (prepared by direct confirmation or shipment) → Accounting creates the invoice.
14. Accounting → post accounts receivable, revenue, and tax → the customer balance and revenue reach the ledger.
15. Accounting → record the customer payment → the payment closes or reduces the receivable.
16. Accounting → reconcile the bank statement → the payment reaches reconciled status.
17. Inventory → receive returned goods → if Quality inspection is required, Inventory requests inspection.
18. Quality (inspection gate) → when inspection is required, inspect returned goods → Quality records the return disposition.
19. Inventory → apply the return disposition → returned stock enters accepted, held, or rejected status.
20. Accounting → issue the customer return credit → Accounting reverses the related receivable and revenue. A draft or pre-posting sales return may be cancelled to restore ordered quantities; a posted return is reversed through Inventory return-receipt reversal and Accounting credit-note reversal.

## Record-to-Report

1. Procurement, Inventory, Manufacturing, and Sales → complete operational transactions → each module submits posting requests or integration events.
2. Accounting → validate posting requests against posting rules → Accounting rejects an invalid request or creates a journal entry.
3. Accounting → post journal entries to subledgers and the general ledger → account balances update.
4. Accounting → calculate the trial balance → debit and credit balances show by account.
5. Accounting → perform reconciliation and period close → the period locks and reporting data stabilizes.
6. Accounting → produce financial statements from ledger balances → the period reports become available.

## Product Traceability

1. Procurement → provide purchase order and supplier lot data → Inventory receives the supplier lot.
2. Inventory → post the goods receipt → Inventory creates a raw material stock lot and records the supplier source.
3. Manufacturing → consume raw material lots and report consumption → Inventory links input lots to the production order.
4. Inventory → record genealogy at production receipt → it links input lot, output lot, production order, and quantity.
5. Inventory → post the finished-goods receipt → the finished-goods lot becomes the traceability output.
6. Sales and Inventory → ship the finished-goods lot → Inventory posts the delivery goods issue and records the destination.
7. Inventory → receive a sales return → Inventory writes the genealogy record from facts supplied by Manufacturing.
8. Inventory → query genealogy backward from a finished-goods lot → the query returns all input lots for that output.
9. Inventory → query genealogy forward from an input lot → the query returns all affected production outputs and deliveries.
10. Inventory → query stored genealogy links → the result does not depend on reconstructed movement timestamps.

## Workflow board

1. User → open `/flow/{board}` → the board resolves the active workspace legal entity from the session's permitted active entities and loads only purchase orders, production orders, or sales orders for that entity.
2. Board → build card actions from the workflow status transitions and `FlowChains` permissions: production release requires `manufacturing.order.release`; production complete, close, and cancel require `manufacturing.order.complete`, `manufacturing.order.close`, and `manufacturing.order.cancel`; procurement issue and reject use `procurement.order.approve` and receipt posting requires `procurement.receipt.post`; sales confirmation, reservation, and cancellation use `sales.order.manage` and delivery uses `sales.delivery.manage`.
3. Board → offer a chain action only when the endpoint transition is allowed and the user holds every permission the chain plan requires; a chain step stops with `FLOW_PERMISSION_DENIED` when its permission is missing at execution.
4. Board → card links preserve the active `entity` query parameter and route to the owning module (`/procurement/orders`, `/manufacturing/orders`, `/sales/orders`); an invalid or foreign entity query value is cleared or answers the standard access-denied state.
5. Chain runner → refresh the entity-scoped cards after each successful step and refresh the card list after failure or completion; the chain dialog reports each failed step and stops without applying later steps.
