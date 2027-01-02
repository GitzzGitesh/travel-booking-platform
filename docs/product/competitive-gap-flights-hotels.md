# Competitive gap: flights and hotels against a large OTA (MakeMyTrip)

**Version 1 (2026-10-18), draft for confirmation.** This lists the flight and hotel features a customer of a large online travel agency (OTA) expects, using MakeMyTrip as the reference. It marks where we stand today, and orders the gaps into steps we can take one at a time.

## Rules for this document (ADR 0034)
- **Source of the reference column:** Claude's general knowledge of MakeMyTrip's public website, not a tool-based analysis. Every row is **unconfirmed** until someone walks through the public site as an ordinary customer and ticks the *Confirmed* column (checklist at the end).
- **No REA, scraping or automated browsing** against MakeMyTrip or any other third party (ADR 0034).
- **Patterns, not looks:** we adopt interaction patterns within [`design-system.md`](../architecture/design-system.md). We never copy brand, colours, logo, text, images or styles.
- **Nothing existing is removed:** every step keeps today's behaviour, the price-change and expiry handling (F-01 to F-03), and the E2E journeys.
- **Market note:** MakeMyTrip serves the Indian market. Features tied to Indian regulation or payments (GST invoices, UPI, government special fares) are listed as *N/A* unless our market needs an equivalent.

**Columns**
- **Ours today:** what exists, with evidence. `cw` = `src/frontend/projects/customer-web/src/app`.
- **Backlog:** the matching row in [`ota-requirements-gap-backlog.md`](ota-requirements-gap-backlog.md), when one already exists. This document does not replace it; new IDs here (`CMP-F-*`, `CMP-H-*`) are only for features the backlog does not list.
- **Needs** says what closing the gap takes:
  - **UI:** the current API already returns the data.
  - **API:** our backend must add or expose something, from data we already have.
  - **Supplier:** needs data or operations from a real supplier (Amadeus for flights, a hotel supplier for HTL-01). Do not build against a guessed capability.
  - **Business:** needs a commercial or policy decision first (pricing, partners, legal).
- **Pri:** the backlog's scale (P0 pilot blocker, P1 before full production, P2 benchmark parity, P3 nice to have).

---

## Flights

### Search
| ID | Feature a large OTA offers | Ours today | Backlog | Needs | Pri | Confirmed |
|---|---|---|---|---|---|---|
| CMP-F-01 | Trip-type tabs: one way, round trip, multi-city | One way and return; multi-city shown as disabled "Soon" (`cw/flights/flight-search-page.html:35`) | CUS-02 | API, UI | P2 | ☐ |
| CMP-F-02 | From/To autocomplete by city or airport name, with the airport code | IATA code entry; the search response already returns airport names (`AirportResponse`) | CUS-03 | API, UI | P0 | ☐ |
| CMP-F-03 | Swap origin and destination | Present | — | — | — | ☐ |
| CMP-F-04 | Date picker showing the lowest fare per day | One shared calendar, no prices | — | Supplier, API | P2 | ☐ |
| CMP-F-05 | Travellers and class in one picker | Present (`cw/flights/search/traveller-picker.*`) | — | — | — | ☐ |
| CMP-F-06 | Special fare types (student, senior, armed forces) | None | — | Supplier, Business | N/A for now | ☐ |
| CMP-F-07 | Recent searches to repeat in one click | None | — | UI (per browser) | P2 | ☐ |

### Results
| ID | Feature | Ours today | Backlog | Needs | Pri | Confirmed |
|---|---|---|---|---|---|---|
| CMP-F-08 | Compact "modify search" bar kept at the top of results | Sticky elements exist (`cw/flights/flight-results.css:9`); full form stays on the page | — | UI | P1 | ☐ |
| CMP-F-09 | Date strip: previous and next days, with prices | None | — | UI (dates only, re-search on click); Supplier, API (prices: one search per day costs supplier calls) | P1 dates / P2 prices | ☐ |
| CMP-F-10 | Filters: stops, departure and arrival time slots, airlines | Stops, time, carrier **codes** (`cw/flights/flight-filtering.ts`) | CUS-04 | API (airline names) | P1 | ☐ |
| CMP-F-11 | Filters: price range, duration, refundable, checked bag included | None | CUS-04 | UI (fields are in `FlightFareResponse`, `FlightSegmentResponse`) | P1 | ☐ |
| CMP-F-12 | Each filter option shows its count and lowest price | None | — | UI | P2 | ☐ |
| CMP-F-13 | Sort tabs: cheapest, fastest, earliest, "recommended" | Price, departure, arrival (`flight-filtering.ts:7`) | CUS-04 | UI (fastest); Business ("recommended" needs a ranking policy) | P1 / P2 | ☐ |
| CMP-F-14 | Several fare options per flight (light, standard, flexible) side by side, each with bags, change and cancellation terms | One fare per offer; no fare family in the API | CUS-05 | Supplier (branded fares), API, UI | P1 | ☐ |
| CMP-F-15 | Flight details: segments, layovers with duration, aircraft, baggage, fare rules | Segments and layovers; short baggage and rules summary (`cw/flights/flight-format.ts`); no aircraft | CUS-05 | UI (layover time); Supplier (aircraft, full rules) | P1 | ☐ |

