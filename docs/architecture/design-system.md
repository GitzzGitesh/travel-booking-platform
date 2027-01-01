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
- **customer-web is iOS-style (product owner, 2026-12-27):** clean, smooth, premium and minimal, and still Ahlan Trips (its logo, name and orange). This brief supersedes the earlier boarding-pass and departure-board direction where they conflict:
  - system type (San Francisco first), large bold headings and a lot of white space;
  - frosted glass on three surfaces only, the header, the tab bar and the search card (`backdrop-filter`, with an opaque white fallback and under `prefers-reduced-transparency`);
  - white cards with 20px corners, a hairline border and very soft shadows;
  - pill controls: the iOS segmented control (white thumb on a grey track), pill tabs, and an orange gradient pill for the CTA;
  - orange only for CTAs and active states; grey secondary text; no heavy colours. Icons, category labels, stop counts, footer text and icon tiles are ink or grey. The one other use is the iOS tint rule: text links and disclosure summaries ("Flight details") are `--color-accent-text`;
  - **one gradient pill per view:** the page's own primary action (Search, Continue, Pay, the selection card's confirm). Every other action is a grey fill pill (`.btn-outline`: the header's Sign in, WhatsApp) or an ink pill (`.btn-dark`: a chosen result's "Selected", the commit button of a sheet: Done, Show N flights);
  - **the active vocabulary has three steps:** selected in a set is the white thumb (segmented control) or the soft orange pill (pill tabs, the header's and the switch's pill links, the tab bar); the chosen object is the 2px orange ring (a result); the current step is the gradient (the booking stepper). The calendar's chosen days are ink on a soft orange range by design: an ink day reads at a glance among 30 numbers, as in iOS Calendar;
  - bright, high-key photographs (hero, offers, destinations, the hotels page), self-hosted in `public/images` (`CREDITS.md`).
- admin-web keeps the earlier, denser look: customer-web restyles the shared primitives in its own `styles.css`, so the shared files change only by new token names.

**Avoided on purpose**, because they make a page look templated:

- all-caps labels above fields;
- rows of identical icon cards;
- glows, and gradients anywhere but the CTA pill and the scrims under text on a photo;
- a single bright accent on a black page;
- hover lifts on cards that are not links.

## Colour

| Token                           | Value                                           | Role                                                                     |
| ------------------------------- | ----------------------------------------------- | ------------------------------------------------------------------------ |
| `--color-brand` (signal orange) | `#f2600c`                                       | CTA and active fills only. Always ink text on it (5.1:1), never white.   |
| `--cta-gradient`                | `#ff8a3d` to `#f2600c`                          | The CTA pill (ink text 7.2:1 to 5.1:1). customer-web only.               |
| `--color-accent-text`           | `#b63f00`                                       | Orange as text, active labels and the focus ring (5.7:1 on white).       |
| `--color-ink`                   | `#1d1d1f` (customer-web), `#1c1e21` (admin-web) | Text.                                                                    |
| `--color-muted`                 | `#6e6e73` (customer-web)                        | Grey secondary text on opaque white or the canvas only (5.07:1, 4.66:1). |
| `--color-label`                 | `#515154`                                       | Small grey labels and hints on glass (5.6:1 at worst).                   |
| `--color-fill`                  | `#e8e8ed`                                       | Segmented track, grey buttons; text on it is ink-2 (8.7:1).              |
| `--color-hairline`              | `rgb(0 0 0 / 0.08)`                             | Card borders and separators (decorative).                                |
| `--color-canvas`                | `#f5f5f7` (customer-web), `#f1f2ef` (admin-web) | Page background.                                                         |
| `--color-surface`               | `#ffffff`                                       | Cards and sheets.                                                        |
| `--color-line-strong`           | `#8d9189`                                       | Text-input borders (3.2:1, WCAG 1.4.11).                                 |

- Focus is a 2px `#b63f00` ring (the part that meets 3:1) with a soft orange halo (`--focus-halo`).
- **Feedback colours** each have a soft tint for backgrounds: success `#16733f`, danger `#b42318`, warning text `#8a4b00`, info `#1f5fbf`.
- **Contrast** was measured for every pair in `tokens.css`, which records the ratios.

## Type

