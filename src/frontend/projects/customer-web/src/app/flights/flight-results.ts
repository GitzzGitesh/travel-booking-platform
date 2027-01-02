import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  input,
  linkedSignal,
  output,
  signal,
  viewChild,
} from '@angular/core';
import type {
  FlightOfferResponse,
  FlightSearchRequest,
  FlightSliceResponse,
} from '@travel-booking/api-client';
import { closeOnBackdropClick, openSheet } from '../ui/dialog';
import { recordPositions } from '../ui/flip';
import { FareFacts } from './fare-facts';
import { RouteLine } from './route-line';
import { FareDialog } from './fare-dialog';
import { fareOptions } from './fare-terms';
import { PriceAlertButton } from '../account/price-alert-button';
import { WishHeart } from '../account/wish-heart';
import { flightWish } from '../account/wishlist';
import { FlightFilters } from './flight-filters';
import {
  type FareFeature,
  type FilterGroup,
  type OfferFilters,
  type SortOrder,
  applyFilters,
  activeFilterCount,
  carriersOf,
  facetsOf,
  filterChips,
  noFilters,
  shownFare,
  smartFilters,
  sortOffers,
  sortOrders,
  stopsIn,
  withoutFilter,
} from './flight-filtering';
import { airlineName, formatDuration, formatMoney, localDate, localTime } from './flight-format';
import { daysBetween } from '../ui/calendar';
import { chargesServiceFee } from '../booking/price-breakdown';

/**
 * Flight offers with client-side sorting and filtering of the returned results. Presentational for selection:
 * the page saves a selection through the API and tells this list which offer is saving or selected, by id.
 */
@Component({
  selector: 'app-flight-results',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FlightFilters, FareDialog, FareFacts, PriceAlertButton, RouteLine, WishHeart],
  templateUrl: './flight-results.html',
  styleUrls: ['./flight-results.css', './smart-filters.css'],
})
export class FlightResults {
  readonly offers = input.required<readonly FlightOfferResponse[]>();
  readonly roundTrip = input(false);
  /** The search these came from, to keep a flight or watch the route; without it neither is offered. */
  readonly query = input<FlightSearchRequest | null>(null);
  /** Airline names by code, from the search (our airline list); a carrier it does not know shows its code. */
  readonly airlines = input<ReadonlyMap<string, string>>(new Map());
  readonly selectedOfferId = input<string | null>(null);
  readonly savingOfferId = input<string | null>(null);

  /** The chosen offer: one fare of one flight. */
  readonly select = output<string>();

  private readonly fareDialog = viewChild.required(FareDialog);

  private readonly filtersSheet = viewChild.required<ElementRef<HTMLDialogElement>>('filtersSheet');

  private readonly offerList = viewChild.required<ElementRef<HTMLElement>>('offerList');
  private readonly injector = inject(Injector);

  protected readonly sortOrders = sortOrders;
  /** New results arrive one after another; sorting or filtering them never replays it. */
  protected readonly arriving = linkedSignal<readonly FlightOfferResponse[], boolean>({
    source: this.offers,
    computation: () => true,
  });
  /** Where the sort control's thumb rests. */
  protected readonly sortIndex = computed(() =>
    sortOrders.findIndex((order) => order.value === this.sort()),
  );
  protected readonly sort = signal<SortOrder>('price');
  protected readonly sortNote = computed(() => sortOrders[this.sortIndex()].note);
  /** The quick filters some flight here can match. */
  protected readonly smartFilters = computed(() => {
    const found = this.facets().fare.map((facet) => facet.value);
    return smartFilters.filter((filter) => found.includes(filter.value));
  });
  /** Filters belong to one set of results: a new search starts unfiltered. */
  protected readonly filters = linkedSignal<readonly FlightOfferResponse[], OfferFilters>({
    source: this.offers,
    computation: () => noFilters,
  });

  protected readonly facets = computed(() => facetsOf(this.offers(), this.airlines()));
  protected readonly visible = computed(() =>
    sortOffers(applyFilters(this.offers(), this.filters()), this.sort()),
  );
  protected readonly activeCount = computed(() => activeFilterCount(this.filters()));
  protected readonly chips = computed(() =>
    filterChips(this.filters(), this.facets(), this.airlines()),
  );

  protected readonly flightWish = flightWish;
  protected readonly formatMoney = formatMoney;
  protected readonly chargesServiceFee = chargesServiceFee;
  protected readonly localTime = localTime;
  protected readonly localDate = localDate;
  protected readonly closeOnBackdropClick = closeOnBackdropClick;