### Review and payment
| ID | Feature | Ours today | Backlog | Needs | Pri | Confirmed |
|---|---|---|---|---|---|---|
| CMP-F-16 | Fare summary: base fare, taxes, fees, per passenger type | Search returns `fare.priceBreakdown`, not rendered; the order (`OrderItemResponse`) returns only `agreedPrice` | CUS-06 | UI (on results); API (in checkout, and the agency fee, BIZ-03) | P0 | ☐ |
| CMP-F-17 | Seat map and seat selection | Shown and priced on mock data; not booked or charged (ADR 0061) | — | Supplier, API, UI | P2 | ☐ |
| CMP-F-18 | Paid extras: meals, extra baggage | Shown and priced on mock data; not booked or charged (ADR 0061) | — | Supplier, Business | P2 | ☐ |
| CMP-F-19 | Travel insurance offer | None | — | Business (partner, licence) | P3 | ☐ |
| CMP-F-20 | Coupons and offers on the review page | None | CUS-26 | Business, API | P2 | ☐ |
| CMP-F-21 | Price lock for a fee | None | — | Business (holds money risk) | P3 | ☐ |
| CMP-F-22 | Paid "zero cancellation" or free date change | None | — | Business | P3 | ☐ |

### After booking
| ID | Feature | Ours today | Backlog | Needs | Pri | Confirmed |
|---|---|---|---|---|---|---|
| CMP-F-23 | E-ticket download and email | PDF e-ticket itinerary: download, attachment, resend (C5) | CUS-16, FLT-03 | Supplier, API | P0 | ☐ |
| CMP-F-24 | Cancel with the refund amount shown first | Request only (ADR 0029) | CUS-18, FLT-04 | Supplier | P0 | ☐ |
| CMP-F-25 | Refund tracker | None | CUS-19 | API, UI | P0 | ☐ |
| CMP-F-26 | Date change | None | CUS-20 | Supplier | P2 | ☐ |
| CMP-F-27 | Web check-in link per airline | None | — | Business (airline link list) | P2 | ☐ |
| CMP-F-28 | Fare alerts for a route | None | — | API, Notifications, Supplier (search cost) | P3 | ☐ |

---

## Hotels

| ID | Feature | Ours today | Backlog | Needs | Pri | Confirmed |
|---|---|---|---|---|---|---|
| CMP-H-01 | Destination autocomplete: city, area or hotel name | IATA city code | CUS-08, HTL-03 | Supplier (content), API | P1 | ☐ |
| CMP-H-02 | Several rooms, guests per room | One room; child ages supported (`cw/hotels/hotel-search-page.html:92`) | HTL-04 | API, UI | P2 | ☐ |
| CMP-H-03 | Sort: price, star rating, popularity, guest rating | No sort | — | UI (price, stars); Supplier (popularity, guest rating) | P1 | ☐ |
| CMP-H-04 | Filters: price, star rating, free cancellation, board (breakfast), pay at hotel | None | — | UI (`starRating`, `board`, `cancellation`, `feesAtProperty` are returned) | P1 | ☐ |
| CMP-H-05 | Filters: amenities, area, property type, chain, guest rating | None | HTL-03 | Supplier (content) | P2 | ☐ |
| CMP-H-06 | Hotel cards with photo, guest rating, area and inclusions | Name, stars, board, cancellation, price; no media | CUS-08, HTL-03 | Supplier (content), UI | P1 | ☐ |
| CMP-H-07 | Map view of results | None | — | Supplier (coordinates), new map service (ADR) | P2 | ☐ |
| CMP-H-08 | Hotel detail page: gallery, amenities, policies, check-in times, location | None (results only) | HTL-03 | Supplier (content), API, UI | P1 | ☐ |
| CMP-H-09 | Room types grouped per hotel, each with rate plans (room only, breakfast; refundable or not) | One offer per room and board, listed flat; `HotelPropertyResponse` has no property id, and matching on name and address is fragile | — | API (`propertyId`), UI | P1 | ☐ |
| CMP-H-10 | Guest reviews and ratings | None | — | Supplier or licensed review content | P2 | ☐ |
| CMP-H-11 | Strike-through price and discount badge | None | CUS-26 | Business (only for a real, recorded promotion) | P2 | ☐ |
| CMP-H-12 | Special requests to the hotel | None | — | Supplier | P2 | ☐ |
| CMP-H-13 | Pay at hotel, or part payment now | Fees payable at the hotel shown | — | Business, Payments | P3 | ☐ |
| CMP-H-14 | Voucher download and email | PDF voucher: download, attachment, resend (C5) | CUS-16 | API | P0 (for a hotel launch) | ☐ |

---

