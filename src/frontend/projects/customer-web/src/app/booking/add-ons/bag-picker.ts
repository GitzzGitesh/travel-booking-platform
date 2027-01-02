import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { Icon } from '../../ui/icon';
import { AddOnsStore } from './add-ons-store';
import { cost } from './seat-picker';
import { WhoTabs } from './who-tabs';

/** One extra weight per traveller and journey, on top of what the fare includes. */
@Component({
  selector: 'app-bag-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, WhoTabs],
  template: `
    <app-who-tabs
      [flights]="store.journeyNames()"
      [travellers]="who()"
      [(flight)]="journey"
      [(traveller)]="traveller"
    />
    <div
      class="bags"
      role="radiogroup"
      [attr.aria-label]="'Extra baggage for ' + who()[traveller()].name"
    >
      @for (option of options(); track option.code) {
        <label [class.chosen]="chosen() === option.code">
          <input
            type="radio"
            name="bag"
            [value]="option.code ?? ''"
            [checked]="chosen() === option.code"
            (change)="store.chooseBag(journey(), traveller(), option.code)"
          />
          <app-icon [name]="option.code ? 'suitcase' : 'cancel'" />
          <strong>{{ option.label }}</strong>
          <span class="tabular">{{ option.price }}</span>
        </label>
      }
    </div>
  `,
  styles: `
    :host {
      display: grid;
      gap: var(--space-4);
      min-width: 0;
    }
    .bags {
      position: relative;
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(8rem, 1fr));
      gap: var(--space-3);
    }
    label {
      position: relative;
      display: grid;
      justify-items: center;
      gap: var(--space-1);
      padding: var(--space-4) var(--space-3);
      border: 1.5px solid var(--color-line);
      border-radius: var(--radius-field);
      background: var(--color-surface);
      font-size: var(--text-sm);
      text-align: center;
      cursor: pointer;
    }
    /* The radio itself, clear, over its whole card. It never stops under the steps or the button at the foot. */
    input {
      position: absolute;
      inset: 0;
      width: 100%;
      height: 100%;
      margin: 0;
      opacity: 0;
      cursor: inherit;
      scroll-margin-block: 11rem 6rem;
    }
    label:hover {
      border-color: var(--color-brand-line);
    }
    label.chosen {
      border-color: var(--color-brand);
      background: var(--color-field-focus);
      box-shadow: 0 0 0 1px var(--color-brand);
    }
    label:has(input:focus-visible) {
      outline: 2px solid var(--color-focus);
      outline-offset: 2px;
    }
    app-icon {
      color: var(--color-accent-text);
    }
    strong {
      font-size: var(--text-headline);
    }
    span {
      color: var(--color-label);
    }
  `,
})
export class BagPicker {
  protected readonly store = inject(AddOnsStore);
  protected readonly journey = signal(0);
  protected readonly traveller = signal(0);
  protected readonly chosen = computed(() => this.store.bag(this.journey(), this.traveller()));
  protected readonly options = computed(() => [
    { code: null, label: 'No extra', price: 'As in your fare' },
    ...this.bags().map((bag) => ({
      code: bag.code,
      label: `+${bag.weightKg} kg`,
      price: cost(bag.price),
    })),
  ]);
  protected readonly who = computed(() =>
    this.store.seated().map((person, i) => {
      const bag = this.bags().find((b) => b.code === this.store.bag(this.journey(), i));
      return { name: person.name, chosen: bag ? `+${bag.weightKg} kg` : 'No extra bag' };
    }),
  );
  private readonly bags = computed(() => this.store.offered()?.bags[this.journey()]?.options ?? []);
}
