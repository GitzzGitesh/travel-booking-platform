import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import type { MealDiet } from '@travel-booking/api-client';
import { Icon } from '../../ui/icon';
import { AddOnsStore } from './add-ons-store';
import { cost } from './seat-picker';
import { WhoTabs } from './who-tabs';

/** Our example photographs, by meal code (public/images/meals). Another meal shows an icon instead. */
const photos: readonly string[] = ['VGML', 'VLML', 'FPML', 'CHKN', 'SFML', 'SWCH'];

/** The meals of one flight as cards, with how many one traveller wants of each. */
@Component({
  selector: 'app-meal-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, WhoTabs],
  template: `
    <app-who-tabs
      [flights]="store.flightNames()"
      [travellers]="who()"
      [(flight)]="flight"
      [(traveller)]="traveller"
    />
    @if (all().length) {
      <div class="filter">
        <div class="segmented" role="group" aria-label="Show meals">
          @for (option of diets; track option.label) {
            <button
              type="button"
              [attr.aria-pressed]="diet() === option.value"
              (click)="diet.set(option.value)"
            >
              {{ option.label }}
            </button>
          }
        </div>
        <p class="note">
          Up to {{ most() }} {{ most() === 1 ? 'meal' : 'meals' }} each on this flight. Photos are
          examples.
        </p>
      </div>
      <ul class="meals">
        @for (meal of shown(); track meal.code) {
          <li [class.chosen]="meal.quantity">
            @if (meal.photo) {
              <img [src]="meal.photo" alt="" width="480" height="320" loading="lazy" />
            } @else {
              <span class="no-photo"><app-icon name="meal" /></span>
            }
            <div class="text">
              <h4>{{ meal.name }}</h4>
              <p class="diet" [class.veg]="meal.veg">{{ meal.veg ? 'Veg' : 'Non-veg' }}</p>
              @if (meal.description) {
                <p class="note">{{ meal.description }}</p>
              }
            </div>
            <div class="foot">
              <strong class="tabular">{{ meal.price }}</strong>
              <div class="stepper" role="group" [attr.aria-label]="meal.name + ', quantity'">
                <button
                  type="button"
                  [attr.aria-label]="'One fewer ' + meal.name"
                  [attr.aria-disabled]="!meal.quantity"
                  (click)="add(meal.code, -1)"
                >
                  −
                </button>
                <span aria-live="polite">{{ meal.quantity }}</span>
                <button
                  type="button"
                  [attr.aria-label]="'One more ' + meal.name"
                  [attr.aria-disabled]="full()"
                  (click)="add(meal.code, 1)"
                >
                  +
                </button>
              </div>
            </div>
          </li>
        }
      </ul>
    } @else {
      <p class="note">The airline sells no meals in advance on this flight.</p>
    }
  `,
  styleUrl: './meal-picker.css',
})
export class MealPicker {
  protected readonly store = inject(AddOnsStore);
  protected readonly flight = signal(0);
  protected readonly traveller = signal(0);
  protected readonly diet = signal<MealDiet | null>(null);
  protected readonly diets: readonly { value: MealDiet | null; label: string }[] = [
    { value: null, label: 'All' },
    { value: 'Vegetarian', label: 'Veg' },
    { value: 'NonVegetarian', label: 'Non-veg' },
  ];

  private readonly offered = computed(() => this.store.offered()?.flights[this.flight()]);
  protected readonly all = computed(() => this.offered()?.meals ?? []);
  protected readonly most = computed(() => this.offered()?.mealsPerTraveller ?? 0);
  protected readonly full = computed(
    () => this.store.mealsChosen(this.flight(), this.traveller()) >= this.most(),
  );
  protected readonly who = computed(() =>
    this.store.seated().map((person, i) => {
      const count = this.store.mealsChosen(this.flight(), i);
      return {
        name: person.name,
        chosen: count ? `${count} ${count === 1 ? 'meal' : 'meals'}` : 'No meal yet',
      };
    }),
  );
  protected readonly shown = computed(() => {
    const chosen = this.store.meals(this.flight(), this.traveller());
    return this.all()
      .filter((meal) => !this.diet() || meal.diet === this.diet())
      .map((meal) => ({
        code: meal.code,
        name: meal.name,
        description: meal.description,
        veg: meal.diet === 'Vegetarian',
        price: cost(meal.price),
        photo: photos.includes(meal.code) ? `/images/meals/${meal.code.toLowerCase()}.webp` : null,
        quantity: chosen[meal.code] ?? 0,
      }));
  });

  protected add(code: string, by: 1 | -1): void {
    this.store.addMeal(this.flight(), this.traveller(), code, by);
  }
}
