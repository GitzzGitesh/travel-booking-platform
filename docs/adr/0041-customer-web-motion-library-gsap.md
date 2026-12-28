# 0041. customer-web motion library: GSAP (lottie-web considered, then removed)

- **Status:** Accepted (2026-12-28)
- **Date:** 2026-12-28
- **Deciders:** Product owner (request of 2026-12-28: "an advanced travel motion experience, install gsap and lottie-web")
- **Related:**
  - [0009](0009-frontend-applications-and-rendering.md) (the Angular workspace), [0033](0033-design-phase-specialist-agents.md) (the motion designer's spec).
  - `docs/architecture/design-system.md` (Motion). Number 0040 is taken on another branch.

## Context

The product owner asked for a "travel motion experience" on customer-web: a first-visit logo intro (a plane flying a dotted path into the logo), a slow Ken Burns zoom and scroll parallax on the hero photo, scroll reveals with an image clip reveal, a dotted flight path that draws itself on scroll, and a Lottie airplane in the search loading overlay. CSS can do some of this, but scroll-scrubbed motion and timelines tied to scroll positions need a scroll-timeline engine. Native CSS scroll-driven animations are not in every browser we support. A Lottie animation needs a player.

The constraints are fixed by earlier decisions. customer-web is server-rendered and prerendered (ADR 0009), so nothing may run during SSR or hide content in server HTML. The initial bundle has a budget. The page must stay accessible (WCAG 2.2 AA, reduced motion) and light on phones.

## Decision

We will use two runtime dependencies in customer-web only, pinned to exact versions in `src/frontend/package.json`:

1. **GSAP 3.15.1** (core plus the ScrollTrigger plugin, which ships in the same package). Timelines drive the intro. ScrollTrigger scrubs the hero parallax and the flight path, and triggers the reveals. No other GSAP plugin is used: the easing is `power4.out` (the same curve as our `--ease-smooth`, `cubic-bezier(0.22, 1, 0.36, 1)`), and the intro plane follows its path through `SVGPathElement.getPointAtLength`, so CustomEase and MotionPathPlugin are not needed.
2. **lottie-web 5.13.0**, only its **light SVG player**, as its ES module build (`lottie-web/build/player/esm/lottie_light.min.js`, typed by a small declaration in `customer-web/src/lottie-light.d.ts`; the CommonJS build would need an `allowedCommonJsDependencies` entry), never the full build. The full build evaluates expressions with `eval`, which a strict CSP forbids. The light player renders shape layers without expressions. Our only animation (`public/animations/plane-takeoff.json`) is our own work, made of shape layers only, with no third-party asset. The JSON file itself is the source (it is shipped minified, about 6 kB, 1 kB gzipped, and Prettier skips it); edit it in any Lottie editor and keep it to shape layers.

**Keeping the light player strict-CSP safe.** Two rules keep it so. Never call `lottie.setWebWorker(true)`: its worker path builds a Blob URL and a `new Worker`, which a strict CSP allows only with `worker-src blob:`. And every animation is a same-origin static file (or bundled JSON) with no image assets and no URLs inside, so `connect-src 'self'` is enough for its download (`ui/search-overlay.ts` fetches it from our origin, and aborts the download if the search ends first).

**Licences.** lottie-web is MIT. GSAP is under GreenSock's "Standard no-charge" licence (https://gsap.com/standard-license). Since Webflow acquired GreenSock it is free for commercial use, including every plugin. It is not an OSI licence. Its one restriction is on tools that compete with Webflow's visual builder, which does not apply to a travel booking site. If the licence changes for later versions, we stay on the pinned version or remove GSAP (below).

**Loading.** Both libraries load only in the browser, after hydration (`afterNextRender`), through dynamic `import()` in one module (`app/ui/motion.ts`). They are lazy chunks, outside the initial bundle and never part of SSR or prerender. Other files use `import type` only, and admin-web never references either library: `npm run check:app-boundaries` (`tools/check-app-boundaries.mjs`, in CI) fails on any other value import or dynamic import of `gsap` or `lottie-web`, so neither can slip into the initial bundle, the server bundle or admin-web. ScrollTrigger is registered once. Each consumer builds its tweens in a `gsap.context` and reverts it when destroyed, which kills its tweens and ScrollTriggers and removes their inline styles, so nothing leaks across routes. A failed import sets `data-motion="off"` on `<html>`, and the page stays fully usable, with a CSS fallback for the hero zoom.

**Never hide content in server HTML.** Everything is visible without JavaScript, during SSR and hydration, and if the libraries fail. GSAP sets a hidden start state only on elements still below the fold after hydration. Motion uses transform, opacity and clip-path only, so it causes no layout shift. The hero image stays eager with high fetch priority.

**Intro flag.** The first-visit intro writes one device-storage key, `localStorage` `ahlan.intro.v1` = `"1"`, after it has played, so it plays once per browser; a storage error counts as a repeat visit. It holds no PII, identifier or token and is never sent to the server (`docs/architecture/security.md`, Browser storage). Whether it needs consent in the target markets is an open business question (business-questions checklist #23).

**Reduced motion** (`prefers-reduced-motion: reduce`): no intro, no Ken Burns, no parallax, no reveal movement, no path drawing (the full path shows), no Lottie playback (a static frame), and a static success tick. Content and states appear at once.

**Mobile budget.** Under 768px, on coarse pointers, or with Save-Data: no parallax and no clip reveal (a short fade and rise only), shorter durations and stagger, and the path draws once instead of being scrubbed. With Save-Data there is no intro, no Ken Burns and no Lottie download. The search overlay's line rotation and indeterminate bar run on mobile too (CSS transforms only); only reduced motion stops them. The Ken Burns zoom plays on the document's first page only, never again on later navigations.

**Removal.** Every use is decorative and goes through `app/ui/motion.ts` and the few directives and components that call it. To remove a library: delete its `import()` in `motion.ts` (or the overlay's Lottie import), let the callers fall back to their no-motion path (they already handle a `null` result), then remove the package from `package.json` and `package-lock.json`. No business logic, state or API depends on either library.

## Consequences

**Positive**

- Scroll-scrubbed and timeline motion work in every supported browser, with one easing language and one cleanup mechanism.
- The initial bundle and the server render are unchanged. Content never depends on the libraries.

**Negative / trade-offs**

- Two more runtime dependencies to keep updated (about 120 kB for GSAP and ScrollTrigger, about 170 kB for the light Lottie player, minified, lazy).
- GSAP's licence is not OSI. Its terms must be checked again before each upgrade.

**Follow-ups**

- If native scroll-driven animations reach every supported browser, ScrollTrigger could be replaced by CSS.

## Alternatives considered

| Option                                               | Why not chosen                                                                                                                           |
| ---------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------- |
| CSS only (keyframes, `animation-timeline: scroll()`) | Scroll-driven animations are not in every supported browser, and there is no Lottie in CSS.                                              |
| `@angular/animations`                                | Being deprecated in favour of native CSS; no scroll timeline and no Lottie.                                                              |
| Motion One or anime.js                               | They would cover timelines, but not ScrollTrigger's scrub, pinning-free triggers and refresh handling, and the product owner named GSAP. |
| lottie-web full build                                | It uses `eval` for expressions, which a strict CSP forbids, and is larger.                                                               |
| A third-party Lottie file                            | Licensing and size are unknown. Ours is small and made for the brand colours.                                                            |

## Revision, 2026-12-28 (before merge)

With motion on, the customer-web E2E search and booking journeys failed intermittently; with reduced motion they passed
every time. Two effects ran continuously during exactly those journeys: the hero photograph's Ken Burns zoom and
parallax, which made the frosted search card above it re-blur every frame, and the search loading overlay (a looping
Lottie plane, rotating one-liners and an endless bar). Both were removed with the code only they used, and lottie-web was
uninstalled. GSAP stays for the first-visit logo intro, the scroll reveals and the flight path; the skeleton loaders are
the loading state. After the removal the full suite passed 23/23 twice, in about 55s a run instead of 1.5 to 3 minutes.
Where this ADR describes lottie-web, the Ken Burns zoom, the parallax or the overlay, it no longer applies.
