import type { ErrorRequestHandler } from 'express';

/**
 * Final error handler for the SSR server (F-91). Express's default handler renders the stack trace unless NODE_ENV is
 * 'production'; this one never exposes error details, whatever the environment. It sends the branded static error page
 * (public/errors/500.html, read once at startup) with status 500 and `Cache-Control: no-store`, or plain text when that
 * page could not be read. It logs the error name and message with the request path only: the query string may carry
 * personal data.
 */
export function createServerErrorHandler(errorPage: string | null): ErrorRequestHandler {
  return (error, req, res, next) => {
    const name = error instanceof Error ? error.name : typeof error;
    const message = error instanceof Error ? error.message : '';
    console.error(`SSR request failed: ${req.method} ${req.path}: ${name}: ${message}`);

    if (res.headersSent) {
      // Streaming already started: let Express close the connection.
      next(error);
      return;
    }

    res.status(500).set('Cache-Control', 'no-store');
    if (errorPage === null) {
      res.type('text/plain').send('Internal Server Error');
      return;
    }
    res.type('text/html').send(errorPage);
  };
}
