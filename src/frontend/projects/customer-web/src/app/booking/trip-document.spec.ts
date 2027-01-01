import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { TripDocument } from './trip-document';

const orderId = '3f0c6b9e-1d2a-4c55-9f86-000000000002';
const pdfUrl = `/api/v1/orders/${orderId}/trip-document`;
const resendUrl = `/api/v1/orders/${orderId}/trip-document-resends`;

describe('TripDocument', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<TripDocument>;
  let page: HTMLElement;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(TripDocument);
    fixture.componentRef.setInput('orderId', orderId);
    fixture.componentRef.setInput('canResend', true);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => {
    vi.restoreAllMocks();
    http.verify();
  });

  const press = (name: string) => {
    [...page.querySelectorAll('button')].find((b) => b.textContent?.trim() === name)!.click();
    fixture.detectChanges();
  };
  const settle = async () => {
    await new Promise((resolve) => setTimeout(resolve)); // the request and its handling are promises
    fixture.detectChanges();
  };

  it('saves the PDF under the server’s file name and releases it', async () => {
    const create = vi.fn().mockReturnValue('blob:pdf');
    const revoke = vi.fn();
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: create, revokeObjectURL: revoke }));
    let saved = '';
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
      this: HTMLAnchorElement,
    ) {
      saved = `${this.download} ${this.href}`;
    });

    press('Download PDF');
    press('Preparing your PDF…'); // a second press while it is prepared asks for nothing more
    http.expectOne(pdfUrl).flush(new Blob(['%PDF-'], { type: 'application/pdf' }), {
      headers: { 'Content-Disposition': 'attachment; filename=ahlan-trips-3f0c6b9e.pdf' },
    });
    await settle();

    expect(saved).toBe('ahlan-trips-3f0c6b9e.pdf blob:pdf');
    await vi.waitFor(() => expect(revoke).toHaveBeenCalledWith('blob:pdf'));
    expect(page.querySelector('[role=alert]')).toBeNull();
  });

  it.each([
    [409, 'We cannot prepare your documents right now.'],
    [429, 'Please wait a few minutes'],
    [401, 'Sign in again'],
    [500, 'Please try again shortly.'],
  ])('says what happened when the download answers %i', async (status, text) => {
    press('Download PDF');
    http.expectOne(pdfUrl).flush(new Blob(['{}']), { status, statusText: 'x' });
    await settle();
    expect(page.querySelector('[role=alert]')?.textContent).toContain(text);
  });

  it('F-139: repeats the same request after a lost answer, and a new one after that', async () => {
    press('Email it to me again');
    const lost = http.expectOne(resendUrl);
    const key = lost.request.headers.get('Idempotency-Key');
    lost.error(new ProgressEvent('error'));
    await settle();
    expect(page.querySelector('[role=alert]')?.textContent).toContain('try again');

    press('Email it to me again');
    const retry = http.expectOne(resendUrl);
    expect(retry.request.headers.get('Idempotency-Key')).toBe(key);
    retry.flush({ requestId: 'r1', requestedAt: '2026-10-04T09:00:00+00:00' });
    await settle();
    expect(page.querySelector('[role=status]')?.textContent).toContain('We are emailing');

    press('Email it to me again');
    const next = http.expectOne(resendUrl);
    expect(next.request.headers.get('Idempotency-Key')).not.toBe(key);
    next.flush({ type: 'resend-limit-reached' }, { status: 429, statusText: 'x' });
    await settle();
    expect(page.querySelector('[role=alert]')?.textContent).toContain('try again tomorrow');
  });

  it('offers only the download where sending again is not offered', () => {
    fixture.componentRef.setInput('canResend', false);
    fixture.detectChanges();
    expect(page.textContent).not.toContain('Email it to me again');
  });
});
