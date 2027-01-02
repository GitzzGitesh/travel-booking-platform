import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { formatMoney } from '../../flights/flight-format';
import { Icon, type IconName } from '../../ui/icon';
import { AddOnsStore } from './add-ons-store';
import { count } from './add-ons-summary';
import { BagPicker } from './bag-picker';
import { MealPicker } from './meal-picker';
import { SeatPicker } from './seat-picker';

type Section = 'seats' | 'meals' | 'bags' | 'insurance';

/**
 * Seats, meals, bags and insurance (ADR 0061), each a section to fold with a check once it has an answer. All of them are
 * optional and nothing is chosen for the customer. A section the supplier does not offer is absent.
 */
@Component({
  selector: 'app-add-ons-step',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [BagPicker, Icon, MealPicker, NgTemplateOutlet, SeatPicker],
  templateUrl: './add-ons-step.html',
  styleUrl: './add-ons-step.css',
})
export class AddOnsStep {
  protected readonly store = inject(AddOnsStore);
  protected readonly formatMoney = formatMoney;
  protected readonly opened = signal<ReadonlySet<Section>>(new Set<Section>(['seats']));
  private readonly seatsSkipped = signal(false);

  protected readonly sections = computed(() => {
    const offered = this.store.offered();
    if (!offered) {
      return [];
    }
    const maps = offered.flights.filter((f) => f.seatMap).length;
    const places = maps * this.store.seated().length;
    const { seatCount, mealCount, bagCount, insurance } = this.store;
    const all: readonly {
      id: Section;
      title: string;
      icon: IconName;
      offered: boolean;
      done: boolean;
      state: string;
    }[] = [
      {
        id: 'seats',
        title: 'Seats',
        icon: 'seat',
        offered: maps > 0,
        done: seatCount() === places,
        state: seatCount()
          ? `${seatCount()} of ${places} chosen`
          : this.seatsSkipped()
            ? 'Skipped: the airline gives you a seat at check-in'
            : 'Choose where you sit',
      },
      {
        id: 'meals',
        title: 'Meals',
        icon: 'meal',
        offered: offered.flights.some((f) => f.meals.length),
        done: mealCount() > 0,
        state: mealCount() ? `${count(mealCount(), 'meal')} chosen` : 'Order before you fly',
      },
      {
        id: 'bags',
        title: 'Extra baggage',
        icon: 'suitcase',
        offered: offered.bags.some((b) => b.options.length),
        done: bagCount() > 0,
        state: bagCount() ? `${count(bagCount(), 'extra bag')} chosen` : 'Add weight to your fare',
      },
      {
        id: 'insurance',
        title: 'Travel insurance',
        icon: 'shield',
        offered: !!offered.insurance,
        done: insurance() !== null,
        state:
          insurance() === null
            ? 'For every traveller on this trip'
            : insurance()
              ? 'Added for every traveller'
              : 'No insurance',
      },
    ];
    return all.filter((section) => section.offered);
  });

  protected toggle(section: Section): void {
    this.opened.update((opened) => {
      const next = new Set(opened);
      if (!next.delete(section)) {
        next.add(section);
      }
      return next;
    });
  }

  /** "Skip seats": drops any seat chosen and moves on to the next section. */
  protected skipSeats(): void {
    this.store.clearSeats();
    this.seatsSkipped.set(true);
    const next = this.sections()[1]?.id;
    this.opened.set(new Set(next ? [next] : []));
    document.getElementById(`add-on-${next ?? 'seats'}`)?.focus();
  }
}
