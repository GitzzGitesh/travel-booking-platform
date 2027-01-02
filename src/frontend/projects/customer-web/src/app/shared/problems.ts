import { HttpErrorResponse } from '@angular/common/http';

/** The JSON body of a refused API call (RFC 9457 Problem Details), or null: no answer, no body, or a file's. */
export function problemBody<T = Record<string, unknown>>(error: unknown): T | null {
  return error instanceof HttpErrorResponse &&
    error.status !== 0 && // no answer: the body is the browser's own event, which has a type too
    error.error !== null &&
    typeof error.error === 'object' &&
    !(error.error instanceof Blob)
    ? (error.error as T)
    : null;
}

/** The stable, machine-readable problem type to branch on (api-design rules), or null. */
export function problemType(error: unknown): string | null {
  const type = problemBody(error)?.['type'];
  return typeof type === 'string' ? type : null;
}

/** Exactly this problem: a different refusal with the same status is never taken for it. */
export function isProblem(error: unknown, status: number, type: string): boolean {
  return (
    error instanceof HttpErrorResponse && error.status === status && problemType(error) === type
  );
}
