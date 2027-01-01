import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import {
  Api,
  downloadTripDocument,
  resendTripDocument,
  type ProblemDetails,
} from '@travel-booking/api-client';

/** The server's problem type, when it answered with one (a PDF request's error body is a Blob: its status decides). */
function problemType(error: HttpErrorResponse): string | null {
  return error.error instanceof Blob
    ? null
    : ((error.error as ProblemDetails | null)?.type ?? null);
}

/**
 * The customer's travel documents (CUS-16, ADR 0053): download the PDF the server renders, or have it emailed again. The
 * server decides what the document holds and how often it is sent; the file goes straight to the browser's downloads and
 * is never kept by the page. Used on pages that are rendered in the browser only, from a button press.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  selector: 'app-trip-document',
  styles: `
    :host {
      display: grid;
      gap: var(--space-3);
    }

    .actions {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-3);
    }
  `,
  template: `
    <div class="actions">
      <button
        type="button"
        class="btn btn-outline"
        [attr.aria-disabled]="busy()"
        (click)="download()"
      >
        <svg class="icon" viewBox="0 0 24 24" aria-hidden="true">
          <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4M7 10l5 5 5-5M12 15V3" />
        </svg>
        {{ busy() === 'download' ? 'Preparing your PDF…' : 'Download PDF' }}
      </button>
      @if (canResend()) {
        <button
          type="button"
          class="btn btn-outline"
          [attr.aria-disabled]="busy()"
          (click)="resend()"
        >
          <svg class="icon" viewBox="0 0 24 24" aria-hidden="true">
            <rect x="2" y="4" width="20" height="16" rx="2" />
            <path d="m22 7-10 6L2 7" />
          </svg>
          {{ busy() === 'resend' ? 'Sending…' : 'Email it to me again' }}
        </button>
      }
    </div>
    @if (message(); as message) {
      <p
        class="alert"
        [class.alert-error]="message.error"
        [class.alert-info]="!message.error"
        [attr.role]="message.error ? 'alert' : 'status'"
      >
        {{ message.text }}
      </p>
    }
  `,
})
export class TripDocument {
  private readonly api = inject(Api);

  readonly orderId = input.required<string>();
  /** Whether the documents can also be emailed again from here. */
  readonly canResend = input(false);

  protected readonly busy = signal<'download' | 'resend' | null>(null);
  protected readonly message = signal<{ error: boolean; text: string } | null>(null);

  // Kept after a lost answer (no response, or a server error), so the retry repeats the same request: one email.
  private resendKey: string | null = null;

  protected async download(): Promise<void> {
    await this.act('download', async () => {
      const response = await this.api.invoke$Response(downloadTripDocument, {
        orderId: this.orderId(),
      });
      const name = /filename="?([^";]+)/.exec(
        response.headers.get('Content-Disposition') ?? '',
      )?.[1];
      const url = URL.createObjectURL(response.body as Blob);
      const link = document.createElement('a');
      link.href = url;
      link.download = name ?? 'travel-documents.pdf';
      link.click();
      // After the browser has started the download: nothing of the document is kept in the page.
      setTimeout(() => URL.revokeObjectURL(url));
    });
  }

  protected async resend(): Promise<void> {
    await this.act('resend', async () => {
      this.resendKey ??= crypto.randomUUID();
      try {
        await this.api.invoke(resendTripDocument, {
          orderId: this.orderId(),
          'Idempotency-Key': this.resendKey,
        });
      } catch (error) {
        if (error instanceof HttpErrorResponse && error.status >= 400 && error.status < 500) {
          this.resendKey = null;
        }
        throw error;
      }
      this.resendKey = null;
      this.message.set({
        error: false,
        text: 'We are emailing your travel documents to the address on this booking.',
      });
    });
  }

  private async act(what: 'download' | 'resend', work: () => Promise<void>): Promise<void> {
    if (this.busy()) {
      return;
    }
    this.busy.set(what);
    this.message.set(null);
    try {
      await work();
    } catch (error) {
      this.message.set({ error: true, text: this.failure(error) });
    } finally {
      this.busy.set(null);
    }
  }

  private failure(error: unknown): string {
    const failed = error instanceof HttpErrorResponse ? error : null;
    if (failed?.status === 401) {
      return 'You have been signed out. Sign in again to get your travel documents.';
    }
    if (failed && problemType(failed) === 'resend-limit-reached') {
      return 'We have already sent your documents again several times today. Download them here, or try again tomorrow.';
    }
    if (failed?.status === 429) {
      return 'That was a lot of requests. Please wait a few minutes and try again.';
    }
    if (failed?.status === 409) {
      return 'We cannot prepare your documents right now. Your booking is not affected.';
    }
    return 'Something went wrong. Your booking is not affected. Please try again shortly.';
  }
}
