import { RenderMode } from '@angular/ssr';
import { routes } from './app.routes';
import { serverRoutes } from './app.routes.server';

// The server's wildcard renders the 404 page with status 404, so every app route needs its own server route: a page left
// out would be served as "not found", and a signed-in page would be rendered on the server.
describe('app routes', () => {
  const serverPaths = serverRoutes.map((route) => route.path);

  it('Every_app_route_except_wildcard_has_an_explicit_server_route', () => {
    const appPaths = routes.map((route) => route.path).filter((path) => path !== '**');

    expect(appPaths.filter((path) => !serverPaths.includes(path!))).toEqual([]);
    expect(routes.at(-1)?.path).toBe('**');
    expect(serverRoutes.at(-1)).toMatchObject({
      path: '**',
      renderMode: RenderMode.Server,
      status: 404,
    });
  });

  it('Authenticated_routes_are_client_rendered', () => {
    for (const path of [
      'trips',
      'account',
      'account/wishlist',
      'account/price-alerts',
      'account/wallet',
      'account/notifications',
      'sign-in',
      'booking/:orderId',
      'booking/:orderId/itinerary',
    ]) {
      expect(serverRoutes.find((route) => route.path === path)?.renderMode, path).toBe(
        RenderMode.Client,
      );
    }
  });
});
