import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  output,
  signal,
  viewChild,
} from '@angular/core';
import type { FlightOfferResponse } from '@travel-booking/api-client';
import { closeOnBackdropClick, openSheet } from '../ui/dialog';
import { fareLines, fareOptions, recommendedOption } from './fare-terms';
import { formatMoney, localDate, localTime } from './flight-format';

/**
 * One flight's fares side by side (ADR 0056): what each includes, what changing plans costs, and its total from the
 * server. A radio group, so the arrow keys move between them; on phones the columns are cards to swipe through. It only
 * picks a fare: the page saves the choice and checks its price with the airline as for any offer.
 */
@Component({
  selector: 'app-fare-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './fare-dialog.html',
  styleUrl: './fare-dialog.css',
})
export class FareDialog {
  /** The chosen fare's offer id. */
  readonly choose = output<string>();

  private readonly injector = inject(Injector);
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');

  protected readonly offer = signal<FlightOfferResponse | null>(null);
  protected readonly picked = signal('');
  protected readonly options = computed(() => {
    const offer = this.offer();
    if (!offer) return [];
    const options = fareOptions(offer);
    const recommended = recommendedOption(options);
    return options.map((option) => ({
      id: option.offerId,
      name: option.fare.family ?? 'Fare',
      price: formatMoney(option.totalPrice),
      lines: fareLines(option.fare),
      recommended: option.offerId === recommended,
    }));
  });
  protected readonly current = computed(() => this.options().find((o) => o.id === this.picked()));
  protected readonly trip = computed(() => {
    const slices = this.offer()?.slices ?? [];
    if (!slices.length) return '';
    const from = slices[0].segments[0];
    const to = slices[0].segments.at(-1)!;
    const way = slices.length > 1 ? ', round trip' : '';
    return `${from.origin} to ${to.destination}${way} · ${localDate(from.departureLocal)}, ${localTime(from.departureLocal)}`;
  });
  protected readonly closeOnBackdropClick = closeOnBackdropClick;

  /** Opens on the fare whose price the customer was looking at, so nothing dearer is chosen for them. */
  open(offer: FlightOfferResponse, optionId: string): void {
    this.offer.set(offer);
    this.picked.set(optionId);
    afterNextRender(
      () => {
        const dialog = this.dialog().nativeElement;
        openSheet(dialog);
        this.heading()?.nativeElement.focus();
        this.showPicked('auto');
      },
      { injector: this.injector },
    );
  }

  close(): void {
    this.dialog().nativeElement.close();
  }

  protected pick(optionId: string): void {
    this.picked.set(optionId);
    const still = matchMedia('(prefers-reduced-motion: reduce)').matches;
    afterNextRender(() => this.showPicked(still ? 'auto' : 'smooth'), { injector: this.injector });
  }

  protected confirm(): void {
    this.close();
    this.choose.emit(this.picked());
  }

  /** On phones, brings the picked card to the middle of the row. */
  private showPicked(behavior: ScrollBehavior): void {
    const card = this.dialog().nativeElement.querySelector<HTMLElement>('.fare-card.picked');
    const row = card?.parentElement;
    if (!card || !row || row.scrollWidth <= row.clientWidth) return;
    row.scrollTo?.({
      left: card.offsetLeft - row.offsetLeft - (row.clientWidth - card.offsetWidth) / 2,
      behavior,
    });
  }
}
