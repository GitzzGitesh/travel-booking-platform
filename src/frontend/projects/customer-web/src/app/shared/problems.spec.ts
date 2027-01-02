import { HttpErrorResponse } from '@angular/common/http';
import { isProblem, problemBody, problemType } from './problems';

const refused = (status: number, error: unknown) => new HttpErrorResponse({ status, error });

describe('problems', () => {
  it('reads the type of a refused call', () => {
    const error = refused(422, { type: 'sold-out', title: 'Sold out' });

    expect(problemType(error)).toBe('sold-out');
    expect(problemBody<{ title: string }>(error)?.title).toBe('Sold out');
    expect(isProblem(error, 422, 'sold-out')).toBe(true);
    expect(isProblem(error, 409, 'sold-out')).toBe(false);
    expect(isProblem(error, 422, 'offer-expired')).toBe(false);
  });

  it.each([
    ['no answer', refused(0, new ProgressEvent('error'))],
    ['an empty body', refused(500, null)],
    ['a text body', refused(502, 'Bad gateway')],
    ['a file body', refused(409, new Blob(['{"type":"x"}']))],
    ['a type that is not text', refused(400, { type: 1 })],
    ['another error', new Error('x')],
  ])('has no type for %s', (_, error) => {
    expect(problemType(error)).toBeNull();
  });
});
