import type { NextFunction, Request, Response } from 'express';
import { createServerErrorHandler } from './server-error-handler';

function fakeResponse(headersSent = false) {
  const sent: { status?: number; type?: string; body?: string; headers: Record<string, string> } = {
    headers: {},
  };
  const res = {
    headersSent,
    status(code: number) {
      sent.status = code;
      return this;
    },
    set(name: string, value: string) {
      sent.headers[name] = value;
      return this;
    },
    type(value: string) {
      sent.type = value;
      return this;
    },
    send(body: string) {
      sent.body = body;
      return this;
    },
  };
  return { res: res as unknown as Response, sent };
}

const brandedPage = '<!doctype html><title>Something went wrong | Ahlan Trips</title>';

describe('createServerErrorHandler', () => {
  const req = { method: 'GET', path: '/trips' } as Request;

  beforeEach(() => vi.spyOn(console, 'error').mockImplementation(() => undefined));
  afterEach(() => vi.restoreAllMocks());

  it('F91_returns_branded_page_without_details_and_no_store', () => {
    const { res, sent } = fakeResponse();
    const next = vi.fn();

    createServerErrorHandler(brandedPage)(
      new Error('secret detail at /internal/path'),
      req,
      res,
      next as unknown as NextFunction,
    );

    expect(sent).toEqual({
      status: 500,
      type: 'text/html',
      body: brandedPage,
      headers: { 'Cache-Control': 'no-store' },
    });
    expect(sent.body).not.toContain('secret detail');
    expect(next).not.toHaveBeenCalled();
  });

  it('F91_falls_back_to_plain_text_without_page', () => {
    const { res, sent } = fakeResponse();
    const next = vi.fn();

    createServerErrorHandler(null)(
      new Error('secret detail at /internal/path'),
      req,
      res,
      next as unknown as NextFunction,
    );

    expect(sent).toEqual({
      status: 500,
      type: 'text/plain',
      body: 'Internal Server Error',
      headers: { 'Cache-Control': 'no-store' },
    });
    expect(next).not.toHaveBeenCalled();
  });

  it('logs the path without the query string', () => {
    const { res } = fakeResponse();

    createServerErrorHandler(brandedPage)(
      new TypeError('boom'),
      { method: 'GET', path: '/trips', url: '/trips?email=x' } as Request,
      res,
      vi.fn(),
    );

    expect(console.error).toHaveBeenCalledWith('SSR request failed: GET /trips: TypeError: boom');
  });

  it('delegates to Express when the response has already started', () => {
    const { res, sent } = fakeResponse(true);
    const next = vi.fn();
    const error = new Error('late');

    createServerErrorHandler(brandedPage)(error, req, res, next as unknown as NextFunction);

    expect(next).toHaveBeenCalledWith(error);
    expect(sent).toEqual({ headers: {} });
  });
});
