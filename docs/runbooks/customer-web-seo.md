# Runbook: customer-web and search engines

Covers CUS-25 (customer-site plan, chunk C6): the route landing pages, `robots.txt`, `sitemap.xml`, and the description, Open Graph and canonical tags.

## The one setting: `PUBLIC_ORIGIN`

The public address of the **production** site, `https://` with no path (for example `https://www.example.com`). The real domain is not decided (Q32).

| `PUBLIC_ORIGIN` | `robots.txt` | `sitemap.xml` | Canonical and `og:url` |
|---|---|---|---|
| Not set, not `https`, or with a path | `Disallow: /` | 404 | None |
| Set | Keeps out `/booking/` and `/trips`, names the sitemap | Home, hotels, help and every route page | On those pages |

**Set it twice, to the same value:**
1. **At build time** (`PUBLIC_ORIGIN=… npx ng build customer-web`): the prerendered pages carry it.
2. **At run time**, on the SSR server: `robots.txt` and `sitemap.xml` read it on each request.

**Never set it on Staging or any test site.** Without it, nothing there is crawled (F-145). `robots.txt` asks crawlers politely; it is not access control.

**To check after a deployment:** open `/robots.txt`, `/sitemap.xml`, and the source of `/flights/tunis-to-paris` (one `<link rel="canonical">`). A sitemap with no canonical tags means the value was missing at build time.

## Adding or removing a route page

Edit `popularDestinations` in `src/frontend/projects/customer-web/src/app/home/popular-routes.ts`; the page, its links and its sitemap entry follow. The airport must be in the Flights reference data (`airports.json`). Say only what is true of the route: no price, frequency or airline claims. An address that is removed answers 404 (F-144).

The legal pages stay out of the sitemap, with `noindex`, until counsel supplies the texts (Q25). Add them to `seo/site-pages.ts` then.
