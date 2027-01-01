import { mergeApplicationConfig, ApplicationConfig, TransferState, inject } from '@angular/core';
import { provideServerRendering, withRoutes } from '@angular/ssr';
import { appConfig } from './app.config';
import { serverRoutes } from './app.routes.server';
import { PUBLIC_ORIGIN, publicOrigin, publicOriginKey } from './seo/public-origin';

const serverConfig: ApplicationConfig = {
  providers: [
    provideServerRendering(withRoutes(serverRoutes)),
    {
      // Set at build time for the prerendered pages and at run time for the server (runbook customer-web-seo.md).
      provide: PUBLIC_ORIGIN,
      useFactory: () => {
        const origin = publicOrigin(process.env['PUBLIC_ORIGIN']);
        inject(TransferState).set(publicOriginKey, origin);
        return origin;
      },
    },
  ],
};

export const config = mergeApplicationConfig(appConfig, serverConfig);
