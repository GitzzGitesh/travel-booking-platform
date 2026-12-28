import { TestBed } from '@angular/core/testing';
import { Meta } from '@angular/platform-browser';
import { provideRouter, Router, type Route, type UrlSegment } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../app.routes';
import { LegalPage } from './legal-page';
import { knownLegalPage, legalPages } from './legal-pages';

const segments = (...paths: string[]): UrlSegment[] =>
  paths.map((path) => ({ path, parameters: {} }) as UrlSegment);

describe('LegalPage', () => {
  it('Unknown_slug_does_not_match', () => {
    const route: Route = { path: 'legal/:page' };

    expect(
      TestBed.runInInjectionContext(() =>
        knownLegalPage(route, segments('legal', 'unknown'), undefined as never),
      ),
    ).toBe(false);
    for (const page of legalPages) {
      expect(
        TestBed.runInInjectionContext(() =>
          knownLegalPage(route, segments('legal', page.slug), undefined as never),
        ),
      ).toBe(true);
    }
    expect(legalPages.map((page) => page.slug)).toEqual(['terms', 'privacy', 'cookies', 'notice']);
  });

  it('Shows_draft_notice_and_sets_noindex', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter(routes)] });
    const harness = await RouterTestingHarness.create();
    const meta = TestBed.inject(Meta);

    for (const page of legalPages) {
      await harness.navigateByUrl(`/legal/${page.slug}`, LegalPage);
      const element = harness.routeNativeElement!;

      expect(element.querySelector('h1')?.textContent).toBe(page.heading);
      expect(element.querySelector('.alert.alert-warning')?.textContent).toContain(
        'Draft awaiting counsel.',
      );
      expect(element.querySelectorAll('.topics li').length).toBe(page.counselSupplies.length);
      expect(meta.getTag('name="robots"')?.content).toBe('noindex');
      expect(document.title).toBe(`${page.title} | Ahlan Trips`);
    }

    await harness.navigateByUrl('/legal/unknown');
    expect(harness.routeNativeElement?.querySelector('h1')?.textContent).toBe(
      "We can't find that page",
    );
    expect(meta.getTag('name="robots"')).toBeNull();
    expect(TestBed.inject(Router).url).toBe('/legal/unknown');
  });
});
