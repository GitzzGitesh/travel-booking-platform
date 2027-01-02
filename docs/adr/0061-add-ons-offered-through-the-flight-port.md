# 0061. Seats, meals, bags and insurance offered through the flight port

- **Status:** Accepted (2027-01-02, Claude, delegated: product owner's request of 2027-01-02)
- **Date:** 2027-01-02
- **Deciders:** Product owner (scope: "build the step on mock data through the existing adapter interface; fulfilment later")
- **Related:** extends [0004](0004-supplier-provider-abstraction.md) and [0014](0014-flight-provider-port-and-contract-suite.md); [0005](0005-order-aggregate-and-booking-orchestration.md) (orders); [0038](0038-pricing-module-markup-and-service-fee-rules.md) (prices). Open questions Q6 (supplier), Q38 (selling add-ons). Failure scenario F-164.

## Context

Customers must choose seats, meals, extra bags and insurance before paying. There is no real supplier yet, and ordering, charging and refunding extras are not designed.

## Decision

1. **One new read on `IFlightProvider`:** `ListAddOnsAsync(offer)`, gated by `ProviderOperation.ListAddOns`. It returns seat maps and meals per flight, bags per journey and one insurance policy, in supplier-neutral types. What a supplier does not sell is empty, and its section is absent.
2. **Two reads on the API,** with the ownership rule of the price check: `GET …/selected-offers/{id}/add-ons` and `POST …/selected-offers/{id}/add-on-quotes`. The browser sends choices only. The server checks them (seat free, one each, no child in an exit row, meal limits) and prices them from the supplier's answer, kept 5 minutes.
3. **Nothing is stored, ordered or charged.** The choices last as long as the page. The subtotal stands apart from the total, and the page says extras are not booked or charged yet. The order, the payment and the supplier booking are unchanged.
4. **The supplier's price is shown as it is,** without our markup or fee, until Q38 is answered.
5. **Nothing is pre-selected.** Insurance has no default answer.

## Consequences

**Positive**
- A real adapter fills the same types; the page does not change.
- The quote is where ordering will start: the server already decides what is valid and what it costs.

**Negative / trade-offs**
- Seats, prices, meals and insurance terms are **mock data**, never run in Production. This step must not go live before extras can be ordered, or customers will expect what they chose.
- Ordering them needs its own ADR: order items or lines, revalidation, one charge, partial failure (flight booked, seat refused), and refunds.
- Insurance may come from an insurer and not from the flight supplier. It would then get its own port.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| Mock data in the page | The page would change with the supplier, and add prices in the browser, which our rules forbid |
| A separate add-ons port | Seats, meals and bags belong to one supplier offer; its reference is only meaningful to that provider |
| Add extras to the amount charged now | Customers would pay for something nobody books |
