# Design system

The visual language of `customer-web` and `admin-web`. The design freeze on customer-web was lifted by the product owner on
2026-10-10. This document is the brief that every UI change follows. The tokens live in
`src/frontend/projects/design-system/tokens.css`, which each app imports from its own `styles.css`; the apps never import
each other (ADR 0009).

## Direction
- **Subject:** international flights and hotels, for travellers who compare, book and come back to manage a trip.
- **Not a market look:** the product is international and not market-specific.
- **The client's identity, nobody else's (product owner, 2026-12-20):** customer-web carries the Ahlan Trips brand: its logo (`public/brand`), its typefaces and its name in page titles. It borrows no other company's brand, logo or trade dress; admin-web stays neutral.
- **References are for interaction patterns, not looks:** large travel booking sites for search, results and filter patterns; modern travel sites for pacing and motion.
- **Its own vernacular comes from travel itself:** airport codes, departure boards, boarding passes and timetables. The memorable element is the **itinerary set as type**:
  - airport codes, times and prices in condensed numerals;
  - the search form shaped like a boarding pass, with a perforated stub that separates *where* from *who and when*.
- Everything around that one element stays quiet and disciplined.

**Avoided on purpose**, because they make a page look templated:
- all-caps labels above fields;
- rows of identical icon cards;
- decorative gradients and glows;
- tinted near-black standing in for black;
- a single bright accent on a black page;
- the same radius and shadow on every surface.

## Colour
| Token | Value | Role |
|---|---|---|
| `--color-brand` (signal orange) | `#f2600c` | The one loud colour. Primary actions, the route line, the selected state. Always ink text on it (5.1:1), never white. |
| `--color-accent-text` | `#b63f00` | Orange as text or link on light surfaces (5.7:1 on white). Also the focus ring. |
| `--color-ink` / `--color-night` (carbon) | `#1c1e21` | Text, the header band, the boarding-pass stub, admin navigation. |
| `--color-canvas` (stone) | `#f1f2ef` | Page background: a cool neutral, not cream. |
| `--color-surface` | `#ffffff` | Surfaces people read or act on. |
| `--color-line` / `--color-line-strong` | `#d8dad6` / `#8d9189` | Hairlines; strong lines for control boundaries (3.2:1). |

- **Feedback colours** each have a soft tint for backgrounds: success `#16733f`, danger `#b42318`, warning text `#8a4b00`, info `#1f5fbf`.
- **Contrast** was measured for every pair in `tokens.css`, which records the ratios.

## Type
- **customer-web (2026-12-20):** the Ahlan Trips typefaces, self-hosted (`public/fonts/FONTS.md`, SIL OFL 1.1): **Figtree** for text and interface (`--font-sans`), **Libre Caslon Display** for display headings (`--font-display`). Archivo stays for the itinerary set as type (`--font-numeric`): every rule that uses the condensed stretch also names `--font-numeric`.
- **admin-web, and the itinerary in both apps:** Archivo, variable on weight and width (SIL OFL 1.1, self-hosted, Latin and Latin Extended).
  - Normal width for reading.
  - Condensed (`font-stretch: var(--stretch-condensed)`, heavy weight) for airport codes, times, prices and booking references: the itinerary as type.
  - Tabular figures wherever numbers are compared (times, prices, tables).
- **Scale:** classical, 12, 14, 16, 18, 21, 24, 30, 36, 48 and 60. Headings are sentence case. Lines stay under about 75 characters.

## Layout
- **customer-web home (Claude Design version, 2026-12-20):**
  - The hero is a travel photograph under a dark scrim (`public/images`, sources in `CREDITS.md`) that ends soon after the search card, so the next section shows on the first screen. Tunisia is the home base: suggested routes start from Tunis.
  - The search card is one row of fields (route, then a dashed tear line, then dates and travellers), with route chips and the search button below it.
  - The header is sticky: see-through over the hero photograph at the top of a search page, white once the page scrolls (and on every other page), where it also shows Flights and Hotels as icons. The hero has no headline: the product switch (Flights and Hotels; Villas and homestays, Holiday packages, Visa and Travel insurance marked Soon, with no link) is a wide white card of icons overlapping the search card's top edge, and the search button sits centred on the card's bottom edge.
  - Below the search, on the flight and hotel search pages alike: offers (only what Ahlan Trips really offers, with photos and no discount until a real promotion exists, Q17), why book with us (icons), flights from Tunisia as a departure board (no prices: a price is only known once the airline is asked), and destination photo cards.
  - The footer follows the Ahlan Trips site: near-black with a dot grid, logo and motto, the Tunis office's time, WhatsApp, a few of the company's pages and its contacts, and the name in outline.
  - Photographs are self-hosted (CSP) and decorative inside links that name the place.
