/**
 * What the home page's "Offers for you" shows: what Ahlan Trips really offers, from its own site (ahlan-trips.com), with no
 * discount, price or deadline. Real promotions (amount, terms, dates) are a business decision not yet made
 * (docs/requirements/open-questions.md); they replace or join these entries when they exist. Photos: public/images/offers,
 * credits in CREDITS.md.
 */
export type OfferKind = 'flights' | 'hotels' | 'services';

export interface Offer {
  readonly kind: OfferKind;
  /** The small label above the title. */
  readonly label: string;
  readonly title: string;
  readonly text: string;
  readonly image: string;
  /** On the hotels page, a hotel offer shows a hotel room instead (public/images/hotels): never on a specific hotel. */
  readonly roomImage?: string;
  readonly action: string;
  /** An app route, or a page on the Ahlan Trips site (opens there). */
  readonly link:
    | { readonly route: string; readonly query?: Readonly<Record<string, string>> }
    | { readonly href: string };
}

export const offers: readonly Offer[] = [
  {
    kind: 'flights',
    label: 'Flights',
    title: 'From Tunis to Europe and the Gulf',
    text: 'Paris, Rome, Istanbul, Dubai and more, every fare checked with the airline before you pay.',
    image: '/images/offers/aircraft-wing.webp',
    action: 'Search flights',
    link: { route: '/', query: { from: 'TUN' } },
  },
  {
    kind: 'hotels',
    label: 'Hotels',
    title: 'Stays across Tunisia',
    text: 'Tunis, Hammamet, Djerba and Sidi Bou Saïd: compare hotels and book in a few steps.',
    image: '/images/offers/tunis-medina.webp',
    roomImage: '/images/hotels/room-2.webp',
    action: 'Find a hotel',
    link: { route: '/hotels' },
  },
  {
    kind: 'hotels',
    label: 'Hotels',
    title: 'Beach stays by the sea',
    text: 'Sea-view hotels for a long weekend or the whole summer.',
    image: '/images/offers/beach-hotel.webp',
    action: 'Find a hotel',
    link: { route: '/hotels' },
  },
  {
    kind: 'services',
    label: 'Visa assistance',
    title: 'Help with your visa before you fly',
    text: 'Our Tunis team helps you prepare the documents your trip needs.',
    image: '/images/offers/visa-flatlay.webp',
    action: 'About visa assistance',
    link: { href: 'https://ahlan-trips.com/visa-assistance' },
  },
];
