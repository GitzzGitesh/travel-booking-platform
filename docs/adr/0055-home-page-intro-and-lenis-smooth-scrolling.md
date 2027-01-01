# 0055. Home page intro, hero parallax and Lenis smooth scrolling

- **Status:** Accepted (2027-01-01)
- **Date:** 2027-01-01
- **Deciders:** Product owner (requests of 2027-01-01, the second of which set the timing and the window's design: "a cinematic intro for Ahlan Trips home page", "Install and use GSAP + ScrollTrigger, and Lenis for smooth scrolling")
- **Related:**
  - Supersedes, in [0041](0041-customer-web-motion-library-gsap.md), the first-visit logo intro with its `localStorage` flag, and the removal of the hero parallax. The rest of 0041 stands (GSAP, lazy loading, reduced motion, removal).
  - `docs/architecture/design-system.md` (Motion), `docs/architecture/security.md` (Browser storage), business-questions checklist #23.

## Context

The product owner wants the home page to open like a film, once per browser session: above the clouds, through an aircraft window, into the page; then a hero photograph that moves slower than the page, and smooth scrolling. 0041's logo intro would play on top of it. 0041 had also removed the parallax, because together with a continuous Ken Burns zoom it kept the page busy during searches.

An intro that starts after the app has loaded would show the page first and then cover it. It must therefore be decided before the first paint, without an inline script (a strict `script-src` forbids those), and it must never keep a visitor from the page.

## Decision

1. **Lenis 1.3.32** (MIT, no dependencies) is added to customer-web, pinned. Like GSAP it is loaded only by `ui/motion.ts`, with `import()` after hydration, and `check:app-boundaries` enforces it. It runs only with a fine pointer on a wide window, never under reduced motion or Save-Data; touch keeps native scrolling. Open dialogs, popovers and lists that scroll on their own are left alone.
2. **The intro** is markup in the home page's HTML, `display: none` and `aria-hidden`. `public/intro-gate.js`, a small blocking same-origin file, turns it on before the first paint, only for a plain `/` (no query: a search link goes straight to its search), a new session and normal motion. A page loaded before it is shown (a typed address, a new tab) waits, and the intro plays when it is first seen. `ui/cinematic-intro.ts` plays it with GSAP.
3. **It never stands in the way.** The gate owns the end: any click, key, wheel or swipe, 5.5 seconds of animation, and 2.5 seconds if the animation has not started (slow or broken app). The layers are drawn unseen behind the still sky first and the animation starts once frames are smooth (at most 0.7 seconds later), so neither a slow start nor its first drawing shortens the time to read. A click that skips it opens nothing beneath it.
4. **The flag** is `sessionStorage` `ahlan.intro.v2` = `"1"`. The old `localStorage` `ahlan.intro.v1` is no longer read or written.
5. **The logo intro of 0041 is removed.**
6. **The hero parallax returns**, tied to scrolling only and not on phones, coarse pointers or Save-Data. There is no continuous zoom behind the search card.

## Consequences

**Positive**

- Measured on an integrated GPU (Intel Iris Xe) at 1440 and 390px: 60 fps through the intro once it plays (a cold browser drops frames before that, with or without the intro), and 59 to 60 fps while scrolling, the same as without the parallax.
- The page, its HTML and its accessibility tree are complete from the start, whatever the intro does.

**Negative / trade-offs**

- A first visit to `/` shows the intro before the page: measurements of the first visit (Largest Contentful Paint) will count it. If that matters for search ranking or conversion, show it less or shorten it.
- One small blocking script on every page, and one more runtime dependency.
- Without a graphics card, scrolling with the parallax is visibly slower (23 fps in a software-rendered test browser).

**Removal:** delete the script tag, `public/intro-gate.js` and `ui/cinematic-intro.*` with its element in `app.html`; delete `ui/smooth-scroll.ts` and its call, then the package. Nothing else depends on them.

## Alternatives considered

| Option | Why not chosen |
| --- | --- |
| Start the intro from the app after hydration | The page would flash before the intro covers it. |
| Cover the page in the server's HTML by default | Without JavaScript, or for a repeat visit, the page would be hidden. |
| GSAP ScrollSmoother instead of Lenis | It moves a wrapper with transforms, which breaks the sticky header. The product owner named Lenis. |