- **customer-web**
  - A sticky white header (see-through over the search pages' hero photograph until the page scrolls).
  - Pages on the stone canvas, with content on white surfaces.
  - Left-aligned, in a 1200px column.
  - Search is the boarding pass:
    ```
    ┌──────────────────────────────────────────┬┄┄┬───────────────────┐
    │ LHR  ─ ─ ─ ✈ ─ ─ ─  JFK                 │  │ Departure  Return │
    │ London Heathrow        New York JFK      │  │ 1 traveller · Eco │
    └──────────────────────────────────────────┴┄┄┴───────────────────┘
                                                   [ Search flights ]
    ```
  - Results are itinerary rows: departure time, then the route line and stops, then arrival. The price is right-aligned in condensed numerals, the largest number in the row.
  - A booking moves through a real sequence (travellers, then payment, then confirmed), so it is shown as numbered steps.
- **admin-web**
  - The same tokens, denser.
  - A carbon navigation rail.
  - 14px tables with tabular figures.
  - One status badge vocabulary for every state machine.
  - Each page has a header (title, key facts), then actions, then history.
  - Approving actions are filled; refusing and withdrawing are outlined.
  - Maker-checker steps say who asked.

## Motion
- **Tokens:** `--ease-out`, `--ease-in-out`, and durations `instant` 90ms, `quick` 160ms, `base` 240ms and `enter` 360ms, plus a 40ms `stagger`.
- **One orchestrated moment per journey:** search results arrive. A skeleton holds their place, then the rows enter with a short stagger.
- **Everything else answers a person's action:** press, open, expand, select, confirm.
- **Never:**
  - entrance animations on every section;
  - hover lifts on every card;
  - motion that delays content.
- **`prefers-reduced-motion: reduce`** sets every duration to zero (`tokens.css`).

## Components and conventions
- **One primitive vocabulary for both apps:** `design-system/primitives.css`, imported by each app after the tokens.
  - Buttons `.btn` with `-primary`, `-outline`, `-dark`, `-ghost`, `-sm`, `-lg`; badges `.badge` with `-brand`, `-attention`, `-success`, `-danger`, `-info`, `-dark`; alerts `.alert` with `-error`, `-warning`, `-info`, `-success`; the `.segmented` control; `.meta-list`.
  - Density is a setting, not a second vocabulary: admin-web sets `--control-min` (36px controls) and `--alert-padding`.
  - App-only primitives stay in the app's `styles.css`: customer-web `.card`, `.chip`, `.tile`, `.field-*`, `.skeleton`, `dialog.modal-sheet`; admin-web tables, fields, `.summary` and `.action`.
  - admin-web state badges (`<adm-status>`) are `.badge` in the five state tones; its queue chooser is a `.segmented` control.
  - **Facts in a row are a `.meta-list`, never a typed " · " string:** each fact is a list item, so a line wraps between facts, and the dot is drawn in the gap (clipped at the start of a line). Used for the search summaries, what a fare includes, and a stay's rating, address, room and board. Sentences that only screen readers hear may still use the dot.
  - **Date ranges use one calendar** (`customer-web/src/app/ui/date-range-picker`): a flight's departure and return, a stay's check-in and check-out (at least one night and at most 30; days outside that range cannot be picked). Native date inputs stay where a calendar does not help, such as a date of birth.
  - Components keep only their own layout.
  - Colours, sizes and durations come from tokens, never from hex values in a component.
- **Dates and amounts are British English** (`en-GB`), whatever the browser language: "Sun 14 Feb", "5 November 2026", a 24-hour clock and "TND 540.000". One constant per app sets it (`customer-web/src/app/display-locale.ts`, `admin-web/src/app/shared/money.ts`). It becomes the request's locale once markets and languages are decided (Q2). Amounts keep the currency the API sends and that currency's own decimals.
- **Tests are a contract:** class names, ids, accessible names and texts that unit specs or Playwright use stay. A redesign changes how they look, not what they are called.
- **Accessibility is checked, not assumed:**
  - axe (WCAG 2.2 AA) runs in Playwright on every journey.
  - Keyboard focus is always visible: an orange ring on light surfaces, a lighter orange on carbon.
  - No horizontal scroll at 360, 390 or 768px.
  - Live regions and focus moves already in the code are kept.

## Delivery
| Batch | Scope |
|---|---|
| 1 | Foundation: tokens, font, this document; customer shell and flight search |
| 2 | Customer results, filters and hotels |
| 3 | Customer booking, checkout, confirmation, trips and cancellation |
| 4 | admin-web: shell, queues and search, order, payment, refunds and access |
| 5 | Motion and interaction polish; browser QA at 360, 768 and 1440px; accessibility pass |

Each batch is browser-verified (agent-browser) before it is called done.
