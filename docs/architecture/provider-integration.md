# Provider integration

**Status: Draft.** Proposed in ADR 0004. Port signatures are illustrative and will be finalised in Phase 2.

## Structure

```
Modules.Flights          → defines IFlightProvider (port) + domain types
Integrations.Flights.Mock    → implements IFlightProvider (deterministic, scenario-driven)
Integrations.Flights.<Supplier> → implements IFlightProvider (maps supplier DTOs ↔ domain)
```

The same pattern applies to `IHotelProvider` (Modules.Hotels) and `IPaymentProvider` (Modules.Payments). The core never references an `Integrations.*` project. The hosts wire them up via DI and configuration.

## Port shape (illustrative)

```csharp
public interface IFlightProvider
{
    ProviderId Id { get; }
    Task<Result<FlightSearchResult>> SearchAsync(FlightSearchRequest request, CancellationToken ct);
    Task<Result<FlightOffer>> RevalidateAsync(ProviderOfferRef offer, CancellationToken ct);
    Task<Result<ProviderBookingResult>> BookAsync(FlightBookingRequest request, CancellationToken ct); // request carries our ClientReference
    Task<Result<ProviderBookingStatus>> RetrieveAsync(ClientReference reference, CancellationToken ct);   // used by reconciliation
    Task<Result<ProviderCancellationQuote>> QuoteCancellationAsync(ProviderBookingRef booking, CancellationToken ct);
    Task<Result<ProviderCancellationResult>> CancelAsync(ProviderBookingRef booking, CancellationToken ct);
}
```

Requirements:
- **`RetrieveAsync` by our client reference is mandatory.** Reconciliation depends on it. If a supplier cannot look up by client reference, the adapter must persist the supplier reference before returning, and that limitation needs an ADR.
- Every operation declares whether it is **idempotent** at the provider. The resilience pipeline is chosen from that flag.
- Results use a shared **error taxonomy**, never supplier error codes.

## Error taxonomy
| Error | Meaning | Core behaviour |
|---|---|---|
| `PriceChanged` | Revalidated price differs | 422 to customer, ask to accept |
| `OfferExpired` / `SoldOut` | Offer no longer bookable | Re-search |
| `InvalidRequest` | Supplier rejected our data (names, documents) | Show a validation error; fix mapping if systemic |
| `Rejected` | Definitive booking failure | `Booking → Failed`, void payment |
| `Unknown` | Timeout, connection reset, ambiguous 5xx **on a write** | `PendingConfirmation`, reconcile |
| `Unavailable` | Supplier down / circuit open | Degrade; no booking attempt |
| `RateLimited` | Throttled | Back off (reads only) |
| `AuthFailure` | Credentials invalid | Alert immediately; treat as `Unavailable` |
| `IdempotencyConflict` | Our idempotency key was reused with different details | Definitive: nothing applied |
| `OperationInProgress` | A request with the same key is still being processed | Unknown: look it up later; never a refusal |

## Timeouts and resilience
| Operation class | Timeout (initial, tune later) | Retry | Circuit breaker |
|---|---|---|---|
| Search | ~10–20 s, per supplier | 1 retry on transient | Yes |
| Revalidate / retrieve | ~10 s | Up to 2 on transient | Yes |
| Book / ticket / cancel | ~60 s (supplier-dependent) | **None** | Yes (fail fast when open) |

## Mock providers
Deterministic and scenario-driven, used for local dev, automated tests, and demos. They are available **only in non-production environments** (registration guarded by environment and configuration).

Implemented so far (flights): `SearchAsync`, `RevalidateAsync`, `BookAsync` (with our `ClientReference` as the idempotency token) and `RetrieveBookingAsync` (a lookup by our reference: "not found" is a definite answer, an error means still unknown). Booking scenarios are chosen by a reserved passenger family name (`MockBookingScenarios`): `SCENARIO-REJECTED`, `SCENARIO-TIMEOUT-BOOKED` (the call is `Unknown` but the lookup finds the booking) and `SCENARIO-TIMEOUT-NOT-BOOKED`. Timeouts are simulated instantly. Mock bookings are held in memory for the life of the process, so a restart or a second instance (e.g. in Staging) makes a lookup answer "not found" for bookings it made. Do not draw reconciliation conclusions from the mock across restarts.

