import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import type { SeatResponse } from '@travel-booking/api-client';
import { formatMoney } from '../../flights/flight-format';
import { AddOnsStore } from './add-ons-store';
import { WhoTabs } from './who-tabs';

/**
 * The aircraft from above, one flight and one traveller at a time. The seats are one radio group, so Tab enters it once
 * and the arrow keys move between the free seats; a taken seat cannot be reached.
 */
@Component({
  selector: 'app-seat-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [WhoTabs],
  templateUrl: './seat-picker.html',
  styleUrl: './seat-picker.css',
})
export class SeatPicker {
  protected readonly store = inject(AddOnsStore);
  protected readonly flight = signal(0);
  protected readonly traveller = signal(0);

  protected readonly who = computed(() =>
    this.store.seated().map((person, i) => {
      const seat = this.store.seat(this.flight(), i);
      return { name: person.name, chosen: seat ? `Seat ${seat.row}${seat.column}` : 'No seat yet' };
    }),
  );
  protected readonly chosen = computed(() => this.store.seat(this.flight(), this.traveller()));
  protected readonly map = computed(
    () => this.store.offered()?.flights[this.flight()]?.seatMap ?? null,
  );
  protected readonly rows = computed(() => {
    const map = this.map();
    const child = this.store.seated()[this.traveller()]?.type === 'Child';
    return (map?.rows ?? []).map((row) => ({
      number: row.number,
      exit: row.seats.some((seat) => seat.adultsOnly),
      cells: map!.columns.map((column) => {
        const seat = row.seats.find((s) => s.column === column);
        if (!seat) {
          return { column, seat: null };
        }
        const holder = this.store.seatedAt(this.flight(), row.number, column);
        const other = holder !== -1 && holder !== this.traveller();
        return {
          column,
          seat: {
            id: `${row.number}${column}`,
            extra: seat.kind === 'ExtraLegroom',
            taken: !seat.available,
            mine: holder === this.traveller(),
            holder: other ? initials(this.store.seated()[holder].name) : '',
            disabled: !seat.available || other || (seat.adultsOnly && child),
            label: label(seat, row.number, other ? this.store.seated()[holder].name : ''),
          },
        };
      }),
    }));
  });
  /** "TND 12.000 – TND 18.000": what a free seat of each kind costs on this flight. */
  protected readonly prices = computed(() => {
    const seats = (this.map()?.rows ?? []).flatMap((row) => row.seats);
    return { standard: range(seats, 'Standard'), extra: range(seats, 'ExtraLegroom') };
  });
  protected readonly chosenPrice = computed(() => {
    const at = this.chosen();
    const seat = this.map()
      ?.rows.find((row) => row.number === at?.row)
      ?.seats.find((s) => s.column === at?.column);
    return seat?.price ? cost(seat.price) : '';
  });

  protected choose(row: number, column: string): void {
    this.store.chooseSeat(this.flight(), this.traveller(), { row, column });
  }

  protected remove(): void {
    this.store.chooseSeat(this.flight(), this.traveller(), null);
  }
}

type Price = NonNullable<SeatResponse['price']>;

/** An amount of zero is what the fare already includes. */
export function cost(price: Price): string {
  return Number(price.amount) === 0 ? 'Included' : formatMoney(price);
}

function range(seats: readonly SeatResponse[], kind: SeatResponse['kind']): string {
  const prices = seats
    .filter((seat) => seat.kind === kind && seat.price)
    .map((seat) => seat.price!)
    .sort((a, b) => Number(a.amount) - Number(b.amount));
  if (!prices.length) {
    return '';
  }
  const [low, high] = [cost(prices[0]), cost(prices[prices.length - 1])];
  return low === high ? low : `${low} – ${high}`;
}

function label(seat: SeatResponse, row: number, holder: string): string {
  return [
    `Seat ${row}${seat.column}`,
    seat.kind === 'ExtraLegroom' ? 'extra legroom' : '',
    seat.adultsOnly ? 'exit row, adults only' : '',
    holder ? `chosen for ${holder}` : seat.price ? cost(seat.price) : 'taken',
  ]
    .filter(Boolean)
    .join(', ');
}

function initials(name: string): string {
  const words = name.split(' ').filter(Boolean);
  return [words[0], words.length > 1 ? words[words.length - 1] : '']
    .map((word) => word?.charAt(0).toUpperCase() ?? '')
    .join('');
}
