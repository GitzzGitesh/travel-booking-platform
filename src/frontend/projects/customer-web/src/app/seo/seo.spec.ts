import { Component } from '@angular/core';
import { Meta } from '@angular/platform-browser';
import { TestBed } from '@angular/core/testing';
import { TitleStrategy, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { PUBLIC_ORIGIN, publicOrigin } from './public-origin';
import { SeoTitleStrategy } from './seo-title-strategy';
import { robotsTxt, sitePages, sitemapXml } from './site-pages';

@Component({ template: '' })
class Page {}

describe('search engine tags (CUS-25)', () => {
  const canonical = () =>
    document.head.querySelector('link[rel="canonical"]')?.getAttribute('href') ?? null;

  function configure(origin: string | null) {
    TestBed.configureTestingModule({
      providers: [
        { provide: PUBLIC_ORIGIN, useValue: origin },
        { provide: TitleStrategy, useExisting: SeoTitleStrategy },
        provideRouter([
          {
            path: 'flights/:route',
            title: 'A route',
            data: {
              description: (r: { paramMap: Map<string, string> }) =>
                `To ${r.paramMap.get('route')}`,
            },
            component: Page,
          },
          {
            path: 'help',
            title: 'Help',
            data: { description: 'How to reach us' },
            component: Page,
          },
          { path: 'trips', title: 'My trips', component: Page },
        ]),
      ],
    });
  }

  afterEach(() => document.head.querySelector('link[rel="canonical"]')?.remove());

  it('sets the tags and one canonical per public page, replaced on navigation, and none on a private one', async () => {
    configure('https://www.example.com');
    const meta = TestBed.inject(Meta);
    const harness = await RouterTestingHarness.create('/flights/paris?utm_source=x');
    expect(document.title).toBe('A route');
    expect(canonical()).toBe('https://www.example.com/flights/paris'); // never the query
    expect(meta.getTag('name="description"')?.content).toBe('To paris');
    expect(meta.getTag('property="og:title"')?.content).toBe('A route');
    expect(meta.getTag('property="og:url"')?.content).toBe('https://www.example.com/flights/paris');

    await harness.navigateByUrl('/help');
    expect(canonical()).toBe('https://www.example.com/help');
    expect(document.head.querySelectorAll('link[rel="canonical"]')).toHaveLength(1);

    await harness.navigateByUrl('/trips');
    expect(document.title).toBe('My trips');
    expect(canonical()).toBeNull();
    expect(meta.getTag('name="description"')).toBeNull();
    expect(meta.getTag('property="og:title"')).toBeNull();
  });

  it('F-145: has no canonical without a public origin', async () => {
    configure(null);
    await RouterTestingHarness.create('/help');
    expect(canonical()).toBeNull();
    expect(TestBed.inject(Meta).getTag('property="og:url"')).toBeNull();
    expect(TestBed.inject(Meta).getTag('name="description"')?.content).toBe('How to reach us');
  });

  it('takes an https origin only', () => {
    expect(publicOrigin('https://www.example.com')).toBe('https://www.example.com');
    expect(publicOrigin('https://www.example.com/')).toBe('https://www.example.com');
    for (const value of [
      undefined,
      '',
      'www.example.com',
      'http://www.example.com',
      'https://www.example.com/shop',
    ]) {
      expect(publicOrigin(value)).toBeNull();
    }
  });

  it('F-145: without an origin nothing is crawled and there is no sitemap', () => {
    expect(robotsTxt(null)).toBe('User-agent: *\nDisallow: /\n');
    expect(sitemapXml(null)).toBeNull();
  });

  it('with an origin, lists every public page and keeps bookings out', () => {
    const robots = robotsTxt('https://www.example.com');
    expect(robots).toContain('Disallow: /booking/\nDisallow: /trips\n');
    expect(robots).toContain('Sitemap: https://www.example.com/sitemap.xml');
    expect(robots).not.toMatch(/Disallow: \/\n/);

    const xml = sitemapXml('https://www.example.com')!;
    expect(xml.match(/<loc>/g)).toHaveLength(sitePages.length);
    expect(xml).toContain('<loc>https://www.example.com/flights/tunis-to-paris</loc>');
    expect(xml).not.toMatch(/legal|booking|trips|account|sign-in/);
    expect(sitemapXml('https://www.example.com', ['/a&b<'])).toContain('/a&amp;b&lt;');
  });
});
