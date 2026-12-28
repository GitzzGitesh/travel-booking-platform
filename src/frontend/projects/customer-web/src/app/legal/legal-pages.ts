import type { CanMatchFn } from '@angular/router';

export type LegalSlug = 'terms' | 'privacy' | 'cookies' | 'notice';

export interface LegalPageInfo {
  readonly slug: LegalSlug;
  /** The footer link and the start of the browser title. */
  readonly title: string;
  readonly heading: string;
  /** What the draft notice says the page will publish. */
  readonly publishes: string;
  /** Topic headings counsel supplies the text for (Q25). Headings only, never legal wording. */
  readonly counselSupplies: readonly string[];
}

/**
 * The legal pages (CUS-23) are shells until counsel supplies the approved texts (open question Q25): each shows a draft
 * notice, the topics it will cover and the facts that are already true, and is kept out of search engines (noindex).
 */
export const legalPages: readonly LegalPageInfo[] = [
  {
    slug: 'terms',
    title: 'Terms of sale',
    heading: 'Terms of sale',
    publishes: 'terms of sale',
    counselSupplies: [
      'Who sells and what you buy',
      'Our agency fee',
      'Price validity and payment',
      'Your right of withdrawal',
      'Changes, cancellations and refunds',
      'Complaints and disputes',
    ],
  },
  {
    slug: 'privacy',
    title: 'Privacy',
    heading: 'Privacy notice',
    publishes: 'privacy notice',
    counselSupplies: [
      'Who is responsible for your data',
      'What we collect and why',
      'Who receives it, including outside Tunisia',
      'How long we keep it',
      'Your rights and how to use them',
    ],
  },
  {
    slug: 'cookies',
    title: 'Cookies',
    heading: 'Cookie policy',
    publishes: 'cookie policy',
    counselSupplies: [
      'What cookies and similar storage are',
      'The cookies this site sets',
      'Your choices',
    ],
  },
  {
    slug: 'notice',
    title: 'Legal notice',
    heading: 'Legal notice',
    publishes: 'legal notice',
    counselSupplies: [
      'Company name, legal form and registration',
      'Travel agency licence and guarantee',
      'Director of publication',
      'Website host',
    ],
  },
];

export function legalPageFor(slug: string | null | undefined): LegalPageInfo | undefined {
  return legalPages.find((page) => page.slug === slug);
}

/** Only the four known slugs match `legal/:page`; any other falls through to the 404 page. */
export const knownLegalPage: CanMatchFn = (_route, segments) =>
  segments.length === 2 && legalPageFor(segments[1].path) !== undefined;