**Add-ons (ADR 0061, as built):** `ListAddOnsAsync` returns seat maps and meals per flight, bags per journey and insurance for one offer; a provider without it offers none. The mock sells all four, with the same seats taken each time and row 20 always free. Read and priced only: no adapter books them yet.

**Fare families, penalties and nearby dates (ADR 0056, as built):** each departure of the mock sells three offers, Saver, Flexi and Refundable Plus, with the bags, seat, meal and penalty periods a distribution system states. They are ordinary offers; our server groups those that fly the same segments. An adapter fills `FlightFare.Family`, `SeatSelection`, `Meal` and `Penalties` (fees for all passengers together, hours before the first departure) and leaves `NotStated` or empty what its supplier does not say. `SearchDateFaresAsync` (capability `SearchDateFares`) is one fare-calendar call for several dates; without it the page shows no date strip. A frequent-flyer number may come with a passenger (ADR 0057): an adapter that cannot send it books without it.

**Ticketing and cancellation (ADR 0036, as built):** `IssueTicketsAsync` (our reference, the booking, the agreed total) and `CancelBookingAsync` (says whether the booking was cancelled, the tickets voided or refunded, and the supplier's refund) are capability-gated (`ProviderOperation.IssueTickets`, `CancelBooking`). An adapter that books but cannot ticket is not sellable. On ticketing, only `Rejected`, `InvalidRequest` and `PriceChanged` are "definitely not issued"; on cancellation, only `Rejected` and `InvalidRequest` are "definitely not cancelled". Anything else is unknown, including a success naming another reference or booking, or no ticket numbers; the core settles it with `RetrieveBookingAsync`, which now returns the ticketing state, ticket numbers, the deadline and whether the booking was cancelled. The mock holds bookings unticketed for 24 h, issues `999` + 10-digit ticket numbers, and voids tickets (full refund) on the day of issue or refunds them later. Its scenarios: `SCENARIO-TICKETING-REJECTED` (F-16), `SCENARIO-TICKETING-TIMEOUT-ISSUED` (F-18), `SCENARIO-TICKETING-TIMEOUT-NOT-ISSUED` (F-19) and `SCENARIO-CANCEL-TIMEOUT` (F-45). **Adding a real supplier** must also state how it deduplicates ticketing by our reference, and how soon a lookup shows issued tickets.

**On a booking write** the core treats only `Rejected`, `PriceChanged`, `SoldOut`, `OfferExpired` and `InvalidRequest` as "definitely not booked". `Unknown`, `Unavailable`, `RateLimited`, `AuthFailure` and any exception from a started call are an unknown outcome, settled by a lookup and never resubmitted. A booking that exists but not as agreed (price, reference or provider) is a mismatch for manual review, never booked.

**Payment mock** (`Integrations.Payments.Mock`, provider id `mockpay`): scenarios are chosen by test payment-method tokens (`MockPaymentMethods`):
- `pm_mock_approved`;
- `pm_mock_declined` and `pm_mock_insufficient_funds` (a `Declined` payment state);
- `pm_mock_requires_action` (an SCA challenge that is never completed);
- `pm_mock_timeout_authorized` and `pm_mock_timeout_not_authorized`;
- `pm_mock_capture_timeout` (captured, answer lost; a same-key retry returns it);
- `pm_mock_refund_unavailable_once`;
- `pm_mock_refund_pending` (refunds accepted as `Pending`).

The configured scenario `Unavailable` refuses every call. Payments are kept in the mock's own schema, `paymentsmock` in the Payments database (ADR 0032), so the Api and the Worker see the same payments and restarts keep them. Each call runs in one transaction under an application lock on its payment reference. A state store that cannot be reached makes the mock `Unavailable`, and a commit that may have happened makes it `Unknown`. `Integrations:Payments:Mock:State=InProcess` keeps payments in one process instead, which the provider contract suite uses. Every payment adapter must pass `PaymentProviderContract` using its provider's own test methods, never real cards.

**Payment capabilities (ADR 0039).** A payment adapter declares `SupportsManualCapture`, `CanCharge(Money)` and `PaymentEntry.Currencies`. Each defaults to "no", so a new adapter fails closed until it states otherwise. `CanCharge` applies the currency's ISO exponent plus the provider's own rules, and it never rounds. It must agree with what the adapter's authorize accepts. The mock charges EUR, GBP, JPY, TND, USD and XTS exactly to their exponents. Stripe (`StripeAmounts`) charges its configured two-decimal currencies, and three-decimal amounts only in steps of 10 thousandths. Startup refuses a provider without manual capture in every environment, and outside Development and Staging requires exactly one production-ready provider.

**Adding a real flight supplier:** its ADR must state (1) how it guarantees at most one booking per client reference (supplier idempotency, or a lookup before booking); (2) the lookup's consistency window after a write, which reconciliation must wait out before treating "not found" as not booked; (3) whether a late request with the same client reference can still create a booking; and (4) how sandbox bookings made by the contract suite are cancelled. `RevalidateAsync` returns the offer as the supplier prices it now, and the core compares prices; it does not return a `PriceChanged` error. Search scenarios are chosen by configuration (`Integrations:Flights:Mock:Scenario`). Revalidation scenarios are chosen per offer by reserved test destinations (`MockRevalidationScenarios`), so one running Api can demonstrate all of them: `ZPC` price changed (F-01, +15%), `ZEX` offer expired (F-02), `ZSO` sold out (F-03). The reference returned by revalidation replaces the stored one, because a supplier may issue a new priced offer that must then be booked. **Known gap:** the core does not yet check that the revalidated itinerary is unchanged (only the contract suite asserts it). Handle schedule changes at pricing time with the first real supplier and with `BookAsync`.

Scenarios (selected via a test header/config or magic values, e.g. passenger surname `SCENARIO-TIMEOUT`):
`success` · `price-changed` · `offer-expired` · `sold-out` · `rejected` · `timeout-then-booked` (book times out, retrieve later finds it) · `timeout-not-booked` · `unavailable` · `slow` · `ticketing-failed` · `cancel-unknown` · `schedule-change` (later).

Every mock must pass the same **provider contract suite** as the real adapters (mock parity).

## Observability and records
- Each supplier call gets a span with provider ID, operation, client reference, outcome category, and latency.
- **Redaction layer (built, ADR 0040, FLT-07):** supplier free text reaches logs, `ProviderError.Message` and the timeline only through `SupplierRedaction` (BuildingBlocks `Providers/Http`).
  - `SupplierHttp` redacts every failure description before it becomes a `ProviderError.Message`. JSON values under personal or card keys (names, emails, phones, dates of birth, documents, addresses, travellers, passengers, guests, card and billing fields) become `[redacted]`; emails, card-like digit runs, phone numbers and ISO dates in the remaining text are masked; the result is clipped to 500 characters.
  - Free-text log parameters in Integrations are a `RedactedText`, made only by `SupplierRedaction.Redact` or `SupplierRedaction.Code` (adapter-built codes such as "HTTP 400, Stripe card_error/…").
  - Supplier `HttpClient`s call `RemoveAllLoggers()`: no factory logs of URIs or headers.
  - Architecture tests fail the build on untyped `LoggerExtensions` calls in Integrations and on free-text string parameters of supplier log methods; the provider contract suites assert that no synthetic traveller or billing data reaches any captured log category (F-81).
- **Supplier-call capture store: deferred.** Request/response payloads are to be captured, after the redaction above, to a supplier-call log with a retention limit (TBD), for dispute evidence and debugging. It is not built; until it is, payloads are not stored at all.
- Metrics: calls, errors by taxonomy category, latency per provider and operation, look-to-book ratio.

## Flight model as built (supplier-neutral)
- **Offer facts** (`FlightOffer.Fare`, all optional: an unstated fact is unknown, never guessed):
  - a price breakdown by passenger type (base fare, and taxes and fees as one amount, per passenger; a type may have several entries, e.g. children priced by age). One that does not add up to the offer's total is dropped and logged, and the total stays the price;
  - the validating carrier;
  - baggage per passenger (checked bags, optional weight limit per bag, cabin bags);
  - refund and change conditions (`NotStated`, `NotAllowed`, `AllowedWithFee`, `Free`; penalty amounts come with fare rules);
  - the ticketing deadline (an instant).
- **Leg facts** (`FlightSegment`): the operating carrier when it is not the marketing carrier (codeshare), the flying time if the supplier states it, and the fare basis (opaque to the core).
- **Airports** (`IAirportDirectory`, core reference data inside Flights and not part of the provider port, ADR 0014): name, city, country and IANA time zone, from our embedded dataset (see "Reference data (ours)" below).
  - Local flight times stay local (ADR 0010). The API gives each leg's time zones when known.
  - The flying time is the supplier's, or else computed from both airports' zones.
  - An airport outside the dataset is shown by its code.
  - The mock states its flying time but adds it on the departure clock (a mock simplification).
  - A slice carries its journey time (`durationMinutes`): a nonstop's flying time, otherwise first departure to last arrival in the airports' zones, connections included; null when a zone is unknown.
- **Reference data (ours)**: airports (`airports.json`, about 120: every Tunisian commercial airport and the airports of the routes we sell, with one shared `city` for multi-airport cities such as London or Paris) and airlines (`airlines.json`, about 50 carriers serving those routes, `IAirlineDirectory`), both in `Modules.Flights/Infrastructure/ReferenceData`. They are hand-curated by us, supplier-neutral, and embedded in the assembly.
  - Extend them by PR: add the entry (IATA code, name, city, ISO country and IANA zone for an airport; IATA designator and name for an airline). Each loader fails at startup on a duplicate code, an invalid code, an unknown zone or a blank name, and the unit tests load both.
  - Search results carry the names of the airlines they use (`airlines`); a carrier outside the dataset (such as the mock's `ZZ` and `ZY`) is shown by its code.
  - `GET /api/v1/flights/airports?query=&limit=` (`SearchAirports`, CUS-03) looks airports up by code, city or name, case- and accent-insensitive, best match first and one city's airports together. It is anonymous (public data, no supplier call), limited per client by the `/api/v1` group, validated (2 to 50 letters, a limit of 1 to 10) and cacheable (`Cache-Control: public, max-age=3600`). The query is never logged.
  - An authoritative licensed dataset can replace either file behind the same interface. City-as-any-airport (metro codes such as PAR) waits for the supplier's search support (Q6).
- **Providers by id** (`FlightProviders`): revalidation, booking and booking lookup go to the provider that made the offer (`ProviderOfferRef.ProviderId`).
  - An id that is not composed is never sent to another provider: revalidation reports it unavailable, booking refuses it unsent, and a lookup stays unknown.
  - Search uses `Flights:SearchProviderId` when several providers are composed, otherwise the only one; searching several providers needs a fan-out design first.
- **Adding a real flight supplier** is then:
  - one `Integrations.Flights.<Supplier>` adapter that maps the supplier's DTOs to these types and its errors to the taxonomy;
  - its configuration and secrets;
  - one provider registration;
  - passing `FlightProviderSearchContract`, including its rule that stated fare facts are consistent with the search.

## Candidate suppliers (Q6)
Amadeus, Sabre, Travelport and Duffel have adapter projects behind the port, with a declared capability model, an adapter stage and credential-gated sandbox contract tests (ADR 0018). Readiness, the capability matrix and the open items per supplier are in [flight-suppliers.md](flight-suppliers.md); onboarding steps are in [the runbook](../runbooks/flight-supplier-onboarding.md).

## Adding a real supplier
Workflow skill `add-provider-adapter` (to be created in Phase 2). An ADR is required per supplier: commercial model, merchant model, idempotency support, retrieve-by-reference support, and sandbox availability.
