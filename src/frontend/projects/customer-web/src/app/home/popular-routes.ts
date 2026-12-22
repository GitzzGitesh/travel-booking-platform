/**
 * Routes the home page suggests, from Tunisia (Ahlan Trips' head office is in Tunis): a starting point for a search, never
 * a price or a claim about demand. Every airport is in the Flights module's reference data (`airports.json`), so a
 * suggested search always resolves its airport names.
 */
export interface Airport {
  readonly code: string;
  readonly city: string;
}

/**
 * A destination shown with a photograph (public/images/destinations, credits in CREDITS.md). The photograph sits inside
 * the destination's link, which the city names, so it is decorative there.
 */
export interface PhotoDestination {
  readonly to: Airport;
  readonly image: string;
}

export interface PopularDestination {
  readonly to: Airport;
  /** Tunisian airports to fly from, the main one first; each one a ready-made search. */
  readonly from: readonly [Airport, ...Airport[]];
}

const airport = {
  ALG: { code: 'ALG', city: 'Algiers' },
  BKK: { code: 'BKK', city: 'Bangkok' },
  CAI: { code: 'CAI', city: 'Cairo' },
  CDG: { code: 'CDG', city: 'Paris' },
  CMN: { code: 'CMN', city: 'Casablanca' },
  DJE: { code: 'DJE', city: 'Djerba' },
  DOH: { code: 'DOH', city: 'Doha' },
  DXB: { code: 'DXB', city: 'Dubai' },
  FCO: { code: 'FCO', city: 'Rome' },
  FRA: { code: 'FRA', city: 'Frankfurt' },
  IST: { code: 'IST', city: 'Istanbul' },
  JED: { code: 'JED', city: 'Jeddah' },
  JFK: { code: 'JFK', city: 'New York' },
  LHR: { code: 'LHR', city: 'London' },
  MIR: { code: 'MIR', city: 'Monastir' },
  MRS: { code: 'MRS', city: 'Marseille' },
  SIN: { code: 'SIN', city: 'Singapore' },
  TUN: { code: 'TUN', city: 'Tunis' },
} as const satisfies Record<string, Airport>;

export const popularDestinations: readonly PopularDestination[] = [
  { to: airport.CDG, from: [airport.TUN, airport.DJE, airport.MIR] },
  { to: airport.IST, from: [airport.TUN] },
  { to: airport.DXB, from: [airport.TUN] },
  { to: airport.FCO, from: [airport.TUN] },
  { to: airport.JED, from: [airport.TUN] },
  { to: airport.MRS, from: [airport.TUN, airport.DJE, airport.MIR] },
  { to: airport.FRA, from: [airport.TUN, airport.DJE, airport.MIR] },
  { to: airport.CMN, from: [airport.TUN] },
  { to: airport.CAI, from: [airport.TUN] },
  { to: airport.LHR, from: [airport.TUN] },
  { to: airport.DOH, from: [airport.TUN] },
  { to: airport.ALG, from: [airport.TUN] },
];

export interface SuggestedRoute {
  readonly from: Airport;
  readonly to: Airport;
}

/** The few routes offered beside the search form, one tap from a filled-in route. */
export const suggestedRoutes: readonly SuggestedRoute[] = [
  { from: airport.TUN, to: airport.CDG },
  { from: airport.TUN, to: airport.IST },
  { from: airport.TUN, to: airport.DXB },
  { from: airport.DJE, to: airport.CDG },
];

/** The destinations shown with a photograph: places the routes above fly to, and a few further away. */
export const photoDestinations: readonly PhotoDestination[] = [
  { to: airport.CDG, image: '/images/destinations/paris.webp' },
  { to: airport.IST, image: '/images/destinations/istanbul.webp' },
  { to: airport.DXB, image: '/images/destinations/dubai.webp' },
  { to: airport.CMN, image: '/images/destinations/casablanca.webp' },
  { to: airport.LHR, image: '/images/destinations/london.webp' },
  { to: airport.JFK, image: '/images/destinations/new-york.webp' },
  { to: airport.SIN, image: '/images/destinations/singapore.webp' },
  { to: airport.BKK, image: '/images/destinations/bangkok.webp' },
];
