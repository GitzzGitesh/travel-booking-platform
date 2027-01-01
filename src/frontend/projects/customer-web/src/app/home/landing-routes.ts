import type { CanMatchFn } from '@angular/router';
import { popularDestinations, type Airport, type SuggestedRoute } from './popular-routes';

/** A route with its own public page (CUS-25): the flight search, filled in, at `/flights/{slug}`. */
export interface LandingRoute extends SuggestedRoute {
  /** `tunis-to-paris`: ASCII and lowercase. */
  readonly slug: string;
}

function slugPart(airport: Airport): string {
  return airport.city.toLowerCase().replace(/[^a-z]+/g, '-');
}

/** Every route the home page suggests, and no other list: a route added there gets its page, its sitemap entry and its links. */
export const landingRoutes: readonly LandingRoute[] = popularDestinations.flatMap(({ to, from }) =>
  from.map((origin) => ({ from: origin, to, slug: `${slugPart(origin)}-to-${slugPart(to)}` })),
);

export function landingRouteFor(slug: string | null | undefined): LandingRoute | undefined {
  return landingRoutes.find((route) => route.slug === slug);
}

/** The other pages that leave from the same airport. */
export function otherRoutesFrom(route: LandingRoute): readonly LandingRoute[] {
  return landingRoutes.filter((r) => r.from.code === route.from.code && r.slug !== route.slug);
}

/** "Flights from Tunis (TUN) to Paris (CDG)": the page's heading and title. */
export function landingHeading({ from, to }: SuggestedRoute): string {
  return `Flights from ${from.city} (${from.code}) to ${to.city} (${to.code})`;
}

/** Only known slugs match `flights/:route`; any other falls through to the 404 page (never a soft 200, F-144). */
export const knownLandingRoute: CanMatchFn = (_route, segments) =>
  segments.length === 2 && landingRouteFor(segments[1].path) !== undefined;