  /** A flight sold in several fares opens them to compare; one sold a single way is chosen at once. */
  protected chooseFare(offer: FlightOfferResponse): void {
    const whole = this.offers().find((o) => o.offerId === offer.offerId) ?? offer;
    if (fareOptions(whole).length > 1) {
      this.fareDialog().open(whole, shownFare(offer));
    } else {
      this.select.emit(offer.offerId);
    }
  }

  protected optionIds(offer: FlightOfferResponse): string {
    return fareOptions(offer)
      .map((option) => option.offerId)
      .join(' ');
  }

  protected has(offer: FlightOfferResponse, optionId: string | null): boolean {
    return fareOptions(offer).some((option) => option.offerId === optionId);
  }

  protected fareCount(offer: FlightOfferResponse): number {
    return fareOptions(offer).length;
  }

  protected toggleFare(feature: FareFeature): void {
    const { fare } = this.filters();
    this.setFilters({
      ...this.filters(),
      fare: fare.includes(feature) ? fare.filter((f) => f !== feature) : [...fare, feature],
    });
  }

  protected sliceLabel(sliceIndex: number): string {
    return this.roundTrip() ? (sliceIndex === 0 ? 'Outbound' : 'Return') : 'Flight';
  }

  protected first(slice: FlightSliceResponse) {
    return slice.segments[0];
  }

  protected last(slice: FlightSliceResponse) {
    return slice.segments[slice.segments.length - 1];
  }

  protected stopsLabel(slice: FlightSliceResponse): string {
    const stops = stopsIn(slice);
    if (stops === 0) {
      // The flying time comes from the API (supplier-stated, or from the airports' time zones), never from the clocks.
      const minutes = slice.segments[0].durationMinutes;
      return minutes == null ? 'Nonstop' : `Nonstop · ${formatDuration(minutes)}`;
    }
    const via = slice.segments.slice(0, -1).map((s) => s.destination);
    const label = `${stops} ${stops === 1 ? 'stop' : 'stops'} via ${via.join(', ')}`;
    // The whole journey, connections included, from the API (null when an airport's time zone is unknown).
    return slice.durationMinutes == null
      ? label
      : `${label} · ${formatDuration(slice.durationMinutes)}`;
  }

  /** Calendar days between local departure and local arrival dates, e.g. +1 for an overnight flight. */
  protected dayShift(slice: FlightSliceResponse): number {
    return daysBetween(
      this.first(slice).departureLocal.slice(0, 10),
      this.last(slice).arrivalLocal.slice(0, 10),
    );
  }

  /** "operated by ZY" for codeshare legs flown by another airline; empty when every leg is flown by its seller. */
  protected operatedBy(slice: FlightSliceResponse): string {
    const operators = [
      ...new Set(
        slice.segments
          .filter((s) => s.operatingCarrier && s.operatingCarrier !== s.marketingCarrier)
          .map((s) => airlineName(s.operatingCarrier!, this.airlines())),
      ),
    ];
    return operators.length ? `operated by ${operators.join(', ')}` : '';
  }

  /** The airline selling the leg's first flight, by name when known. */
  protected carrierName(slice: FlightSliceResponse): string {
    return airlineName(this.first(slice).marketingCarrier, this.airlines());
  }

  protected carrierKnown(slice: FlightSliceResponse): boolean {
    return this.airlines().has(this.first(slice).marketingCarrier);
  }

  protected flightNumbers(slice: FlightSliceResponse): string {
    return slice.segments.map((s) => s.flightNumber).join(' · ');
  }

  protected carriers(offer: FlightOfferResponse): string {
    return carriersOf(offer).join(' ');
  }

  protected hasConnections(offer: FlightOfferResponse): boolean {
    return offer.slices.some((s) => s.segments.length > 1);
  }

  protected setSort(order: SortOrder): void {
    this.glide();
    this.sort.set(order);
  }

  protected removeFilter(group: FilterGroup, value: string | number): void {
    this.setFilters(withoutFilter(this.filters(), group, value));
  }

  protected clearFilters(): void {
    this.setFilters(noFilters);
  }

  protected setFilters(filters: OfferFilters): void {
    this.glide();
    this.filters.set(filters);
  }

  /** Presentation only: cards that stay glide to their new places (ui/flip.ts) instead of jumping. */
  private glide(): void {
    this.arriving.set(false);
    afterNextRender(recordPositions(this.offerList().nativeElement), { injector: this.injector });
  }

  protected openFilters(): void {
    openSheet(this.filtersSheet().nativeElement);
  }

  protected closeFilters(): void {
    this.filtersSheet().nativeElement.close();
  }
}
