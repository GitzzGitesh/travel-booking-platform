# 0039. Payment provider capabilities and fail-closed composition

- **Status:** Accepted (2026-12-26). Claude makes architecture defaults and records them here (product owner's standing decision, 2026-12-22). The product owner reviews it with batch 3's PR.
- **Date:** 2026-12-26
- **Deciders:** Product owner; engineering lead
- **Related:**
  - [0006](0006-payments-stripe-manual-capture.md) (extended here, not superseded), [0004](0004-supplier-provider-abstraction.md), [0010](0010-money-currency-and-time.md) (minor units), [0036](0036-flight-ticketing-and-capture-on-ticket-issue.md) (capture on ticket issue).
  - Failure scenarios F-29 and F-69. Backlog PAY-04, PAY-05 and PAY-01 (the hosted redirect is deferred there). Open questions Q19 and Q21, with the defaults below.

## Context

No payment gateway is chosen yet (PAY-01). Whichever one is chosen must not be able to charge customers before their tickets are issued (ADR 0036), and must never charge a rounded amount. Our amounts are exact to the currency's minor units (TND has three decimals), and some providers cannot charge every such amount exactly. Also, outside Development and Staging the hosts started even with no payment provider, so a misconfigured release would fail only at the first checkout.

## Decision

1. **Capabilities fail closed by default.** They are default interface members on `IPaymentProvider`:
   - `SupportsManualCapture` (default false). Startup refuses a provider without it in every environment until Q19 is answered. The mock and Stripe return true.
   - `CanCharge(Money)` (default false): whether the adapter can charge exactly this amount in this currency. Checkout asks before any attempt starts. If the answer is no, the result is `PaymentNotAvailable` (422 `payment-not-available`): no attempt, nothing held, and no attempt limit used. Refund amounts take the same check: a refund the adapter cannot pay exactly is recorded as not possible and never sent. Capture and refund amounts in the mock and Stripe adapters are also exact to the minor unit, never rounded.
   - `PaymentEntry.Currencies`: the currencies the adapter can charge. The payment entry endpoint returns them with their ISO-4217 digits, so customer-web can show amounts and refuse a currency it cannot pay in.
2. **Composition** is checked at startup in both hosts. Outside Development and Staging, exactly one production-ready provider is required: none, a mock, or several fail startup. In every environment there is at most one provider, and it must support manual capture.
3. **Minor units** follow the ISO exponent (ADR 0010, `CurrencyMinorUnits`). The provider's own rules apply inside the adapter. Amounts are never rounded.
   - Stripe (`StripeAmounts`): three-decimal currencies are sent in thousandths, and the last digit must be 0 (a step of 10). So 1.230 TND is 1230, and 1.005 TND is refused. The repo has no Stripe documentation for that rule (ADR 0006 marks it "PC"), so it must be verified in P3 test mode.
   - Stripe's other special cases (ISK, HUF, TWD, UGX and the zero-decimal currencies) stay refused.
   - `StripeOptions.Currencies` still allows only USD, EUR, GBP and INR, so TND stays off for Stripe (ADR 0006 P7).
   - The mock charges its listed currencies exactly to their exponent.
4. **The hosted redirect entry mode is deferred.** It is not built until a gateway is chosen (PAY-01) and its ADR decides it. That ADR covers how the return URL is built, origin allow-listing, and how the outcome is confirmed by a lookup.

## Consequences

**Positive**
- Charging before ticketing, charging a rounded amount, or releasing to production without a payment provider is impossible by construction.
- A gateway adapter declares what it can do. The core, Orders and the booking order of steps do not change.

**Negative / trade-offs**
- Production refuses to start until a production-ready provider exists, and none exists yet. Tests of other production behaviour compose a stand-in provider.
- A TND total that a gateway cannot charge exactly is refused, not rounded (Q21 default).

**Follow-ups**
- Q19 (gateways that can only capture immediately) and Q21 (rounding TND totals at pricing).
- Once the gateway is chosen (PAY-01): its ADR, including the redirect mode if it uses a hosted page, and confirming Stripe's step-of-10 rule if Stripe is used.