- **customer-web (2026-12-27):** the system font stack, San Francisco first: `-apple-system, BlinkMacSystemFont, "SF Pro Text", "SF Pro Display"`, then the self-hosted **Figtree** (`public/fonts/FONTS.md`, SIL OFL 1.1), then `system-ui`. `--font-sans`, `--font-display` and `--font-numeric` all point at it; numbers stay tabular. Roles: large title (page h1) `clamp(1.875rem, …, 2.5rem)` 700; title (section h2) `clamp(1.5rem, …, 1.75rem)` 700; headline (card h3) 17px 600; subhead 15px; footnote 13px (labels, captions); nothing under 12px.
- **admin-web:** Archivo, variable on weight and width (SIL OFL 1.1, self-hosted, Latin and Latin Extended).
  - Normal width for reading.
  - Condensed (`font-stretch: var(--stretch-condensed)`, heavy weight) for airport codes, times, prices and booking references.
  - Tabular figures wherever numbers are compared (times, prices, tables).
- **Scale:** classical, 12, 14, 16, 18, 21, 24, 30, 36, 48 and 60. Headings are sentence case. Lines stay under about 75 characters.

## Layout

- **customer-web home (iOS-style, 2026-12-27):**
  - The hero is a bright photograph (Paris for flights, a hotel room for hotels; `public/images/hero`, served with `srcset` and `fetchpriority="high"`) with a light white wash at the top and a fade into the canvas at the foot. The page's h1 ("Search flights", "Search hotels") is visually hidden (product owner, 2026-12-27): the product switch and the search card carry the page, and screen readers still get the heading.
  - The header is sticky frosted glass with ink text, over the hero too; once the page scrolls it turns more opaque and a hairline shows under it. Away from the hero it shows Flights and Hotels as pill tabs. Logo 40px, bar 4rem.
  - The product switch (Flights and Hotels; Villas and homestays, Holiday packages, Visa and Travel insurance marked Soon, with no link) is an opaque white pill bar (so glass never sits on glass) overlapping the search card's top edge; phones get a grid of three. Its links and the header's products are one primitive, `.pill-link` with `.product-icon` (`styles.css`).
  - The search card keeps its place and fields: a glass card, the trip type as an iOS segmented control whose thumb slides on a spring, the fields (route with a round swap control, then dates and travellers, or the hotel's destination, dates and guests), route chips, and a 56px gradient pill search button centred on its bottom edge (full width on phones).
  - **Pill-fill fields (2026-12-27):** each field is a rounded grey pill (`--color-fill`, `--radius-field-pill` 40px; the hotel guests box drops to the card radius once a child's age is added), set apart from the next by a gap, all pills in a row as tall as the tallest (on wide screens the messages sit in a row of their own under the pills, a subgrid, so an error never stretches the pills beside it; with a child added the guests box takes half the row). Each keeps its visible label, led by a small line icon (plane, pin, calendar, people; CSS masks, so they take the text colour), with the bold value and a grey hint under it. Focused, or while its calendar or traveller sheet is open, a field turns warm white (`--color-field-focus`) with a 1.5px orange edge and a soft orange shadow, grows to 1.015, rises 1px, and its label turns orange (`--color-accent-text`, readable on it); the text stays dark (product owner, 2027-01-01, replacing the ink fill). The edge, tint and shadow are one pseudo-element fading in over 220ms (`--duration-field`), so only opacity and transform move. Only one field is lit at a time. When a value is newly chosen (a complete code, a date, the travellers, applied once the calendar or sheet closes) the value pops in (a small scale) and an orange tick (`--color-accent-text`, decorative, a pseudo-element) shows at the field's inline end for `--duration-tick` (1.6s). The tick and pop answer a new value only (`ui/pop.ts`, `data-pop`), never focus alone and never the page's first render. The orange edge is also the keyboard focus ring (over 3:1); a transparent outline keeps it visible in forced colours. White text never sits on the orange brand colour (3.3:1).
  - **Errors in the card:** a field the search could not use gets a 2px red ring (6.5:1 on the card), its message (still linked by `aria-describedby`) fades in under it, and on each search attempt the fields the search could not use shake once (`translate`, 400ms; `data-shake`, `ui/pop.ts`). A field that turns invalid while the person types or clicks never shakes. The ring appears at once (no animated `box-shadow`).
  - Below the search, on both search pages: offers (photo on top, 4, 2 or 1 per row; on the hotels page the hotel offers show a hotel room photo), why book with us (one card, three quiet statements led by small ink line icons), flights from Tunisia as an inset-grouped list (no prices), and four destination photo cards (Paris, Istanbul, Dubai, Casablanca) with the city in white over a bottom scrim.
  - Hotel room photos never appear on a specific hotel's result card: the supplier gives no property photos.
  - The footer is light: the canvas under a hairline, small grey text, white pill and circle controls, and a grey fill WhatsApp pill. No decorative wordmark: the logo is the footer's only brand mark.
  - **Mobile tab bar** (below 900px, where the header's links and Sign in hide): a fixed glass `<nav aria-label="Quick navigation">` with Flights, Hotels, My trips and Sign in / Sign out, `aria-current="page"` on the current tab, clear of the home indicator (`viewport-fit=cover`, `env(safe-area-inset-*)`). The page is padded by its height and sticky selection bars sit above it, so it never covers content. The header's Menu button and dialog stay.
  - Photographs are self-hosted (CSP, privacy), lazy-loaded except the hero, `object-fit: cover`, and decorative inside links that name the place.
- **customer-web pages (iOS-style, 2026-12-27)**
  - Pages on the light grey canvas, with content on white 20px cards; left-aligned, in a 1200px column. Page h1s are large titles, section h2s titles.
  - Search is one glass card, in this field order: the route (origin, the round swap control, destination), then dates, then travellers and cabin, with the gradient search pill under it.
  - **Flight results** are white itinerary cards: departure time, then a thin route line with a dot and the stops, then arrival. Times and the price are 1.5 to 1.75rem, bold and tabular; the price sits right of a hairline, with a pill Select button. Result cards are not links, so they do not lift on hover (only their Select button acts). The chosen one keeps a 2px orange ring, and its Select button turns into an ink "Selected" pill. Filters sit in a sticky white card on wide screens and in a sheet (with a grabber) on phones; sort is a segmented control and Filters a grey pill.
  - **The selection** (flight or room) is a white card floating at the foot of the results, above the tab bar on phones: the route or stay in grey, the total in bold ink, the price check in success or danger text, and the gradient pills to confirm the price and continue.
  - **Hotel results** use the same cards without a photo: the property name (18px bold), then its rating, address, room, board and terms in grey, the price on the right.
  - **The booking page** moves through a real sequence (travellers, then payment, then confirmed), so it is a numbered stepper: 28px pill dots joined by a hairline, the current step on the orange gradient with ink text, done steps ink with a white check, confirmed in success green. Travellers and the payment method are cards whose legend is the card title; fields are 48px with 12px corners, an orange border and halo on focus. Pay and Continue are gradient pills, full width on phones. The reference is large and tracked.
  - **The itinerary** uses the same cards and titles; in print the header, footer, tab bar, shadows and glass are dropped (`styles.css`).
  - **My trips** is a large title, Upcoming and Past as a segmented control, and one white card per trip, the whole card being its one link (it lifts on hover); its status is a pill and its price bold on the right. Signed out and empty states are one centred card.
- **admin-web**
  - The same tokens, denser.
  - A carbon navigation rail.
  - 14px tables with tabular figures.
  - One status badge vocabulary for every state machine.
  - Each page has a header (title, key facts), then actions, then history.
  - Approving actions are filled; refusing and withdrawing are outlined.
  - Maker-checker steps say who asked.
  - **Queue tiles** (start page, `home/dashboard.ts`, BO-1): a grid of white bordered tiles, each one link with a large tabular count over its label; a zero count is muted, a failed count reads "Count unavailable" on that tile only, and a tile shows only with the permission of the list it opens. No money figures and no motion.
  - **Search forms with several criteria** (`orders/order-search.ts`) keep their criteria in the URL, label time zones in the field label ("Created from (UTC)"), mark a refused field with `aria-invalid` and a message tied by `aria-describedby`, and announce the result count in a status region.

## Images

- **Self-hosted only:** every photograph is downloaded once into `customer-web/public/images` (WebP, with `width` and `height` for its ratio) and credited in `public/images/CREDITS.md` (free licences such as Unsplash's). Pages never hotlink a third-party image (privacy, reliability, the CSP).
- **Bright, high-key photos only**, never dark or dull ones: Paris for the flights hero and a hotel room for the hotels hero; a wing, a beach hotel, the Tunis medina and a passport flatlay for the offers; Paris, Istanbul, Dubai and Casablanca for the destinations.
- **Loading:** the hero is not lazy (it is the LCP: `srcset`, `sizes="100vw"`, `fetchpriority="high"`); every other photo is `loading="lazy"` and `decoding="async"`, all `object-fit: cover`.
- **Text on a photo** only on the destination cards, always over a bottom scrim (black at 60% fading out by 70%), white and at least 18px bold. Photos inside a link that names the place keep `alt=""`.
- **No stock photo on a specific hotel:** the supplier sends no property photos, so a hotel result card, the selection and the booking page show none. Hotel room photos illustrate only the hotels page (its hero and offers); putting one on a named hotel would misrepresent it.

## Motion

- **Tokens:** `--ease-out`, `--ease-in-out`, and durations `instant` 90ms, `quick` 160ms, `base` 240ms and `enter` 360ms, plus a 40ms `stagger` (`tokens.css`). For customer-web's spring feel: `--ease-spring` (a damped `linear()` spring, with a cubic fallback), `--ease-sheet`, `--duration-spring` 400ms, `--lift` -2px and `--press-scale` 0.97. customer-web adds, in its `styles.css`: `--ease-smooth` (`cubic-bezier(0.22, 1, 0.36, 1)`, a long soft settle without overshoot, for fills, reveals, dialogs and the swap), `--duration-fill` 400ms, `--duration-reveal` 500ms, `--duration-field` 220ms, `--duration-dropdown` 200ms, `--duration-swap` 350ms, `--duration-toggle` 250ms, `--duration-sweep-fill` 300ms, `--duration-press` 120ms, `--press-scale-chip` 0.96, `--duration-tick` 1600ms, `--duration-sweep` 1200ms, `--shadow-cta-raised` (the search button's hover shadow) and `--swap-shift` 2.5rem. The spring stays for presses, lifts and the segmented thumb (the search card's trip type slides in 250ms on `--ease-smooth`).
- **Motion libraries (ADR 0041):** GSAP with ScrollTrigger drives the logo intro, the scroll reveals and the flight path. The hero photograph stays still and there is no search loading overlay (removed 2026-12-28: a zoom under the frosted search card and a looping overlay kept the page busy enough to slow searches; the skeletons are the loading state). GSAP loads only in the browser after hydration, through `ui/motion.ts` (lazy chunks, never in the server render). The booking-confirmed mark and the shared card photo use neither: CSS and the View Transitions API. Their easing is `power4.out`, the same curve as `--ease-smooth`. Every motion is decorative: if they fail to load (`<html data-motion="off">`) the page stays as the server rendered it. **Lite** (under 768px, coarse pointers or Save-Data): no parallax and no clip reveal, shorter durations (reveal 400ms) and a 40ms stagger, and the flight path draws once instead of following the scroll; Save-Data also drops the intro.
- **First visit, logo intro** (`ui/intro-flight.ts`, started by `app.ts`): a small plane flies a dotted path from the left into the logo's suitcase (under 768px a shorter climb from just left of the logo's foot, so it stays on screen), the path fades and the logo pulses once (1.1s; 0.8s without the pulse when lite). It is decorative and click-through, beside the logo, which never hides or moves away, and nothing waits for it. It plays only at the top of a visible page, if GSAP is ready within 2.5s of the page starting to load, and once per browser (`localStorage` `ahlan.intro.v1`; a storage error counts as a repeat visit). Never under reduced motion or Save-Data, never in the server render.
- **Arriving on a search page:** the search card fades and rises 16px (opaque within 160ms, settled in 400ms). CSS only, so it runs on the server's HTML, and hydration keeps the same nodes. It plays on the document's first page only: from the first navigation on, `<html data-navigated>` (`app.ts`) turns it off, so switching Flights and Hotels never replays it.
- **Switching Flights and Hotels:** the product switch's current pill slides to the other product (a router view transition, `withViewTransitions` in `app.config.ts`, only between the two search pages; the pill's group is multiplied so the words under it stay readable) while the rest of the page changes at once (no cross-fade of two pages at different scroll positions). Every other navigation runs its transition with no animation (`html.vt-instant`; skipping it would make the router log an AbortError), except one: a home card whose link opens a search page (a destination card's flight search, an offer's search) hands its photo frame to the hero, so the photo grows into the hero's photograph (500ms, `--ease-smooth`) while the rest of the page changes at once; the search card and the header are their own groups above the growing photo, so it never covers them, and they and the product pill show in place from the first frame (`ui/shared-photo.ts` names the clicked card's frame, `html.vt-shared` names the hero's photograph once the page has updated). The links and their queries are unchanged, and there are no detail pages, so the hero keeps its own photograph: the card's photo cross-fades into it. Where the View Transitions API is missing, under reduced motion, or on a modified click, the page changes at once.
- **Search results arrive:** a skeleton holds their place (grey bars with a light band sweeping across, a transform on a pseudo-element; My trips keeps its shimmer), then the flight or hotel rows rise on the spring with a short stagger (transform only, never opacity, so axe and people read them at full contrast from the first frame). The selection card rises into place the same way.
- **Booking confirmed:** above the confirmation text, a soft green disc opens, a ring draws round it and a tick follows (about 600ms, once, CSS stroke-dashoffset and clip-path; decorative, aria-hidden). The confirmation text and headings are unchanged and announced as before.
- **Scroll reveal** (`ui/reveal.ts`, GSAP ScrollTrigger), on the home page's two photo groups, the offers and the destination cards: a card still below the fold once the page has hydrated waits hidden, then fades and rises 24px as it scrolls into view (500ms), 80ms behind the card before it in its row, while its photograph is uncovered from the foot (a clip-path reveal) and settles from a 1.12 zoom (600ms). Lite: a 16px rise in 400ms, a 40ms stagger and no clip. Only the browser adds the hidden state, after hydration, and never to a card already in view or above it (one scrolled past in a jump shows at once; offers a filter adds appear in view and are never hidden); print shows everything. The server's HTML and a page without JavaScript show everything. The promises and the routes board do not reveal.
- **Flight path** (`ui/flight-path.ts`): a decorative dotted line (aria-hidden) from an orange dot to a plane, over the destination cards, draws itself as the page scrolls past it (scrubbed; drawn once in 600ms when lite), and the plane appears at its end. Without JavaScript, under reduced motion, and when it is already in view as the page becomes ready (a short window, Back to a scrolled page), the whole path and the plane show. The reveals and the path measure the fold only after Back or Forward has restored the scroll position.
- **Everything else answers a person's action:**
  - press: buttons, chips, tabs and segments scale to 0.97 on the spring;
  - the search button (`ui/search-button.ts`, both search pages): on hover a deeper orange sweeps across it, it rises 2px with a deeper shadow and its icon moves 2px; pressed, it goes to 0.97 in 120ms and a soft white ripple opens from the point pressed (450ms); while the search runs its words cross-fade to "Searching..." beside a small plane leaving a dotted trail; with results, the plane lands and becomes a check for 600ms. The plane always finishes its 900ms flight, but the results never wait for it. Its size and its accessible name never change, and `aria-busy` follows the search. Idle, one faint band of light crosses it every 4 seconds (product owner, 2027-01-01: the one looping motion on the page);
  - fields light up in orange (see Layout, pill-fill fields); popular route chips fill with soft orange from the inline start and rise 1px on hover with a mouse, and press to 0.96 (on touch they keep only the press, so a tapped chip never looks selected);
  - dialogs: on wide screens the calendar and traveller popovers fade (160ms), rise and grow from their field (400ms; from the field's edge, so from their bottom corner when placed above it, `data-side`) and close the same way in reverse (`transition-behavior: allow-discrete`; browsers without it open and close at once); the search card's calendar, traveller picker and airport list are quicker (200ms, from 98%) and have no dark veil behind them; on phones sheets slide up and back down;
  - the swap control turns half a turn on each press (350ms) while the two codes and their names slide past each other (opacity and translate);
  - the calendar's range is one soft orange pill from the start date to the end date (rounded at a week's or month's edge too), with ink start and end days; only a chosen date pops in, not the end that follows the pointer or the arrow keys while the range is built;
  - select: the segmented thumb slides, the active pill springs in.
- **Hover lift:** whole-card links only (offers, places, trips) rise 2px, with a softer shadow fading in on a pseudo-element; a card's photograph zooms to 1.05 inside its frame. `box-shadow` and `backdrop-filter` are never animated, and only `transform`, `translate`, `scale`, `opacity`, `clip-path` and SVG `stroke-dashoffset` move (no animated width, height or position, so nothing shifts the layout).
- **Never:**
  - white text on the orange brand colour;
  - animate every section on scroll;
  - lift every card on hover (a lift says the whole card is a link);
  - motion that delays content, or content shipped hidden in the server's HTML;
  - a fade longer than 400ms on anything in view when a page or dialog opens (axe reads the page straight away).
- **`prefers-reduced-motion: reduce`** sets every duration and delay to zero and removes lift and press scale (`tokens.css`), and customer-web also drops the logo intro, the card rise, the scroll reveal (nothing is hidden), the flight path drawing (the whole path shows), the photo zoom, the shimmer bands and the view transitions (the card photo too), the loading card's Lottie playback (a still frame), its rotating lines (the first stays) and its bar's segment (a still track), and the booking mark's drawing (it shows complete); the fill and colours change at once, a newly chosen value's tick simply shows (no scale or fade), and the error ring and message still appear. Colour and shadow feedback stays.

## Components and conventions

- **One primitive vocabulary for both apps:** `design-system/primitives.css`, imported by each app after the tokens.
  - Buttons `.btn` with `-primary`, `-outline`, `-dark`, `-ghost`, `-sm`, `-lg`; badges `.badge` with `-brand`, `-attention`, `-success`, `-danger`, `-info`, `-dark`; alerts `.alert` with `-error`, `-warning`, `-info`, `-success`; the `.segmented` control; `.meta-list`.
  - Density is a setting, not a second vocabulary: admin-web sets `--control-min` (36px controls) and `--alert-padding`.
  - App-only primitives stay in the app's `styles.css`: customer-web `.card`, `.glass`, `.lift`, `.pill-tabs`, `.chip`, `.tile`, `.field-*`, `.skeleton`, `dialog.modal-sheet`, `.tab-bar`, and its iOS-style restyle of the shared buttons, badges, alerts and segmented control; admin-web tables, fields, `.summary` and `.action`.
  - admin-web state badges (`<adm-status>`) are `.badge` in the five state tones; its queue chooser is a `.segmented` control.
  - **Facts in a row are a `.meta-list`, never a typed " · " string:** each fact is a list item, so a line wraps between facts, and the dot is drawn in the gap (clipped at the start of a line). Used for the search summaries, what a fare includes, and a stay's rating, address, room and board. Sentences that only screen readers hear may still use the dot.
  - **Date ranges use one calendar** (`customer-web/src/app/ui/date-range-picker`): a flight's departure and return, a stay's check-in and check-out (at least one night and at most 30; days outside that range cannot be picked). Native date inputs stay where a calendar does not help, such as a date of birth.
  - **Airport field is an ARIA combobox** (`customer-web/src/app/flights/search/airport-combobox`), following the ARIA 1.2 pattern, and it lives inside the search card's pill tile. The page keeps the label, the hint line and the error, and the ids `origin`/`destination` stay.
    - **Value:** the form control always holds what the search sends: a chosen airport's code, three typed letters as an upper-case code, or other text as typed, which the page's code validator flags.
    - **Suggestions:** they come from our lookup (`GET /api/v1/flights/airports`), after 2 characters and a 200 ms pause, cached per field, and never during the server render. A city with two or more airports is a group under its name. Each option reads "Tunis-Carthage International Airport, Tunis, Tunisia (TUN)". Three letters that are an airport's code name it on the hint line and open no list.
    - **Keys:** Down and Up open and move, Alt+Down opens, and Enter chooses. Enter with no active option keeps the typed text and submits the search. Escape closes, and a second Escape clears. Tab closes. The pointer never takes focus from the field.
    - **Announcements:** a polite live region (not `role="status"`, which the page's result count uses) says "N airports found", "No airports match", or that suggestions are unavailable.
    - **Unavailable lookup:** a slow, rate-limited (429) or failed lookup never blocks the form; a typed code still searches (F-90).
    - **Look:** the list opens under its field, as wide as the route (the `.pair` is a size container) up to 26rem, from the field's own edge. It fades, rises and grows once, like the pickers' popovers (transform and opacity only, no looping motion; at once under reduced motion). Options are touch-sized (`--tap`), the active one is brand-soft with an accent ring, and the CSS uses logical properties for RTL.
  - **Phone group** (`customer-web/src/app/shared/phone-field.ts`, CUS-09): a country-code select (Tunisia, +216, preselected; every other country by English name) and a national-number input, labelled together by one visible label (`role="group"`), with the value held as one E.164 string so the server contract stays one field. The page keeps the error line under the group and links it with `describedBy`. On the booking page and the account page the group takes a full row; below 400px the code wraps above the number. Countries for nationality and issuing country are the same list (`shared/countries.ts`) as a plain select, with nothing preselected.
  - **Support pages (404, help, legal) share one layout** (`customer-web/src/app/ui/support-page.css`): the page column, a large title, a muted lead line, white `.card` sections and an iOS-style list of links with a chevron; a legal draft notice is an `.alert-warning`. No motion. The static error page (`public/errors/500.html`) is the **one exception to tokens**: it must show when Angular failed, so it has an inline `<style>` with literal brand colours (contrast measured in its comment), no script, and repeats the footer contacts by hand.
  - Components keep only their own layout.
  - Colours, sizes and durations come from tokens, never from hex values in a component. customer-web adds, in its `styles.css`: neutral tints `--color-tint-subtle`/`-hover`/`-press` (0.03, 0.05, 0.09 black), `--color-hairline-strong` (header and tab-bar edges), `--color-scrim` and `--color-backdrop-light` (dialog backdrops), `--color-photo-chip`, `--color-on-photo`, `--color-disabled-text`, `--color-grabber`, `--glass-highlight`, `--text-figure` (result and booking times and prices, and the search card's airport codes; the larger `--text-figure-xl` went with the pill fields), `--press-scale-tab` (reset under reduced motion), the motion tokens above, and the search fields' mask icons `--icon-plane`, `--icon-pin`, `--icon-calendar`, `--icon-people` and `--icon-tick`.
  - Radii: card 20 (`--radius-card`; `--radius-lg` is the shared alias), the search card's pill fields 40 (`--radius-field-pill`), field 14 (`--radius-field`, also alerts), control 12 (`--radius-control`/`-md`/`-icon`), small 10 (`--radius-sm`: skeletons, carrier codes) and pill. The product switch keeps 28px, half its one-row height, so it stays a pill and still has square-enough corners when it wraps.
- **Dates and amounts are British English** (`en-GB`), whatever the browser language: "Sun 14 Feb", "5 November 2026", a 24-hour clock and "TND 540.000". One constant per app sets it (`customer-web/src/app/display-locale.ts`, `admin-web/src/app/shared/money.ts`). It becomes the request's locale once markets and languages are decided (Q2). Amounts keep the currency the API sends and that currency's own decimals.
- **Tests are a contract:** class names, ids, accessible names and texts that unit specs or Playwright use stay. A redesign changes how they look, not what they are called.
- **Accessibility is checked, not assumed:**
  - axe (WCAG 2.2 AA) runs in Playwright on every journey.
  - Keyboard focus is always visible: an orange ring with a soft halo on light surfaces and glass, a lighter orange on carbon (admin-web).
  - No horizontal scroll at 360, 390 or 768px.
  - Live regions and focus moves already in the code are kept.

## Delivery

| Batch | Scope                                                                                |
| ----- | ------------------------------------------------------------------------------------ |
| 1     | Foundation: tokens, font, this document; customer shell and flight search            |
| 2     | Customer results, filters and hotels                                                 |
| 3     | Customer booking, checkout, confirmation, trips and cancellation                     |
| 4     | admin-web: shell, queues and search, order, payment, refunds and access              |
| 5     | Motion and interaction polish; browser QA at 360, 768 and 1440px; accessibility pass |

Each batch is browser-verified (agent-browser) before it is called done.
