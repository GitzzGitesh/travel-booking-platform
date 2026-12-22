import { provideHttpClient, withFetch, withInterceptors } from '@angular/common/http';
import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideClientHydration } from '@angular/platform-browser';
import { provideRouter, withInMemoryScrolling } from '@angular/router';
import { routes } from './app.routes';
import { customerApiInterceptor } from './customer-session';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    // A new page opens at its top (the search pages are long now); Back returns to where the customer was.
    provideRouter(routes, withInMemoryScrolling({ scrollPositionRestoration: 'enabled' })),
    provideClientHydration(),
    // The generated client calls the API on the same origin (/api/...): the dev server proxies it
    // (proxy.conf.json); deployed environments route /api to the Api host (hosting story).
    provideHttpClient(withFetch(), withInterceptors([customerApiInterceptor])),
  ],
};
