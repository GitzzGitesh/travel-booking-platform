import type { Route, UrlSegment } from '@angular/router';
import {
  knownLandingRoute,
  landingRouteFor,
  landingRoutes,
  otherRoutesFrom,
} from './landing-routes';

describe('landing routes', () => {
  it('has one ASCII, lowercase and unique slug per suggested route', () => {
    const slugs = landingRoutes.map((route) => route.slug);
    expect(slugs).toHaveLength(18);
    expect(new Set(slugs).size).toBe(slugs.length);
    for (const slug of slugs) {
      expect(slug).toMatch(/^[a-z]+(-[a-z]+)*$/);
    }
    expect(landingRouteFor('tunis-to-paris')).toMatchObject({
      from: { code: 'TUN' },
      to: { code: 'CDG' },
    });
  });

  it('F-144: matches known slugs only', () => {
    const match = (...paths: string[]) =>
      knownLandingRoute(
        {} as Route,
        paths.map((path) => ({ path }) as UrlSegment),
        {} as never,
      );
    expect(match('flights', 'djerba-to-paris')).toBe(true);
    expect(match('flights', 'tunis-to-atlantis')).toBe(false);
    expect(match('flights', 'Tunis-to-Paris')).toBe(false); // one address per page
    expect(match('flights', 'tunis-to-paris', 'x')).toBe(false);
  });

  it('links the other routes from the same airport, never itself', () => {
    const others = otherRoutesFrom(landingRouteFor('djerba-to-paris')!).map((route) => route.slug);
    expect(others).toEqual(['djerba-to-marseille', 'djerba-to-frankfurt']);
  });
});
