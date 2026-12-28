# Order, payment, and fulfillment lifecycle

Issue #94 separates three facts that were previously stored in `Orders.Status` and `Orders.ShippingStatus`. `PaymentTransaction.Status` remains authoritative for Stripe; `Order.PaymentStatus` is its atomically maintained order projection. Cash on delivery and bank transfer do not create synthetic Stripe transactions.

## State meanings

| Dimension | Values | Meaning |
| --- | --- | --- |
| Order | `Pending`, `Confirmed`, `Completed`, `Cancelled` | `Confirmed` means the shop accepted the order. `Completed` means a paid order was delivered. Neither state is a synonym for payment or inventory consumption. |
| Payment | `Pending`, `Paid`, `Failed`, `Cancelled` | The commercial payment state. Stripe changes it only through the coordinated payment transition. Delivery never changes it. |
| Fulfillment | `NotStarted`, `Shipped`, `InTransit`, `OutForDelivery`, `Delivered`, `ReviewRequired` | Physical fulfillment only. The normal forward paths are `NotStarted -> Shipped -> InTransit -> OutForDelivery -> Delivered` and `InTransit -> Delivered`. `ReviewRequired` is a blocked diagnostic state used only when a legacy value cannot be mapped safely. |
| Inventory reservation | `Reserved`, `Consumed`, `Released` | Inventory ownership. Consumption is not proof of payment: COD consumes inventory while payment remains pending. |

## Checkout and payment transitions

| Event | Order | Payment | Fulfillment | Inventory |
| --- | --- | --- | --- | --- |
| COD checkout commits | `Confirmed` | `Pending` | `NotStarted` | `Consumed` |
| Bank-transfer checkout commits | `Confirmed` | `Pending` | `NotStarted` | `Reserved` |
| Stripe Session is initialized | `Pending` | `Pending` | `NotStarted` | `Reserved` |
| Valid Stripe paid reconciliation | `Confirmed` | `Paid` | unchanged | `Consumed` |
| Valid Stripe failure/cancellation | `Cancelled` | `Failed`/`Cancelled` | unchanged | `Released` |
| Paid order is delivered | `Completed` | unchanged (`Paid`) | `Delivered` | unchanged |
| COD order is delivered | `Confirmed` | unchanged (`Pending`) | `Delivered` | unchanged (`Consumed`) |

Unpaid Stripe and bank-transfer orders are not eligible for fulfillment. Confirmed COD orders are eligible because collection happens at delivery. Repeating an already-applied fulfillment transition is idempotent and does not rewrite timestamps. Backward transitions, skipped transitions other than `InTransit -> Delivered`, invalid enum values, and shipping a cancelled/completed or `ReviewRequired` order are rejected as conflicts or validation errors. There is no generic payment-status setter or generic order cancellation path.

## Purchase-time snapshots

New orders store the authenticated customer's name and email, currency, line snapshots, and `SubtotalAmount`, `DiscountAmount`, `ShippingAmount`, `TaxAmount`, and `TotalAmount`. There is no discount or tax engine, so those two components are zero. Shipping is one flat fee: checkout reads `StandardShippingFee` and `FreeShippingThreshold` from the admin settings, charges the fee when the subtotal is below the threshold, and stores it in `ShippingAmount`. The defaults are 4.99 and 100.00; an empty threshold turns free shipping off. The client never sends a fee or a total. Stripe receives the fee as a separate "Shipping" line, so the charged amount equals `TotalAmount`. An idempotent replay returns the stored order, so a later settings change does not affect it. Orders placed before the fee existed keep a zero `ShippingAmount`.

Every new checkout requires a delivery address. The trimmed values are stored on the order in the `Shipping*` columns (`ShippingRecipientName` to `ShippingNotes`) in the same transaction, and they are part of the checkout idempotency fingerprint: a changed address under the same key is a conflict. The customer's optional default address in the profile only prefills the form. Orders placed before `AddShippingAddress` have null columns and are shown as "No shipping address recorded". Nothing writes the older text columns `ShippingAddressSnapshot` and `BillingAddressSnapshot`; both remain null. Legacy orders also keep null customer snapshots; customer/admin history must display that absence and must not substitute the customer's current profile as historical truth.

## Legacy migration mapping

The migration preserves the old strings in read-only `LegacyStatus` and `LegacyShippingStatus` columns for diagnostics. They are not writable lifecycle authorities.

Payment mapping is conservative: a `Paid` payment transaction is required to backfill `PaymentStatus = Paid`. Transaction failure/cancellation and the old explicit `PaymentFailed`/`Cancelled` values map to the matching terminal payment state. A legacy `Paid` order string without provider evidence remains `PaymentStatus = Pending`. Stripe transactions identify Stripe; durable checkout records identify COD or bank transfer; otherwise payment method is `Unknown`.

The five values accepted by the legacy admin contract are mapped case-insensitively: `PendingShipment` becomes `NotStarted`, while `Shipped`, `InTransit`, `OutForDelivery`, and `Delivered` retain their meaning. Their original spelling remains in `LegacyShippingStatus`. Any null or genuinely unknown legacy shipping value maps to `ReviewRequired`; this state blocks tracking and fulfillment changes instead of making a paid order newly eligible to ship. Paid-and-delivered orders map to `Completed`; paid orders and reliably identified COD/bank orders map to `Confirmed`; failed/cancelled orders map to `Cancelled`; unresolved records remain `Pending`.

The legacy service allowed `Shipped`, `InTransit`, and `OutForDelivery` with no `ShippedOn`. For only those migration-marked rows, a forward delivery transition may preserve `ShippedOn = null` as an explicitly unknown historical timestamp and record the real `DeliveredOn`. A migrated `Shipped` row may therefore move directly to `Delivered`; no shipment date is invented and the shipment is not replayed merely to populate a field. New orders have no legacy marker and retain the strict transition and timestamp rules. Repeated delivery remains idempotent and preserves the first timestamps.

Existing totals, currency, provider identity, reservations, timestamps, and stock are not changed by the migration or fulfillment operations. Existing totals are copied to subtotal and the new zero-value components preserve the total equation. Payment success is never inferred from a shipping value.

## Deployment and compatibility

Deploy the database migration before starting the new application version, with checkout/webhook traffic quiesced during the cutover. This change is not rolling-version compatible: the previous application writes the removed legacy column names while the new application writes the split columns. Take a database backup and review legacy rows whose payment method resolves to `Unknown` before deployment. Issue #95 subsequently removes the separate `CheckoutOrderItems` runtime model and routes while preserving its rows in an operational archive; follow the dedicated [legacy checkout-history archive cutover](legacy-checkout-archive.md).

The order API contract now exposes `orderStatus`, `paymentStatus`, `paymentMethod`, and `fulfillmentStatus` instead of the ambiguous `status` and `shippingStatus` fields. The shipping-status request body now uses `fulfillmentStatus`. Admin tracking and fulfillment changes go through the audited `PUT /api/admin/orders/{id}/tracking` and `PUT /api/admin/orders/{id}/shipping-status`; the unaudited `/api/Cart/orders/...` routes were removed. Old persisted checkout outcome JSON is unchanged and remains replayable.

Refunds, returns, payment authorization, manual bank-payment confirmation, COD collection recording, an outbox, and inventory reservation expiry are intentionally outside #94.
