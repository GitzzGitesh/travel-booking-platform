import {
  AngularNodeAppEngine,
  createNodeRequestHandler,
  isMainModule,
  writeResponseToNodeResponse,
} from '@angular/ssr/node';
import compression from 'compression';
import express from 'express';
import { readFileSync, readdirSync } from 'node:fs';
import { join, relative } from 'node:path';
import { publicOrigin } from './app/seo/public-origin';
import { robotsTxt, sitemapXml } from './app/seo/site-pages';
import { contentSecurityPolicy, inlineScriptHashes, securityHeaders } from './security-headers';
import { createServerErrorHandler } from './server-error-handler';
import { cacheControl } from './static-cache';

/** Angular's own flag: false in a production build, set by the development server otherwise. */
declare const ngDevMode: unknown;

const browserDistFolder = join(import.meta.dirname, '../browser');

/** The branded error page (public/errors/500.html), read once at startup; null if it cannot be read (plain text then). */
function tryRead(path: string): string | null {
  try {
    return readFileSync(path, 'utf8');
  } catch {
    return null;
  }
}

const errorPage = tryRead(join(browserDistFolder, 'errors/500.html'));

/** Every page the build wrote, read once at startup for the hashes of its inline scripts (ADR 0059). */
function builtPages(): string[] {
  try {
    return readdirSync(browserDistFolder, { recursive: true, encoding: 'utf8' })
      .filter((file) => file.endsWith('.html'))
      .map((file) => readFileSync(join(browserDistFolder, file), 'utf8'));
  } catch {
    return []; // no hash: the policy is stricter, never weaker
  }
}

const isDevServer = typeof ngDevMode === 'undefined' || !!ngDevMode;
const csp = isDevServer ? null : contentSecurityPolicy(inlineScriptHashes(builtPages()));

const app = express();
app.disable('x-powered-by');
app.use(securityHeaders(csp));
app.use(compression());
const angularApp = new AngularNodeAppEngine();

// This server only renders the Angular app. It hosts no API endpoints: the frontend talks only
// to the backend Api (ADR 0009, .claude/rules/frontend-angular.md).

/**
 * For search engines (CUS-25): only a site given its public origin may be crawled (F-145). Read per request, so the
 * answer follows the host's configuration, not the build's.
 */
app.get('/robots.txt', (_req, res) => {
  res
    .type('text/plain')
    .set('Cache-Control', 'no-cache')
    .send(robotsTxt(publicOrigin(process.env['PUBLIC_ORIGIN'])));
});
app.get('/sitemap.xml', (_req, res) => {
  const sitemap = sitemapXml(publicOrigin(process.env['PUBLIC_ORIGIN']));
  res.set('Cache-Control', 'no-cache');
  if (sitemap === null) {
    res.status(404).type('text/plain').send('Not found');
    return;
  }
  res.type('application/xml').send(sitemap);
});

/**
 * Serve static files from /browser
 */
app.use(
  express.static(browserDistFolder, {
    index: false,
    redirect: false,
    setHeaders: (res, path) => {
      res.setHeader('Cache-Control', cacheControl(relative(browserDistFolder, path)));
    },
  }),
);

/**
 * Handle all other requests by rendering the Angular application.
 */
app.use((req, res, next) => {
  // A page names the build's files, so it is checked again on each visit; a route may say otherwise (the 404).
  res.set('Cache-Control', 'no-cache');
  angularApp
    .handle(req)
    .then((response) => (response ? writeResponseToNodeResponse(response, res) : next()))
    .catch(next);
});

/**
 * Final error handler: the branded 500 page (or plain text), never a stack trace.
 */
app.use(createServerErrorHandler(errorPage));

/**
 * Start the server if this module is the main entry point, or it is ran via PM2.
 * The server listens on the port defined by the `PORT` environment variable, or defaults to 4000.
 */
if (isMainModule(import.meta.url) || process.env['pm_id']) {
  const port = process.env['PORT'] || 4000;
  app.listen(port, (error) => {
    if (error) {
      throw error;
    }

    console.log(`Node Express server listening on http://localhost:${port}`);
    if (errorPage === null) {
      console.error(
        'SSR error page (errors/500.html) could not be read: errors are sent as plain text',
      );
    }
  });
}

/**
 * Request handler used by the Angular CLI (for dev-server and during build) or Firebase Cloud Functions.
 */
export const reqHandler = createNodeRequestHandler(app);
