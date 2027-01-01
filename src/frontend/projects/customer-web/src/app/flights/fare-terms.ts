import type {
  FareInclusion,
  FarePenaltyKind,
  FarePenaltyResponse,
  FareOptionResponse,
  FlightFareResponse,
  FlightOfferResponse,
} from '@travel-booking/api-client';
import { formatMoney, localDate, localTime } from './flight-format';

/** What a fare states about bags, comfort and changing plans: the same shape on a search's fare and on an order's. */
export type FareTerms = Pick<FlightFareResponse, 'refund' | 'change'> & {
  readonly family?: string | null;
  readonly seatSelection?: FareInclusion;
  readonly meal?: FareInclusion;
  readonly penalties?: readonly FarePenaltyResponse[];
  readonly baggage: {
    readonly cabinBags: number;
    readonly checkedBags: number;
    readonly checkedBagMaxWeightKg: number | null;
    readonly cabinBagMaxWeightKg?: number | null;
  } | null;
};

/** How a cost reads at a glance: free, a fee, a higher fee, or not possible. Always shown with words as well. */
export type PenaltyLevel = 'free' | 'fee' | 'high' | 'none';

export interface PenaltyPeriod {
  readonly level: PenaltyLevel;
  /** "Free", "TND 70.800" or "Not allowed": the server's amount for the whole booking, never computed here. */
  readonly charge: string;
  /** The period's last moment at the departure airport; null for the last one, which runs to departure. */
  readonly untilLocal: string | null;
  readonly untilHours: number | null;
}

/** The fare's families to choose between, lowest first; just the offer itself when it is sold one way only. */
export function fareOptions(offer: FlightOfferResponse): readonly FareOptionResponse[] {
  return offer.fareOptions?.length ? offer.fareOptions : [offer];
}

/** The fare the page recommends: the middle one of three or more. A suggestion only; nothing is chosen for anyone. */
export function recommendedOption(options: readonly FareOptionResponse[]): string | null {
  return options.length >= 3 ? options[Math.floor(options.length / 2)].offerId : null;
}

/** The fare's periods for one kind of penalty, in order. What applies only after departure is left out. */
export function penaltyPeriods(fare: FareTerms, kind: FarePenaltyKind): PenaltyPeriod[] {
  const stated = (fare.penalties ?? []).filter((penalty) => penalty.kind === kind);
  const departed = stated.findIndex((penalty) => penalty.untilHoursBeforeDeparture === 0);
  const shown = departed === -1 ? stated : stated.slice(0, departed + 1);
  let fees = 0;
  const periods: PenaltyPeriod[] = [];
  for (const penalty of shown) {
    if (penalty.allowance === 'NotStated') return []; // never half a story
    periods.push({
      level:
        penalty.allowance === 'Free'
          ? 'free'
          : penalty.allowance === 'NotAllowed'
            ? 'none'
            : fees++
              ? 'high'
              : 'fee',
      charge:
        penalty.allowance === 'Free'
          ? 'Free'
          : penalty.allowance === 'NotAllowed'
            ? 'Not allowed'
            : penalty.fee
              ? formatMoney(penalty.fee)
              : 'A fee applies',
      untilLocal: penalty.untilHoursBeforeDeparture ? penalty.untilLocal : null,
      untilHours: penalty.untilHoursBeforeDeparture || null,
    });
  }
  return periods;
}

export interface FareLine {
  readonly label: string;
  readonly text: string;
  /** More about it: when a fee applies. */
  readonly note?: string;
  readonly tone: 'good' | 'fee' | 'bad' | 'plain';
}

const inclusions: Record<FareInclusion, Pick<FareLine, 'text' | 'tone'>> = {
  Included: { text: 'Included', tone: 'good' },
  ForAFee: { text: 'For a fee', tone: 'fee' },
  NotIncluded: { text: 'Not included', tone: 'bad' },
  NotStated: { text: 'Ask the airline', tone: 'plain' },
};

export function inclusionText(inclusion: FareInclusion | undefined): string {
  return inclusions[inclusion ?? 'NotStated'].text;
}

/** "2 bags, 23 kg each", "1 bag, 7 kg"; null when the airline states no allowance. */
export function bagText(count: number | undefined, kg: number | null | undefined): string | null {
  if (count === undefined) return null;
  if (count === 0) return 'Not included';
  const weight = kg ? `, ${kg} kg${count > 1 ? ' each' : ''}` : '';
  return `${count} ${count === 1 ? 'bag' : 'bags'}${weight}`;
}

function bagLine(label: string, count: number | undefined, kg: number | null | undefined) {
  const text = bagText(count, kg);
  return {
    label,
    text: text ?? 'Ask the airline',
    tone: text === null ? 'plain' : count ? 'good' : 'bad',
  } as const;
}

function penaltyLine(label: string, fare: FareTerms, kind: FarePenaltyKind): FareLine {
  const periods = penaltyPeriods(fare, kind);
  const allowance = kind === 'Cancellation' ? fare.refund : fare.change;
  if (!periods.length) {
    const text = { Free: 'Free', AllowedWithFee: 'A fee applies', NotAllowed: 'Not allowed' };
    return {
      label,
      text: allowance === 'NotStated' ? 'Ask the airline' : text[allowance],
      tone: { Free: 'good', AllowedWithFee: 'fee', NotAllowed: 'bad', NotStated: 'plain' }[
        allowance
      ] as FareLine['tone'],
    };
  }
  const [first, second] = periods;
  const until = first.untilHours
    ? `until ${first.untilHours} h before departure${second ? `, then ${lower(second.charge)}` : ''}`
    : first.level === 'free'
      ? 'until departure'
      : undefined;
  return {
    label,
    text: first.charge,
    note: until,
    tone: first.level === 'free' ? 'good' : first.level === 'none' ? 'bad' : 'fee',
  };
}

const lower = (charge: string) =>
  charge === 'Free' || charge === 'Not allowed' ? charge.toLowerCase() : charge;

/** One fare as comparable lines, in the same order for every fare so columns line up. */
export function fareLines(fare: FareTerms): FareLine[] {
  const refundable = fare.refund === 'Free' || fare.refund === 'AllowedWithFee';
  return [
    bagLine('Cabin bag', fare.baggage?.cabinBags, fare.baggage?.cabinBagMaxWeightKg),
    bagLine('Checked bag', fare.baggage?.checkedBags, fare.baggage?.checkedBagMaxWeightKg),
    { label: 'Seat choice', ...inclusions[fare.seatSelection ?? 'NotStated'] },
    { label: 'Meal', ...inclusions[fare.meal ?? 'NotStated'] },
    penaltyLine('Cancellation fee', fare, 'Cancellation'),
    penaltyLine('Date change fee', fare, 'Change'),
    {
      label: 'Refundable',
      text: fare.refund === 'NotStated' ? 'Ask the airline' : refundable ? 'Yes' : 'No',
      tone: fare.refund === 'NotStated' ? 'plain' : refundable ? 'good' : 'bad',
    },
  ];
}

/** "Sun, 31 Jan, 07:05": an airport-local moment. */
export function localMoment(local: string): string {
  return `${localDate(local)}, ${localTime(local)}`;
}
