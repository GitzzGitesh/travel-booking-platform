# 0056. Fare families, penalty periods and nearby-date prices on the flight port

- **Status:** Accepted (2027-01-01, Claude, delegated: product owner's request of 2027-01-01)
- **Date:** 2027-01-01
- **Deciders:** Product owner (scope: "build without the Amadeus API, so it can replace the adapter later without UI changes")
- **Related:** extends [0004](0004-supplier-provider-abstraction.md) and [0014](0014-flight-provider-port-and-contract-suite.md); [0038](0038-pricing-module-markup-and-service-fee-rules.md) (prices); open question Q6 (supplier). Failure scenarios F-156, F-157.

## Context

Customers must compare Saver, Flexi and Refundable Plus fares, see what cancelling or changing costs over time, and see prices on nearby dates. There is no real supplier yet. Distribution systems sell this as branded fares, with baggage and fare rules per fare, and a separate fare calendar.

## Decision

1. **`IFlightProvider` is the adapter interface.** A supplier is added as an `Integrations.*` project (ADR 0004). The mock returns the same shapes a GDS states, so the pages and the API do not change when it is replaced.
2. **Each fare of a flight stays an ordinary offer,** with its own id, price, expiry and revalidation. `FlightFare` gains optional `Family` (code, name), `SeatSelection`, `Meal`, `Penalties` and a cabin-bag weight. Selection, pricing, ordering and booking are unchanged.
3. **The server groups offers that fly the same segments** into one result: the lowest fare leads, and all of them are in `fareOptions`, lowest first. Our markup and fee apply to every option.
4. **Penalties are periods.** For each kind (cancellation, change): until how many hours before the first departure, allowed free, for a fee or not at all, and the fee for all passengers together. The server adds the moment in the departure airport's own time zone.
5. **Nothing is guessed.** What a supplier does not state is `NotStated` and the page says "Ask the airline"; a kind with one unstated period shows no timeline.
6. **The fare's terms are kept with the selection** (optional fields in the version 1 fare snapshot, so older rows still read) and returned on the order's itinerary.
7. **Nearby dates** use one capability-gated supplier call, `SearchDateFaresAsync`, never seven searches. `POST /api/v1/flights/date-fares` is anonymous, has the same tighter rate limit as a search, and is an indication only: choosing a day runs a full search.
8. **These terms inform; they do not refund.** A cancellation still asks the supplier for the amount (ADR 0037).

## Consequences

**Positive**
- A real adapter fills the same fields; no page changes.
- No price or penalty is computed in the browser.

**Negative / trade-offs**
- The fare families, fees and nearby prices shown today are **mock data**. They must not be taken for an airline's.
- Amadeus (or another supplier) may state fare rules as text only. Then the amounts are missing until an adapter can map them, and the page shows no timeline.
- "Recommended" (the middle fare), "Popular" and "Best value" are our own comparisons of the returned results. The page says what each one means and claims nothing about other customers.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| A new "fare" resource beside offers | A second way to select and price; every later step would need both |
| Group fares in the browser | Business logic in the page, repeated by every client |
| Seven searches for the date prices | Seven supplier calls for a hint; look-to-book limits and cost |