## What we will not adopt
- **The competitor's look:** brand, colour scheme, logo, illustrations, icon set, copy or layout trade dress (`design-system.md`).
- **Fake urgency:** "only 2 left", "15 people are looking" or countdowns. Allowed only if a supplier returns the fact and we show its source.
- **Pre-ticked extras:** insurance, donations or add-ons must be opted into.
- **Invented reference prices:** a strike-through needs a real, recorded promotion (CUS-26).
- **Indian-market specifics:** GST invoices, UPI, government special fares, unless our market has an equivalent (Q2).

---

## UI direction (design-director review, 2026-10-18)
The `design-director` agent read the customer-web templates and the API contract. Its conclusions, adopted here:
- **Most patterns fit today's primitives:** `.segmented` for trip types and sort tabs, `.meta-list` for card details, `<details>` for fare details, and the existing numbered stepper.
- **New primitives needed:**
  - a sticky modify-search bar;
  - a filters component shared by flights and hotels (generalised from `cw/flights/flight-filters.*`);
  - a guests popover shared by flights and hotels (generalised from `cw/flights/search/traveller-picker.*`);
  - a sticky price-summary aside in checkout.
- **Show nothing we do not have:** hide a duration or layover when the API sends null, and never estimate it.
- **No airline logos:** we hold no licence for them.
- **The idle "Book with confidence" row of three icon cards** on the flight search page breaks our own brief ("rows of identical icon cards"). It becomes one line of text.
- **Trips:** shown as itinerary rows with route codes and dates, with Upcoming and Past tabs. The ISO dates (`createdAt.slice(0, 10)` in `cw/trips/trips-page.ts` and `cw/booking/booking-page.html`) become en-GB dates.
- **E2E contract to keep:** `.offers > li`, `.offer`, `li.trip`, the "Select this flight" and "Selected" button names, the headings, the ids and the focus moves (`tests/e2e/support/flight-search.ts`, `hotel-booking.spec.ts`). Grouping several fares under one itinerary (CMP-F-14) would change `.offers > li`, so it waits for fare-family data and an agreed test change.

## Step-by-step plan
Each step is one batch and one PR, ships independently, and keeps every existing journey and E2E selector. Before and after screenshots per batch use REA on our own build (ADR 0034), and the `ui-qa-specialist` checks 360, 768 and 1440px with axe.

| Step | Scope | Gap IDs | Needs | Blocked by |
|---|---|---|---|---|
| 1 ✅ | **Clean-up and trips:** remove the icon-card row; typed " · " strings become `.meta-list`; trips as itinerary rows with Upcoming and Past tabs; en-GB dates | — (design brief) | UI | — |
| 2 | **Flight results density:** sticky modify-search bar; duration and layover on rows; "Shortest" sort and the best value on each sort tab; bag and refundable filters; filter counts | CMP-F-08, F-11, F-12, F-13 (shortest), F-15 (layover) | UI | — |
| 3 | **Fare details:** expandable price breakdown, baggage, refund and change rules per offer, without grouping | CMP-F-16 (results), F-15 | UI | — |
| 4 | **Hotel results:** shared filters (stars, board, free cancellation), sort by price and stars, inclusion badges, guests popover | CMP-H-03 (part), H-04 | UI | — |
| 5 | **Booking layout:** sticky price summary on desktop; price-change alerts unchanged. Date strip without prices and recent searches | CMP-F-09 (dates), F-07 | UI | Date strip: product-owner approval, since each click is a supplier search |
| 6 | **API we own:** airport and city lookup with autocomplete; carrier names; checkout price breakdown; hotel `propertyId` and grouped rooms; refund tracker | CMP-F-02, F-10, F-16 (checkout), H-09, F-25 | API, UI | — |
| 7 | **Fare families, full fare rules, e-tickets, cancel with quote** | CMP-F-14, F-15, F-23, F-24 | Supplier | Amadeus sandbox (FLT-01 to FLT-04) |
| 8 | **Hotel content:** photos, detail page, autocomplete, amenities | CMP-H-01, H-05, H-06, H-08 | Supplier | Hotel supplier (HTL-01) |
| Later | Seats, extras, coupons, insurance, price lock, alerts, map, multi-city, multi-room | the rest | Supplier, Business | Decisions recorded in `requirements/open-questions.md` |

Steps 1 to 5 need no backend change. Step 6 adds API work we fully own. Step 7 onward waits for supplier access, which is already on the roadmap.

---

## Walkthrough checklist (to confirm this list)
Done by a person, on the public site, as an ordinary customer, without tools. Note features and steps only; take no copies of code, images or text.
1. **Flight search:** trip types, autocomplete, the date picker (are prices shown per day?), travellers and class, special fares.
2. **Flight results:** modify-search bar, date strip, every filter and sort, the fare options per flight, the flight details panel.
3. **Flight review:** fare summary, seats, extras, insurance, coupons, traveller form, payment options.
4. **Hotel search and results:** destination types, rooms and guests, filters, sort, card contents, map.
5. **Hotel detail and review:** gallery, room types and rate plans, policies, special requests, payment options.
6. **After booking** (from the help pages if no booking is made): tickets and vouchers, cancellation, date change, refund tracking.

Tick the *Confirmed* column, add any feature this list misses with a new ID, and strike any row that does not match.
