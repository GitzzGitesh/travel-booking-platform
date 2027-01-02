import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  afterNextRender,
  computed,
  effect,
  inject,
  Injector,
  signal,
  viewChild,
} from '@angular/core';
import { DOCUMENT, NgTemplateOutlet } from '@angular/common';
import {
  AbstractControl,
  FormArray,
  FormControl,
  FormGroup,
  ReactiveFormsModule,
  ValidationErrors,
  ValidatorFn,
  Validators,
} from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import {
  Api,
  acceptSelectedFlightOfferPrice,
  checkoutOrder,
  getCancellationQuote,
  getCustomerProfile,
  getOrder,
  getOrderTravellers,
  getPaymentEntry,
  listSavedTravellers,
  requestCancellation,
  withdrawCancellationRequest,
  saveOrderTravellers,
  saveTravelDocument,
  revalidateSelectedFlightOffer,
  type CancellationQuoteItemResponse,
  type CancellationQuoteResponse,
  type CheckoutResponse,
  type MoneyResponse,
  type SelectedOfferProblemResponse,
  type OrderResponse,
  type OrderTravellersResponse,
  type FrequentFlyerRequest,
  type PaymentEntryResponse,
  type ProblemDetails,
  type RefundSummaryResponse,
  type SavedTravellerResponse,
  type TravelDocumentKind,
  type TravellerGenderType,
  type TravellerType,
} from '@travel-booking/api-client';
import { CustomerSession } from '../customer-session';
import { displayLocale } from '../display-locale';
import {
  bookedFlight,
  formatMoney,
  instantDate,
  localDate,
  localTime,
} from '../flights/flight-format';
import { boardLabel } from '../hotels/hotel-format';
import { countries, splitPhone } from '../shared/countries';
import type { FareTerms } from '../flights/fare-terms';
import { RouteLine } from '../flights/route-line';
import { ManageBooking } from './manage-booking';
import { RefundSteps } from './refund-steps';
import { WalletShare } from './wallet-share';
import { contactChannels } from '../site-footer/contact-channels';
import { Icon, type IconName } from '../ui/icon';
import { PageBand } from '../ui/page-band';
import { Confetti } from '../ui/confetti';
import { CopyButton } from '../ui/copy-button';
import { CountUp } from '../ui/count-up';
import { recordPositions } from '../ui/flip';
import { Reveal } from '../ui/reveal';
import { DateField } from '../shared/date-field';
import { PhoneField } from '../shared/phone-field';
import { AddOnsStep } from './add-ons/add-ons-step';
import { AddOnsStore } from './add-ons/add-ons-store';
import { AddOnsSummary } from './add-ons/add-ons-summary';
import { type BookingStep, BookingSteps } from './booking-steps';
import { cancellationTermsText } from './cancellation-terms';
import { FareTermsCard } from './fare-terms-card';
import { HoldTimer } from './hold-timer';
import { NameCheck } from './name-check';
import { nextSteps, stepIcon } from './next-steps';
import { orderStatusLabel } from './order-status';
import { PriceBreakdown, chargesServiceFee } from './price-breakdown';
import { PromoCode } from './promo-code';
import { TripDocument } from './trip-document';
import { STRIPE_JS, minorUnits, type StripeElements, type StripeJs } from './stripe';
import { problemBody, problemType } from '../shared/problems';

/** Mirrors the API's rules (OrderTravellerSet, TravelDocument); the server remains the authority. */
const latinName = /^[A-Za-z][A-Za-z '-]{0,59}$/;
const phone = /^\+[1-9][0-9]{6,14}$/;
const country = /^[A-Za-z]{2}$/;
const airlineCode = /^(?=.*[A-Za-z])[A-Za-z0-9]{2}$/;
const memberNumber = /^[A-Za-z0-9]{4,20}$/;
const taxNumber = /^(?=.*[0-9])[A-Za-z0-9/.-][A-Za-z0-9/. -]{3,28}[A-Za-z0-9/.-]$/;
const notBlank = /\S/;

/** A frequent flyer number needs its airline, and the other way round; neither is fine. */
function completeFrequentFlyer(group: AbstractControl): ValidationErrors | null {
  const { frequentFlyerAirline, frequentFlyerNumber } = (group as Traveller).controls;
  return !frequentFlyerAirline.value === !frequentFlyerNumber.value
    ? null
    : { frequentFlyer: true };
}

/**
 * CUS-09: the national part of an E.164 number (after its country code) has 4 to 14 digits. The E.164 rule above, the
 * server's, still applies: this only catches a number too short or too long for its country code before it is sent.
 */
export function nationalNumber(control: AbstractControl<string | null>): ValidationErrors | null {
  const value = control.value;
  if (!value || !phone.test(value)) {
    return null; // empty or not E.164: required and the E.164 pattern report it
  }
  const national = splitPhone(value)?.national ?? '';
  return national.length >= 4 && national.length <= 14 ? null : { nationalNumber: true };
}

/** How often, and how long, a booking or payment still being settled is checked again. */
const pollEvery = 3000;
const pollAttempts = 20;

type Traveller = FormGroup<{
  type: FormControl<TravellerType>;
  givenNames: FormControl<string>;
  surname: FormControl<string>;
  dateOfBirth: FormControl<string>;
  gender: FormControl<TravellerGenderType>;
  documentType: FormControl<TravelDocumentKind>;
  documentNumber: FormControl<string>;
  issuingCountry: FormControl<string>;
  nationality: FormControl<string>;
  expiryDate: FormControl<string>;
  frequentFlyerAirline: FormControl<string>;
  frequentFlyerNumber: FormControl<string>;
}>;

type Step = 'travellers' | 'addons' | 'payment';

type PageState =
  | { kind: 'loading' }
  | { kind: 'signed-out' }
  | { kind: 'not-found' }
  | { kind: 'error' }
  | { kind: 'ready'; order: OrderResponse };

/** An outcome the customer is told: never why a card was refused (generic declines). */
type Message = { tone: 'info' | 'error' | 'success'; text: string };

/**
 * One booking for a signed-in customer (Q8): its travellers and contact, then the payment, then where it stands. The
 * server decides everything (price, what is needed, the outcome); this page sends ids, traveller details and a
 * payment method token only. Card data never reaches us (ADR 0006): in Development and Staging the test provider's
 * named test methods stand in for the provider's card component.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    AddOnsStep,
    AddOnsSummary,
    BookingSteps,
    ManageBooking,
    RefundSteps,
    WalletShare,
    FareTermsCard,
    Icon,
    NameCheck,
    NgTemplateOutlet,
    PageBand,
    ReactiveFormsModule,
    RouterLink,
    Confetti,
    CopyButton,
    CountUp,
    DateField,
    HoldTimer,
    Reveal,
    PriceBreakdown,
    PhoneField,
    PromoCode,
    TripDocument,
    RouteLine,
  ],
  providers: [AddOnsStore],
  selector: 'app-booking-page',
  styleUrls: [
    './booking-page.css',
    './booking-checkout.css',
    './booking-traveller.css',
    './booking-pass.css',
    './booking-trip.css',
    './booking-review.css',
  ],
  templateUrl: './booking-page.html',
})
export class BookingPage {
  private readonly api = inject(Api);
  private readonly document = inject(DOCUMENT);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly destroyed = signal(false);
  protected readonly session = inject(CustomerSession);
  /** The extras chosen on the Add-ons step: kept while the page is open, not part of the order yet (ADR 0061). */
  protected readonly addOns = inject(AddOnsStore);
  protected readonly formatMoney = formatMoney;
  protected readonly instantDate = instantDate;
  protected readonly statusLabel = orderStatusLabel;
  protected readonly chargesServiceFee = chargesServiceFee;
  protected readonly countries = countries;
  protected readonly stepIcon = stepIcon;
  /** The two the airlines' documents and the server know (TravellerGenderType). */
  protected readonly genders = [
    { value: 'Female', icon: 'M12 14a5 5 0 1 0 0-10 5 5 0 0 0 0 10zM12 14v7M9 18h6' },
    { value: 'Male', icon: 'M10 19a5 5 0 1 0 0-10 5 5 0 0 0 0 10zM13.5 10.5 20 4M15 4h5v5' },
  ] as const;

  protected readonly orderId = inject(ActivatedRoute).snapshot.paramMap.get('orderId') ?? '';
  protected readonly state = signal<PageState>({ kind: 'loading' });
  protected readonly step = signal<Step>('travellers');
  protected readonly busy = signal(false);
  protected readonly message = signal<Message | null>(null);
  protected readonly entry = signal<PaymentEntryResponse | null>(null);
  // Card entry (ADR 0006): Stripe's Payment Element, loaded from js.stripe.com when the payment step shows.
  private readonly stripeJs = inject(STRIPE_JS);
  private readonly cardElement = viewChild<ElementRef<HTMLElement>>('cardElement');
  private stripe: StripeJs | null = null;
  private elements: StripeElements | null = null;
  private cardMount: { destroy(): void } | null = null;
  protected readonly paymentMethod = new FormControl('', {
    nonNullable: true,
    validators: [Validators.required],
  });
  protected readonly submitted = signal(false);
  /** Presentation only: a payment request is under way, and a booking was confirmed on this visit. */
  protected readonly paying = signal(false);
  protected readonly celebrate = signal(false);
  private cancellationKey: string | null = null;
  private readonly stepHeading = viewChild<ElementRef<HTMLElement>>('stepHeading');
  private readonly tripHeading = viewChild<ElementRef<HTMLElement>>('tripHeading');
  private readonly nameCheck = viewChild(NameCheck);

  protected readonly item = computed(() => {
    const state = this.state();
    return state.kind === 'ready' ? state.order.items[0] : null;
  });
  /**
   * A hotel stay (ADR 0030) or a flight: only the wording differs, never the booking rules. Until the order is read (or
   * once signed out), the product this browser last saw for this order, so the way back leads to the right search.
   */
  protected readonly isHotel = computed(
    () => (this.item()?.product ?? this.lastSeenProduct()) === 'Hotel',
  );
  private readonly rememberProduct = effect(() => {
    const product = this.item()?.product;
    if (product) {
      this.store(`booking:${this.orderId}:product`, product);
    }
  });
  /** Who confirms the booking: "the airline" or "the hotel". */
  protected readonly supplier = computed(() => (this.isHotel() ? 'hotel' : 'airline'));
  /** What is booked: "flight" or "room". */
  protected readonly product = computed(() => (this.isHotel() ? 'room' : 'flight'));
  /** A hotel stay's agreed cancellation terms, which its refund follows (ADR 0030 §7); the deadline in the hotel's own zone, labelled. */
  protected readonly cancellationTerms = computed(() =>
    cancellationTermsText(this.item()?.cancellation, this.item()?.hotel?.timeZone),
  );
  /** The supplier's ticket numbers once the flight is ticketed (ADR 0036); none for a hotel, or a cancelled or failed flight. */
  protected readonly ticketNumbers = computed(() => this.item()?.ticketNumbers ?? []);
  /** A printable itinerary exists once something in the order is confirmed (CUS-16). */
  protected readonly hasItinerary = computed(() => {
    const state = this.state();
    return state.kind === 'ready' && state.order.items.some((i) => i.status === 'Confirmed');
  });
  /** Booked, in full or in part: the page shows its documents, price and help beside the trip. */
  protected readonly booked = computed(() => {
    const state = this.state();
    return (
      state.kind === 'ready' &&
      (state.order.status === 'Confirmed' || state.order.status === 'PartiallyConfirmed')
    );
  });
  protected readonly contactUs = contactChannels;
  /** "Important information": what holds for most trips, said as such; the airline's own rules decide. */
  protected readonly importantLines = computed<
    readonly { icon: IconName; title?: string; text: string }[]
  >(() =>
    this.isHotel()
      ? [
          { icon: 'calendar', text: 'Check-in and check-out are the hotel’s local dates.' },
          { icon: 'ticket', text: 'Keep the booking reference: it is the hotel’s own.' },
        ]
      : [
          {
            icon: 'suitcase',
            title: 'Bag sizes',
            text: 'Most airlines take a cabin bag up to 55 × 40 × 20 cm, and a checked bag up to 158 cm in all (length + width + height). Check your airline’s own limits.',
          },
          {
            icon: 'passport',
            title: 'Passport validity',
            text: 'Many countries ask for a passport valid for at least 6 months after you arrive.',
          },
          {
            icon: 'globe',
            title: 'Visas',
            text: 'You may need a visa for your destination, and for a country you only change planes in. Check with its embassy before you pay: we do not check this for you.',
          },
          {
            icon: 'battery',
            title: 'Power banks',
            text: 'Keep power banks and spare batteries in your cabin bag, never in a checked bag. Up to 100 Wh is usually allowed; above that, ask the airline first.',
          },
          { icon: 'clock', text: 'Flight times are each airport’s local time.' },
          {
            icon: 'ticket',
            text: 'The airline’s e-ticket record is the authoritative record of your ticket.',
          },
          { icon: 'user', text: 'Names must match each traveller’s travel document.' },
        ],
  );
  /** "What happens next" (CUS-15): copy only, chosen by the server's order status and the product. */
  protected readonly nextSteps = computed(() => {
    const state = this.state();
    const item = this.item();
    return state.kind === 'ready' && item ? nextSteps(state.order.status, item.product) : null;
  });
  /**
   * The customer's saved travellers (CUS-22), for the picker in the travellers step: held in memory only, never stored in
   * the browser. Empty when they cannot be read (failed, none, or signed out): then there is no picker.
   */
  protected readonly savedProfiles = signal<readonly SavedTravellerResponse[]>([]);
  /** Which saved traveller each traveller row was filled from (by row), so one is not used twice. */
  protected readonly picks = signal<readonly (string | null)[]>([]);
  /** The order's refunds as the server states them for the customer (CUS-19, F-68): status, amount once approved, dates. */
  protected readonly refunds = computed(() => {
    const state = this.state();
    return state.kind === 'ready' ? (state.order.refunds ?? []) : [];
  });
  /** The indicative refund quote (CUS-18): shown, never sent back, and never a condition for asking to cancel. */
  protected readonly quote = signal<CancellationQuoteResponse | null>(null);
  protected readonly quoteUnavailable = signal(false);
  protected readonly quoting = signal(false);
  /** The travellers' names once the booking is made (the customer's own order page); empty until read. */
  protected readonly bookedTravellers = signal<readonly string[]>([]);

  /** What the booked fare includes and costs to change, as agreed when it was selected (ADR 0056). */
  protected readonly fareTerms = computed(
    // The contract sends an order's terms as text, with the same words as on a search.
    () => (this.item()?.flight?.fare ?? null) as FareTerms | null,
  );
  protected readonly firstDeparture = computed(
    () => this.item()?.flight?.legs[0]?.segments[0]?.departureLocal ?? null,
  );
  /** "2 adults, 1 child". */
  protected readonly party = computed(() => {
    const needed = this.item()?.travellers;
    return needed
      ? [
          count(needed.adults, 'adult', 'adults'),
          count(needed.children, 'child', 'children'),
          count(needed.infants, 'infant', 'infants'),
        ]
          .filter(Boolean)
          .join(', ')
      : '';
  });

  /** The steps of this booking. Extras are a step of their own only when the fare says what it includes. */
  protected readonly steps = computed<readonly BookingStep[]>(() => [
    { id: 'summary', label: 'Trip Summary' },
    { id: 'travellers', label: this.isHotel() ? 'Guests' : 'Traveller' },
    ...(this.fareTerms() ? [{ id: 'addons', label: 'Add-ons' }] : []),
    { id: 'payment', label: 'Payment' },
    ...(this.booked() ? [{ id: 'confirmed', label: 'Confirmed' }] : []),
  ]);
  /** The trip summary and the travellers share a page: which of them the customer has reached. */
  private readonly atTravellers = signal(false);
  protected readonly stage = computed(() =>
    this.booked()
      ? 'confirmed'
      : this.step() === 'travellers' && !this.atTravellers()
        ? 'summary'
        : this.step(),
  );
  private readonly watchTravellers = effect((onCleanup) => {
    const form = this.travellersForm()?.nativeElement;
    if (typeof IntersectionObserver !== 'function') {
      this.atTravellers.set(true);
      return;
    }
    if (!form) {
      return;
    }
    // Reached once the form's top passes the middle of the screen.
    const observer = new IntersectionObserver(
      ([entry]) =>
        this.atTravellers.set(entry.isIntersecting || entry.boundingClientRect.bottom < 0),
      { rootMargin: '0px 0px -50% 0px' },
    );
    observer.observe(form);
    onCleanup(() => observer.disconnect());
  });

  /**
   * Each leg as booked, local times at each airport: set as the itinerary (times and codes) for the eye, and read as one
   * sentence ("LHR → JFK · ZZ202 · Mon 19 Oct, 07:05 – 09:20") by assistive technology.
   */
  protected readonly flightLegs = computed(() =>
    (this.item()?.flight?.legs ?? []).map((leg) => {
      const first = leg.segments[0];
      const last = leg.segments[leg.segments.length - 1];
      const flights = leg.segments.map(bookedFlight).join(' · ');
      const date = localDate(first.departureLocal);
      const departs = localTime(first.departureLocal);
      const arrives = localTime(last.arrivalLocal);
      return {
        from: first.origin,
        to: last.destination,
        flights,
        date,
        departs,
        arrives,
        segments: leg.segments.map((segment) => ({
          flight: bookedFlight(segment),
          departs: `${segment.origin} ${localTime(segment.departureLocal)}, ${localDate(segment.departureLocal)}`,
          arrives: `${segment.destination} ${localTime(segment.arrivalLocal)}, ${localDate(segment.arrivalLocal)}`,
        })),
        text: `${first.origin} → ${last.destination} · ${flights} · ${date}, ${departs} – ${arrives}`,
      };
    }),
  );

  /** "Mock Central Hotel, 1 Mock Street · Tue 10 Nov – Fri 13 Nov (3 nights) · Double room, Breakfast". */
  protected readonly stay = computed(() => {
    const stay = this.item()?.hotel;
    return stay
      ? `${stay.hotel}, ${stay.address} · ${localDate(stay.checkIn)} – ${localDate(stay.checkOut)} (${stay.nights} ${stay.nights === 1 ? 'night' : 'nights'}) · ${stay.room}, ${boardLabel(stay.board)}`
      : null;
  });

  protected readonly documentsRequired = computed(
    () => this.item()?.travellers?.documentsRequired ?? false,
  );

  /** Every flight traveller gives a passport; the server takes it only when the airline requires documents (ADR 0020). */
  protected readonly passports = computed(() => !this.isHotel() || this.documentsRequired());
  /**
   * A price change found at payment, whether the supplier's price or our service fee changed (F-01, F-05): shown with
   * the previous and new totals and fees, and paid only once the customer accepts it.
   */
  protected readonly priceChange = signal<{
    quoteId: string;
    previous: MoneyResponse | null;
    next: MoneyResponse;
    previousFee: MoneyResponse | null;
    nextFee: MoneyResponse | null;
  } | null>(null);
  /** The price the airline confirmed (or the customer accepted) since the order was made, if it differs. */
  private readonly confirmedPrice = signal<MoneyResponse | null>(null);
  /** The service fee in that confirmed price (ADR 0038). */
  private readonly confirmedFee = signal<MoneyResponse | null>(null);
  /** The promo code on the order (ADR 0054), as the server states it; its discount is in the order's price breakdown. */
  protected readonly promoCode = computed(() => {
    const state = this.state();
    return state.kind === 'ready' ? (state.order.promoCode ?? null) : null;
  });
  /** A payment attempt is unresolved, so the server refuses to change the code. */
  protected readonly promoLocked = signal(false);
  protected readonly promoBusy = signal(false);
  /**
   * A price confirmed since the order was made, with a promo code: only the server can say the new total, and it does so
   * (promo-discount-changed) before it authorises anything. Until then no total is shown, never one without the discount.
   */
  protected readonly totalToCome = computed(() => !!this.promoCode() && !!this.confirmedPrice());
  /** What the customer pays: the server's price, never computed here. */
  protected readonly price = computed(
    () => this.confirmedPrice() ?? this.item()?.agreedPrice ?? null,
  );
  /** The order currency's minor-unit digits, or undefined when the payment provider cannot charge it (PAY-04). */
  protected readonly currencyDigits = computed(() => {
    const currency = this.price()?.currency;
    return this.entry()?.currencies.find((c) => c.code === currency)?.minorUnitDigits;
  });
  /** The price the server refused to charge exactly (payment-not-available, F-29): it is never sent again. */
  private readonly refusedPrice = signal<MoneyResponse | null>(null);
  /** A price in a currency the provider cannot charge: no payment is offered (the server refuses it too, F-29). */
  protected readonly currencyUnavailable = computed(
    () =>
      !!this.entry() &&
      !!this.price() &&
      (this.currencyDigits() === undefined || this.refusedPrice() === this.price()),
  );
  /**
   * The price line by line, as the server states it: the order's own breakdown, or, once a new price is confirmed or
   * accepted, that price's service fee and total (its fare line would need arithmetic here, so it is left out).
   */
  protected readonly breakdown = computed(() => {
    const confirmed = this.confirmedPrice();
    if (confirmed) {
      return { fare: null, serviceFee: this.confirmedFee(), discount: null, total: confirmed };
    }
    return this.item()?.priceBreakdown ?? null;
  });
  /** The flight cannot be paid for any more (expired, sold out): a new search is needed. */
  protected readonly searchAgain = signal(false);
  protected readonly payable = computed(() => {
    const state = this.state();
    return state.kind === 'ready' && state.order.status === 'AwaitingPayment';
  });

  protected readonly travellers = new FormArray<Traveller>([]);

  // BUG-003: once the session is signed out, nothing of this booking stays on screen or in the form: the page shows
  // its signed-out state, as after a reload.
  private readonly clearOnSignOut = effect(() => {
    if (this.session.state().kind !== 'signed-out' || this.state().kind === 'signed-out') {
      return;
    }
    this.travellers.clear();
    this.contact.reset();
    this.invoice.reset();
    this.invoiceWanted.reset();
    this.savedProfiles.set([]);
    this.picks.set([]);
    this.bookedTravellers.set([]);
    this.message.set(null);
    this.entry.set(null);
    this.quote.set(null);
    this.addOns.clear();
    this.state.set({ kind: 'signed-out' });
  });
  protected readonly contact = new FormGroup({
    email: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.email, Validators.maxLength(254)],
    }),
    // One E.164 string from the country code and the national number (shared/phone-field.ts, CUS-09).
    phone: new FormControl<string | null>(null, {
      validators: [Validators.required, Validators.pattern(phone), nationalNumber],
    }),
  });

  /** An invoice in a company's name (ADR 0057): off until asked for, and then complete. */
  protected readonly invoiceWanted = new FormControl(false, { nonNullable: true });
  protected readonly invoice = new FormGroup({
    companyName: required(120),
    taxId: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.pattern(taxNumber)],
    }),
    address: required(200),
    region: new FormControl('', { nonNullable: true, validators: [Validators.maxLength(60)] }),
  });

  constructor() {
    this.invoice.disable();
    this.invoiceWanted.valueChanges.subscribe((wanted) =>
      wanted ? this.invoice.enable() : this.invoice.disable(),
    );
    const again = () => void this.refreshBooked();
    inject(DestroyRef).onDestroy(() => {
      this.destroyed.set(true);
      this.document.removeEventListener('visibilitychange', again);
    });
    afterNextRender(() => this.document.addEventListener('visibilitychange', again));
    afterNextRender(() => void this.load()); // client-rendered only (ADR 0009)
  }

  protected signIn(): void {
    this.session.openSignIn(this.router.url);
  }

  protected travellerLabel(type: TravellerType, index: number): string {
    const kind = type === 'Child' ? 'Child' : type === 'Infant' ? 'Infant' : 'Adult';
    return `Traveller ${index + 1} (${kind.toLowerCase()})`;
  }

  /** "Ada Testperson", as typed so far. */
  protected travellerName(traveller: Traveller): string {
    const { givenNames, surname } = traveller.controls;
    return [givenNames.value.trim(), surname.value.trim()].filter(Boolean).join(' ');
  }

  protected initials(traveller: Traveller): string {
    const { givenNames, surname } = traveller.controls;
    return [givenNames.value, surname.value]
      .map((name) => name.trim().charAt(0).toUpperCase())
      .join('');
  }

  /** How much of a traveller's card is right, from 0 to 1: its ring. The form's own rules decide. */
  protected filledShare(traveller: Traveller): number {
    const { givenNames, surname, dateOfBirth, gender, ...document } = traveller.controls;
    const needed: AbstractControl[] = [givenNames, surname, dateOfBirth, gender];
    if (this.passports()) {
      needed.push(document.documentNumber, document.nationality, document.expiryDate);
    }
    if (this.documentsRequired()) {
      needed.push(document.issuingCountry);
    }
    return needed.filter((control) => control.valid).length / needed.length;
  }

  /** A document number as it is printed: capitals and digits, whatever was typed between them. */
  protected formatNumber(traveller: Traveller, event: Event): void {
    const box = event.target as HTMLInputElement;
    const caret = (box.selectionStart ?? box.value.length) - box.value.length;
    const printed = box.value.replace(/[\s.\-/]/g, '').toUpperCase();
    if (printed !== box.value) {
      box.value = printed;
      box.setSelectionRange(printed.length + caret, printed.length + caret);
      traveller.controls.documentNumber.setValue(printed);
    }
  }

  /** "36 years · Adult" on the day the server counts ages, once the date of birth fits the traveller's type. */
  protected ageText(traveller: Traveller): string | null {
    const { dateOfBirth, type } = traveller.controls;
    const state = this.state();
    const ageOn = state.kind === 'ready' ? ageOnDate(state.order) : null;
    if (!dateOfBirth.value || dateOfBirth.invalid || !ageOn) {
      return null;
    }
    const age = ageAt(dateOfBirth.value, ageOn);
    const years = age < 1 ? 'Under 1 year' : `${age} ${age === 1 ? 'year' : 'years'}`;
    return `${years} · ${type.value}`;
  }

  /** Enter moves to the next field of the form; on the last one it continues, as the button does. */
  protected nextField(event: Event): void {
    const field = event.target as HTMLElement;
    if (!field.matches('input, select') || field.closest('dialog')) {
      return;
    }
    const form = field.closest('form')!;
    const fields = [...form.querySelectorAll<HTMLInputElement>('input, select')].filter(
      (f) =>
        !f.disabled &&
        f.type !== 'checkbox' && // ticked on purpose, never on the way
        !f.closest('[hidden], dialog') &&
        // Of a group of radios, the one the keyboard would reach.
        (f.type !== 'radio' ||
          f ===
            (form.querySelector(`[name="${f.name}"]:checked`) ??
              form.querySelector(`[name="${f.name}"]`))),
    );
    const radio = field.matches('[type="radio"]');
    const at = fields.findIndex(
      (f) => f === field || (radio && f.name === (field as HTMLInputElement).name),
    );
    const next = at === -1 ? undefined : fields[at + 1];
    if (next) {
      event.preventDefault();
      next.focus();
    }
  }

  /** Travellers the customer folded away. One with a detail to correct always shows. */
  private readonly folded = signal<ReadonlySet<number>>(new Set());
  private readonly travellersForm = viewChild<ElementRef<HTMLElement>>('travellersForm');

  protected travellerOpen(index: number): boolean {
    const traveller = this.travellers.at(index);
    return (
      !this.folded().has(index) ||
      Object.values(traveller.controls).some((control) => this.invalid(control)) ||
      this.frequentFlyerIncomplete(traveller)
    );
  }

  protected toggleTraveller(index: number): void {
    const form = this.travellersForm()?.nativeElement;
    const glide = form && typeof matchMedia === 'function' ? recordPositions(form) : undefined;
    this.folded.update((folded) => {
      const next = new Set(folded);
      if (!next.delete(index)) {
        next.add(index);
      }
      return next;
    });
    // The cards below glide to where the fold puts them, once it is drawn.
    afterNextRender(() => glide?.(), { injector: this.injector });
  }

  /** QA BUG-005: why a date of birth does not fit the traveller's type, on the date the server counts ages on. */
  protected ageHint(type: TravellerType): string {
    const state = this.state();
    const ageOn = state.kind === 'ready' ? ageOnDate(state.order) : null;
    const range = type === 'Infant' ? 'under 2' : type === 'Child' ? '2 to 11' : '12 or over';
    return ageOn
      ? `This traveller must be ${range} years old on ${new Intl.DateTimeFormat(displayLocale, { day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' }).format(new Date(ageOn + 'T00:00:00Z'))}.`
      : '';
  }

  /**
   * The saved travellers this row may be filled from: only those whose date of birth fits the row's type on the date the
   * server counts ages on (an adult's row never offers a child).
   */
  protected pickerOptions(type: TravellerType): readonly SavedTravellerResponse[] {
    const state = this.state();
    const fits = ageForType(type, state.kind === 'ready' ? ageOnDate(state.order) : null);
    return this.savedProfiles().filter(
      (t) => fits(new FormControl(t.dateOfBirth, { nonNullable: true })) === null,
    );
  }

  /**
   * Each saved traveller as a box to tick: the row they fill, or the row ticking them would fill. That is the first one
   * of their age with nobody picked, an empty one before one typed in. Without a row, there is no place for them.
   */
  protected savedChoices(): readonly {
    saved: SavedTravellerResponse;
    row: number;
    picked: boolean;
    note: string;
  }[] {
    const rows = this.travellers.controls.map((t, i) => ({
      i,
      fits: this.pickerOptions(t.controls.type.value),
      picked: this.picks()[i] != null,
      empty: !this.travellerName(t),
    }));
    return this.savedProfiles().map((saved) => {
      const at = this.picks().indexOf(saved.travellerId);
      const places = rows.filter((r) => r.fits.some((t) => t.travellerId === saved.travellerId));
      const free = places.filter((r) => !r.picked);
      const row = at !== -1 ? at : ((free.find((r) => r.empty) ?? free[0])?.i ?? -1);
      return {
        saved,
        row,
        picked: at !== -1,
        note:
          at !== -1
            ? `Traveller ${at + 1}`
            : row !== -1
              ? 'Saved in your account'
              : places.length
                ? 'Untick someone to choose them'
                : 'Not the age of anyone on this trip',
      };
    });
  }

  /** Ticked: fills their row. Unticked: empties it again. */
  protected toggleSaved(travellerId: string, ticked: boolean): void {
    // Looked up now, so a name typed a moment ago counts.
    const choice = this.savedChoices().find((c) => c.saved.travellerId === travellerId);
    if (choice && choice.row !== -1) {
      this.pick(choice.row, ticked ? travellerId : '');
    }
  }

  /**
   * Fills one row from a saved traveller: names, date of birth and gender only, never a document (none is saved). It
   * submits nothing: the customer still checks the row and continues, and the server validates as for typed details.
   */
  protected pick(row: number, travellerId: string): void {
    const saved = this.savedProfiles().find((t) => t.travellerId === travellerId);
    const picks = [...this.picks()];
    const hadPick = picks[row] != null;
    picks[row] = saved ? travellerId : null;
    this.picks.set(picks);
    const traveller = this.travellers.at(row);
    if (!saved) {
      // Unticked: empty what the pick copied, so the same person cannot end up in two rows (the saved
      // traveller is offered to the other rows again).
      if (hadPick) {
        traveller.patchValue({ givenNames: '', surname: '', dateOfBirth: '', gender: null });
      }
      return;
    }
    traveller.patchValue({
      givenNames: saved.givenNames,
      surname: saved.surname,
      dateOfBirth: saved.dateOfBirth,
      gender: saved.gender,
    });
    traveller.markAsDirty();
  }

  protected invalid(control: FormControl<unknown>): boolean {
    return control.invalid && (control.touched || this.submitted());
  }

  /** One half of the frequent flyer number without the other. */
  protected frequentFlyerIncomplete(traveller: Traveller): boolean {
    return (
      traveller.hasError('frequentFlyer') &&
      (this.submitted() ||
        (traveller.controls.frequentFlyerAirline.touched &&
          traveller.controls.frequentFlyerNumber.touched))
    );
  }

  /** Continue: a flight's names are looked at once more, against the passport, before they are sent. */
  protected continueFromTravellers(): void {
    if (this.stage() === 'summary' && this.travellers.pristine && this.detailsMissing()) {
      this.goTo('travellers'); // on a phone the button is in reach before the form is: show the form, no errors yet
      return;
    }
    if (this.busy() || this.isHotel() || this.detailsMissing()) {
      void this.saveTravellers(); // it says what is missing
      return;
    }
    this.nameCheck()?.open(
      this.travellers.controls.map(({ controls }) => ({
        given: controls.givenNames.value.trim(),
        surname: controls.surname.value.trim(),
      })),
    );
  }

  /** "Edit" in the name check: back to the first traveller's names. */
  protected editNames(): void {
    this.folded.set(new Set());
    afterNextRender(
      () =>
        this.travellersForm()
          ?.nativeElement.querySelector<HTMLElement>('[formcontrolname="givenNames"]')
          ?.focus(),
      { injector: this.injector },
    );
  }

  protected detailsMissing(): boolean {
    return this.travellers.invalid || this.contact.invalid || this.invoice.invalid;
  }

  private focusFirstInvalid(): void {
    afterNextRender(
      () => {
        const wrong =
          this.travellersForm()?.nativeElement.querySelector<HTMLElement>('[aria-invalid="true"]');
        const field = wrong?.matches('input, select')
          ? wrong
          : wrong?.querySelector<HTMLElement>('input, select, button');
        field?.focus({ preventScroll: true });
        field?.scrollIntoView?.({ block: 'center' }); // clear of the steps above and the button below
      },
      { injector: this.injector },
    );
  }

  /** Saves the travellers and contact (and documents when the airline needs them), then shows the payment. */
  protected async saveTravellers(): Promise<void> {
    this.submitted.set(true);
    if (this.busy()) {
      return;
    }
    if (this.detailsMissing()) {
      this.travellers.markAllAsTouched();
      this.contact.markAllAsTouched();
      this.invoice.markAllAsTouched();
      this.message.set({ tone: 'error', text: 'Check the highlighted details.' });
      this.focusFirstInvalid();
      return;
    }
    await this.act(async () => {
      const values = this.travellers.getRawValue();
      const invoice = this.invoice.getRawValue();
      await this.api.invoke(saveOrderTravellers, {
        orderId: this.orderId,
        body: {
          contact: this.contact.getRawValue(),
          travellers: values.map((t) => ({
            type: t.type,
            givenNames: t.givenNames.trim(),
            surname: t.surname.trim(),
            dateOfBirth: t.dateOfBirth,
            gender: t.gender,
            ...frequentFlyer(t.frequentFlyerAirline, t.frequentFlyerNumber),
          })),
          ...(this.invoiceWanted.value && {
            invoice: {
              companyName: invoice.companyName.trim(),
              taxId: invoice.taxId.trim(),
              address: invoice.address.trim(),
              region: invoice.region.trim() || null,
            },
          }),
        },
      });
      if (this.documentsRequired()) {
        for (const [position, t] of values.entries()) {
          await this.api.invoke(saveTravelDocument, {
            orderId: this.orderId,
            position,
            body: {
              type: t.documentType,
              number: t.documentNumber.trim(),
              issuingCountry: t.issuingCountry.toUpperCase(),
              nationality: t.nationality.toUpperCase(),
              expiryDate: t.expiryDate,
            },
          });
        }
      }
      this.remember();
      await this.loadEntry();
      this.message.set(null);
      this.goTo(this.fareTerms() ? 'addons' : 'payment');
    });
  }

  /** Back to a finished step, from the header or the button below the payment. */
  protected backTo(step: string): void {
    if (this.busy()) {
      return;
    }
    this.message.set(null);
    this.goTo(step === 'addons' ? 'addons' : 'travellers', step === 'summary');
  }

  protected toPayment(): void {
    this.message.set(null);
    this.goTo('payment');
  }

  /**
   * Asks operations to cancel the booking (ADR 0029): nothing is cancelled or promised by asking. One key per intent,
   * kept until the server answers, so a retry after a lost answer returns the same request.
   */
  protected async requestCancellation(): Promise<void> {
    if (this.busy()) {
      return;
    }
    this.cancellationKey ??= crypto.randomUUID();
    const key = this.cancellationKey;
    await this.act(async () => {
      try {
        await this.api.invoke(requestCancellation, {
          orderId: this.orderId,
          'Idempotency-Key': key,
        });
        this.cancellationKey = null;
        this.message.set({
          tone: 'success',
          text: 'We have received your request. We will email you once our team has handled it.',
        });
      } catch (error) {
        // Kept after a lost answer (no response, or a server error), so the retry repeats the same request.
        if (error instanceof HttpErrorResponse && error.status >= 400 && error.status < 500) {
          this.cancellationKey = null;
        }
        if (problemType(error) !== 'cancellation-already-requested') {
          throw error;
        }
        this.message.set({ tone: 'info', text: 'You have already asked to cancel this booking.' });
      }
      await this.reload();
    });
  }

  /**
   * Asks the server what the customer would get back if the booking were cancelled now (CUS-18). Read-only and
   * indicative: it uses its own busy flag, so it never holds back the request to cancel, and a failure only says so.
   */
  protected async seeQuote(): Promise<void> {
    if (this.quoting()) {
      return;
    }
    this.quoting.set(true);
    this.quoteUnavailable.set(false);
    try {
      this.quote.set(await this.api.invoke(getCancellationQuote, { orderId: this.orderId }));
    } catch (error) {
      this.quote.set(null);
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.session.markSignedOut();
        this.state.set({ kind: 'signed-out' });
        return;
      }
      this.quoteUnavailable.set(true);
    } finally {
      this.quoting.set(false);
    }
  }

  /** What one item's estimate says, from the server's basis and amounts (nothing computed here). */
  protected quoteText(item: CancellationQuoteItemResponse): string {
    const supplier = item.product === 'Hotel' ? 'hotel' : 'airline';
    switch (item.basis) {
      case 'NothingCharged':
        return 'Nothing was charged, so there is nothing to refund.';
      case 'HotelTerms':
      case 'SupplierQuote':
        if (item.refund) {
          return `${item.atLeast ? 'At least ' : ''}${formatMoney(item.refund)} back`;
        }
        return `We will know the refund once the ${supplier} has cancelled.`;
      case 'KnownAfterCancellation':
        return `We will know the refund once the ${supplier} has cancelled.`;
      default:
        return 'We cannot estimate this right now.';
    }
  }

  /** "27 December, 14:05": when the quote was made, in the customer's own time zone. */
  protected quotedAt(instant: string): string {
    return new Intl.DateTimeFormat(displayLocale, {
      day: 'numeric',
      month: 'long',
      hour: '2-digit',
      minute: '2-digit',
    }).format(new Date(instant));
  }

  /** A refund's customer status (F-68): never the staff reason, the people or the supplier's figures. */
  protected refundStatus(refund: RefundSummaryResponse): string {
    switch (refund.status) {
      case 'Processing':
        return 'We are processing your refund';
      case 'Refunded':
        return refund.refundedAt ? `Refunded on ${instantDate(refund.refundedAt)}` : 'Refunded';
      case 'Delayed':
        return 'Your refund is delayed; our team will contact you';
      case 'NoRefund':
        return 'Nothing to refund';
      default:
        return refund.status;
    }
  }

  protected async withdrawCancellation(): Promise<void> {
    const state = this.state();
    const request = state.kind === 'ready' ? state.order.cancellationRequest : null;
    if (!request || this.busy()) {
      return;
    }
    await this.act(async () => {
      await this.api.invoke(withdrawCancellationRequest, {
        orderId: this.orderId,
        requestId: request.requestId,
      });
      this.message.set({
        tone: 'success',
        text: `Your request is withdrawn. If our team had already cancelled with the ${this.supplier()}, we will contact you.`,
      });
      await this.reload();
    });
  }

  /** Pays with the chosen method; the server books, and charges only what the airline confirmed. */
  protected async pay(): Promise<void> {
    const card = this.entry()?.mode === 'Card';
    if (this.busy() || (!card && this.paymentMethod.invalid)) {
      this.paymentMethod.markAsTouched();
      return;
    }
    if (this.priceChange() || this.currencyUnavailable() || this.promoBusy()) {
      return; // the new price is accepted first; an unchargeable currency is never sent
    }
    if (!card) {
      const key = this.attemptKey(); // before any await: a double click sends one attempt
      await this.act(() => this.checkout(key, 0));
      return;
    }
    // act() marks the page busy at once, so a double click sends one attempt here too.
    await this.act(async () => {
      const unfinished = this.storedAttempt();
      if (unfinished) {
        this.paymentMethod.setValue(unfinished.token); // an attempt still under way: continue it, never a second card payment
      } else if (!(await this.createCardToken())) {
        return;
      }
      await this.checkout(this.attemptKey(), 0);
    });
  }

  // Stripe validates the card and creates a ConfirmationToken in the browser; only its id comes to us (ADR 0006).
  private async createCardToken(): Promise<boolean> {
    if (!this.stripe || !this.elements) {
      this.message.set({
        tone: 'error',
        text: 'Card payment is still loading. Please try again in a moment.',
      });
      return false;
    }
    const submitted = await this.elements.submit();
    if (submitted.error) {
      this.message.set({
        tone: 'error',
        text: submitted.error.message ?? 'Check your card details.',
      });
      return false;
    }
    const created = await this.stripe.createConfirmationToken({ elements: this.elements });
    if (created.error || !created.confirmationToken) {
      this.message.set({
        tone: 'error',
        text: created.error?.message ?? 'Check your card details.',
      });
      return false;
    }
    this.paymentMethod.setValue(created.confirmationToken.id);
    return true;
  }

  // The Payment Element, once per visit of the payment step, sized to the server's price (for display only).
  private async mountCard(): Promise<void> {
    const entry = this.entry();
    const price = this.price();
    const container = this.cardElement()?.nativeElement;
    const digits = this.currencyDigits();
    if (
      entry?.mode !== 'Card' ||
      !entry.publishableKey ||
      !price ||
      digits === undefined ||
      !container ||
      this.cardMount
    ) {
      return;
    }
    try {
      this.stripe ??= await this.stripeJs(entry.publishableKey);
      this.elements = this.stripe.elements({
        mode: 'payment',
        amount: minorUnits(price.amount, digits),
        currency: price.currency.toLowerCase(),
        captureMethod: 'manual',
        paymentMethodTypes: ['card'], // like the PaymentIntent: cards only (manual capture), never a wallet the server refuses
      });
      const element = this.elements.create('payment');
      element.mount(container);
      this.cardMount = element;
    } catch {
      this.message.set({
        tone: 'error',
        text: 'Card payment could not be loaded. Please try again shortly.',
      });
    }
  }

  /** Accepts the new price the airline quoted (F-01); then the customer pays it. */
  protected async acceptPrice(): Promise<void> {
    const change = this.priceChange();
    const item = this.item();
    if (!change || !item || this.busy()) {
      return;
    }
    await this.act(async () => {
      const confirmed = await this.api.invoke(acceptSelectedFlightOfferPrice, {
        selectedOfferId: item.selectedOfferId,
        body: { priceQuoteId: change.quoteId },
      });
      this.confirmedPrice.set(confirmed.totalPrice);
      this.confirmedFee.set(confirmed.serviceFee);
      this.priceChange.set(null);
      this.showCardTotal();
      this.message.set({
        tone: 'info',
        text: this.promoCode()
          ? `New price accepted: ${formatMoney(confirmed.totalPrice)} before your promo code.`
          : `New price accepted: ${formatMoney(confirmed.totalPrice)}. You can pay now.`,
      });
    });
  }

  /** The order after a promo code was applied or removed: its new total, or still a confirmed price to settle at payment. */
  protected promoChanged(order: OrderResponse): void {
    this.showAnswer(order);
    this.showCardTotal();
    const total = order.items[0]?.agreedPrice;
    this.message.set(
      total && !this.confirmedPrice()
        ? {
            tone: 'success',
            text: `${order.promoCode ? 'Promo code applied' : 'Promo code removed'}. Your total is now ${formatMoney(total)}.`,
          }
        : null,
    );
  }

  // The card component shows the amount to pay (display only: the server charges its own total).
  private showCardTotal(): void {
    const price = this.price();
    const digits = this.currencyDigits();
    if (price && digits !== undefined) {
      this.elements?.update({
        amount: minorUnits(price.amount, digits),
        currency: price.currency.toLowerCase(),
      });
    }
  }

  // One payment attempt per key, kept in this browser until its outcome is final: a retry or a reload resumes it and
  // never pays twice (F-24); a new one after a decline (F-20). The method goes with it: one key, one request.
  private attemptKey(): string {
    const stored = this.storedAttempt();
    if (stored && stored.token === this.paymentMethod.value) {
      return stored.key;
    }
    const key = crypto.randomUUID();
    this.store(
      `booking:${this.orderId}:payment`,
      JSON.stringify({ key, token: this.paymentMethod.value }),
    );
    return key;
  }

  private storedAttempt(): { key: string; token: string } | null {
    try {
      const value = JSON.parse(
        sessionStorage.getItem(`booking:${this.orderId}:payment`) ?? 'null',
      ) as {
        key?: unknown;
        token?: unknown;
      } | null;
      return typeof value?.key === 'string' && typeof value.token === 'string'
        ? { key: value.key, token: value.token }
        : null;
    } catch {
      return null;
    }
  }

  private endAttempt(): void {
    this.promoLocked.set(false);
    try {
      sessionStorage.removeItem(`booking:${this.orderId}:payment`);
    } catch {
      // storage unavailable: nothing was kept
    }
  }

  private store(name: string, value: string): void {
    try {
      sessionStorage.setItem(name, value);
    } catch {
      // storage unavailable: kept for this page only (a reload starts a new attempt, which the server holds back)
    }
  }

  private async checkout(key: string, attempt: number, challenged = false): Promise<void> {
    this.paying.set(true); // until act() ends
    // 200 with the outcome, or 202 while it is being settled: the same body either way.
    const result: CheckoutResponse = await this.api.invoke(checkoutOrder, {
      orderId: this.orderId,
      'Idempotency-Key': key,
      body: { paymentMethodToken: this.paymentMethod.value },
    });
    if (result.order) {
      this.showAnswer(result.order);
      if (result.order.status === 'Confirmed' || result.order.status === 'PartiallyConfirmed') {
        void this.readBookedTravellers();
      }
    }
    this.promoLocked.set(true); // until this attempt is over (endAttempt)
    switch (result.outcome) {
      case 'Booked':
        this.endAttempt();
        this.celebrate.set(true);
        this.message.set(null);
        return;
      case 'BookingPending':
        this.endAttempt();
        this.message.set({
          tone: 'info',
          text: `We are confirming your booking with the ${this.supplier()}. This page updates by itself.`,
        });
        await this.pollOrder();
        return;
      case 'PaymentPending':
        // Not known yet: the same key, later (never a second payment).
        if (attempt + 1 < pollAttempts && !this.destroyed()) {
          this.message.set({ tone: 'info', text: 'We are confirming your payment…' });
          await delay(pollEvery);
          await this.checkout(key, attempt + 1, challenged); // a challenge is offered once, never again by polling
        } else {
          this.message.set({
            tone: 'info',
            text: 'Your payment is still being confirmed. Check this booking again in a few minutes.',
          });
        }
        return;
      case 'BookingFailed':
        this.endAttempt();
        this.message.set({
          tone: 'error',
          text: `The ${this.supplier()} could not book this ${this.product()}. You have not been charged, and the amount held on your card is being released.`,
        });
        return;
      case 'Declined':
      case 'PaymentFailed':
        this.endAttempt(); // another attempt is a new payment
        this.message.set({
          tone: 'error',
          text: 'Your payment did not go through, and nothing was charged. Try another payment method.',
        });
        return;
      case 'ActionRequired':
        // The same attempt continues after the bank's check (the same key): never "try another card", which the
        // server holds back while this attempt is live. With card entry, the customer completes the check with
        // Stripe, and the same request is repeated once: the server learns the result from Stripe, never from us.
        if (!challenged && result.customerAction && this.entry()?.mode === 'Card') {
          const stripe = await this.stripeFor();
          if (stripe) {
            this.message.set({ tone: 'info', text: 'Your bank asks you to confirm this payment…' });
            // Whatever the check's result, the same request once more: the server asks Stripe and answers (declined,
            // booked, or a check still to complete), never the browser.
            this.paying.set(false); // the bank's own window is on top now
            await stripe.handleNextAction({ clientSecret: result.customerAction });
            await this.checkout(key, attempt + 1, true);
            return;
          }
        }
        this.message.set({
          tone: 'error',
          text: 'Your bank asks for an extra check that this page cannot complete yet. Nothing has been charged. Please contact support.',
        });
        return;
      default:
        this.endAttempt();
        this.message.set({
          tone: 'error',
          text: 'We could not complete your payment right now. Please contact support.',
        });
    }
  }

  private async pollOrder(): Promise<void> {
    for (let attempt = 0; attempt < pollAttempts && !this.destroyed(); attempt++) {
      await delay(pollEvery);
      const order = await this.api.invoke(getOrder, { orderId: this.orderId });
      this.state.set({ kind: 'ready', order });
      if (order.status === 'Confirmed' || order.status === 'PartiallyConfirmed') {
        void this.readBookedTravellers();
      }
      if (order.status !== 'Pending') {
        this.message.set(null);
        return;
      }
    }
    this.message.set({
      tone: 'info',
      text: `The ${this.supplier()} has not confirmed yet. We will email you, and this booking shows the result.`,
    });
  }

  private async act(action: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    try {
      await action();
    } catch (error) {
      try {
        this.message.set({ tone: 'error', text: await this.describe(error) });
      } catch {
        this.message.set({ tone: 'error', text: 'Something went wrong. Please try again.' });
      }
    } finally {
      this.busy.set(false);
      this.paying.set(false);
    }
  }

  private async describe(error: unknown): Promise<string> {
    if (!(error instanceof HttpErrorResponse)) {
      return 'Something went wrong. Please try again.';
    }
    if (error.status === 401) {
      this.session.markSignedOut();
      this.state.set({ kind: 'signed-out' });
      return 'Your session has ended. Sign in again to continue.';
    }
    const problem = problemBody<ProblemDetails>(error);
    switch (problem?.type) {
      case 'price-changed':
        this.endAttempt();
        return await this.checkPrice();
      case 'offer-expired':
      case 'sold-out':
      case 'not-bookable':
      case 'departure-too-soon':
      case 'return-too-soon':
        this.endAttempt();
        this.searchAgain.set(true);
        return `${problem.title ?? `This ${this.product()} is no longer available.`} Your card has not been charged.`;
      case 'order-not-bookable':
        // The hold is being released: this attempt is over, and nothing is retried.
        this.endAttempt();
        await this.reload();
        return problem.title ?? 'This booking cannot go ahead. You have not been charged.';
      case 'promo-discount-changed':
        return await this.newTotal();
      case 'payment-in-progress':
        this.promoLocked.set(true);
        return 'A previous payment for this booking is still being processed. Check back in a few minutes; you will not be charged twice.';
      case 'order-not-payable':
        this.endAttempt();
        await this.reload();
        return 'This booking can no longer be paid for.';
      case 'invalid-payment-method':
        this.endAttempt();
        return problem.title ?? 'This payment method cannot be used.';
      case 'payment-not-available':
        // The provider cannot charge this exact amount: Pay is withdrawn, so nothing (no revalidation) is sent again.
        this.endAttempt();
        this.refusedPrice.set(this.price());
        return (
          problem.title ?? 'We cannot take payment in this currency yet. You have not been charged.'
        );
      case 'idempotency-conflict':
        this.endAttempt();
        return 'This payment changed while it was being sent. Please pay again.';
      default:
        return problem?.title ?? 'Something went wrong. Please try again.';
    }
  }

  // The airline's price changed since the order: ask for it again, and show the new one to accept (F-01).
  private async checkPrice(): Promise<string> {
    const item = this.item();
    if (!item) {
      return 'The price changed. Your card has not been charged.';
    }
    try {
      const confirmed = await this.api.invoke(revalidateSelectedFlightOffer, {
        selectedOfferId: item.selectedOfferId,
      });
      this.confirmedPrice.set(confirmed.totalPrice);
      this.confirmedFee.set(confirmed.serviceFee);
      return this.promoCode()
        ? `The price is now ${formatMoney(confirmed.totalPrice)} before your promo code. Your card has not been charged.`
        : `The price is now ${formatMoney(confirmed.totalPrice)}. Your card has not been charged; you can pay the new price.`;
    } catch (error) {
      const problem = problemBody<SelectedOfferProblemResponse>(error);
      if (problem?.type === 'price-changed' && problem.priceQuoteId && problem.newTotalPrice) {
        this.priceChange.set({
          quoteId: problem.priceQuoteId,
          previous: problem.previousTotalPrice ?? null,
          next: problem.newTotalPrice,
          previousFee: problem.previousServiceFee ?? null,
          nextFee: problem.newServiceFee ?? null,
        });
        return 'The price has changed. Your card has not been charged.';
      }
      this.searchAgain.set(true);
      return `This ${this.product()} is no longer available at that price. Your card has not been charged. Please search again.`;
    }
  }

  // F-149: the total with the promo code is another one now. The order has it: shown, and paid only when the customer pays again.
  private async newTotal(): Promise<string> {
    const code = this.promoCode();
    this.endAttempt();
    await this.reload();
    this.confirmedPrice.set(null);
    this.confirmedFee.set(null);
    this.showCardTotal();
    const price = this.price();
    const total = price ? ` Your total is now ${formatMoney(price)}.` : '';
    return `${
      this.promoCode()
        ? 'The price with your promo code changed.'
        : `Promo code ${code} no longer applies to this booking.`
    }${total} Your card has not been charged.`;
  }

  /** Who the extras are for (the names just entered), on which flights, and what the supplier offers. */
  private openAddOns(): void {
    const item = this.item();
    if (item?.flight) {
      this.addOns.open(
        item.selectedOfferId,
        item.flight.legs,
        this.travellers.controls.map((traveller, index) => ({
          name: this.travellerName(traveller) || `Traveller ${index + 1}`,
          type: traveller.controls.type.value,
        })),
      );
    }
  }

  private goTo(step: Step, toTrip = false): void {
    if (step === 'addons') {
      this.openAddOns();
    }
    this.step.set(step);
    if (step !== 'payment') {
      this.cardMount?.destroy(); // its container leaves the page; mounted again on the payment step
      this.cardMount = null;
    }
    afterNextRender(
      () => {
        const heading = (toTrip ? this.tripHeading() : this.stepHeading())?.nativeElement;
        heading?.focus({ preventScroll: true });
        heading?.scrollIntoView?.({ block: 'start' }); // clear of the steps (its scroll margin)
        if (step === 'payment') {
          void this.mountCard();
        }
      },
      { injector: this.injector },
    );
  }

  private async stripeFor(): Promise<StripeJs | null> {
    const key = this.entry()?.publishableKey;
    try {
      this.stripe ??= key ? await this.stripeJs(key) : null;
    } catch {
      this.stripe = null;
    }
    return this.stripe;
  }

  /** "Cancel, see refund": to the cancellation part, with the estimate of what would come back. */
  protected toCancellation(): void {
    const heading = this.document.getElementById('cancellation-heading');
    heading?.setAttribute('tabindex', '-1');
    heading?.scrollIntoView?.({ block: 'center' });
    heading?.focus({ preventScroll: true });
    const state = this.state();
    if (state.kind === 'ready' && state.order.cancellationRequest?.status !== 'Open') {
      void this.seeQuote();
    }
  }

  /** Back on this page or tab: what our team changed meanwhile (a cancellation, a refund) shows without a reload. */
  private async refreshBooked(): Promise<void> {
    const state = this.state();
    if (this.document.visibilityState !== 'visible' || state.kind !== 'ready' || this.busy()) {
      return;
    }
    if (['AwaitingPayment', 'Pending'].includes(state.order.status)) {
      return; // the payment and its polling look after these
    }
    const order = await this.api.invoke(getOrder, { orderId: this.orderId }).catch(() => null);
    if (order && !this.busy() && this.state().kind === 'ready') {
      this.state.set({ kind: 'ready', order });
    }
  }

  private async load(): Promise<void> {
    await this.session.load();
    if (!this.session.signedIn()) {
      this.state.set({
        kind: this.session.state().kind === 'unavailable' ? 'error' : 'signed-out',
      });
      return;
    }
    try {
      const order = await this.api.invoke(getOrder, { orderId: this.orderId });
      // The form is built before the page shows it: its controls are not signals (OnPush renders on the state).
      if (order.status === 'AwaitingPayment') {
        this.buildTravellers(order, await this.savedTravellers());
      }
      this.state.set({ kind: 'ready', order });
      if (order.status === 'AwaitingPayment') {
        void this.readAccount();
      }
      if (order.status === 'Confirmed' || order.status === 'PartiallyConfirmed') {
        void this.readBookedTravellers();
      }
      if (order.status === 'Pending') {
        void this.pollOrder().catch(() =>
          this.message.set({ tone: 'info', text: 'Reload this page to see the latest status.' }),
        );
      } else if (order.status === 'AwaitingPayment' && this.storedAttempt()) {
        await this.resume(); // a reload during a payment: continue it, never a second one
      } else {
        this.endAttempt();
      }
    } catch (error) {
      this.state.set(
        error instanceof HttpErrorResponse && error.status === 404
          ? { kind: 'not-found' }
          : error instanceof HttpErrorResponse && error.status === 401
            ? { kind: 'signed-out' }
            : { kind: 'error' },
      );
    }
  }

  private async resume(): Promise<void> {
    const stored = this.storedAttempt();
    if (!stored) {
      return;
    }
    await this.loadEntry();
    this.paymentMethod.setValue(stored.token);
    this.goTo('payment');
    this.message.set({ tone: 'info', text: 'We are checking your earlier payment…' });
    await this.act(() => this.checkout(stored.key, 0));
  }

  // The checkout and promo answers leave out what was booked (the order page's own read has it): keep what is on screen,
  // so the flights or the stay never disappear at payment or on the confirmation.
  private showAnswer(order: OrderResponse): void {
    const before = this.state();
    const known = before.kind === 'ready' ? before.order.items : [];
    this.state.set({
      kind: 'ready',
      order: {
        ...order,
        items: order.items.map((item) => {
          const shown = known.find((k) => k.itemId === item.itemId);
          return {
            ...item,
            flight: item.flight ?? shown?.flight ?? null,
            hotel: item.hotel ?? shown?.hotel ?? null,
          };
        }),
      },
    });
  }

  private async reload(): Promise<void> {
    this.state.set({
      kind: 'ready',
      order: await this.api.invoke(getOrder, { orderId: this.orderId }),
    });
  }

  private async loadEntry(): Promise<void> {
    const entry = await this.api.invoke(getPaymentEntry);
    this.entry.set(entry);
    if (entry.testMethods.length > 0 && !this.paymentMethod.value) {
      this.paymentMethod.setValue(entry.testMethods[0].token);
    }
  }

  // The names on a made booking (the customer's own): shown with what was booked. Not shown when they cannot be read.
  private async readBookedTravellers(): Promise<void> {
    try {
      const saved = await this.api.invoke(getOrderTravellers, { orderId: this.orderId });
      if (this.session.state().kind === 'signed-out') {
        return; // signed out meanwhile: the names never come back into the page (BUG-003)
      }
      this.bookedTravellers.set(
        [...saved.travellers]
          .sort((a, b) => a.position - b.position)
          .map((t) => [t.givenNames, t.surname].filter(Boolean).join(' '))
          .filter((name) => name.length > 0),
      );
    } catch {
      this.bookedTravellers.set([]);
    }
  }

  /**
   * The account's helpers for the travellers step, read once (CUS-21, CUS-22): the profile's contact details fill the
   * contact fields only where they are still empty, and the saved travellers feed the picker. Either one failing, empty
   * or refused (401) is simply skipped: the form completes as without an account (F-136).
   */
  private async readAccount(): Promise<void> {
    const [profile, saved] = await Promise.allSettled([
      this.api.invoke(getCustomerProfile),
      this.api.invoke(listSavedTravellers),
    ]);
    if (this.session.state().kind === 'signed-out' || !this.payable()) {
      return; // signed out or paid meanwhile: nothing comes back into the page
    }
    if (profile.status === 'fulfilled') {
      const email = this.contact.controls.email;
      const phoneControl = this.contact.controls.phone;
      if (!email.value && profile.value.contactEmail) {
        email.setValue(profile.value.contactEmail);
      }
      if (!phoneControl.value && profile.value.contactPhone) {
        phoneControl.setValue(profile.value.contactPhone);
      }
    }
    // Always a new list, so the page also shows what the profile filled in above.
    this.savedProfiles.set(saved.status === 'fulfilled' ? [...(saved.value.travellers ?? [])] : []);
  }

  // Asked only when this browser saved them before (a per-viewer convenience): a new booking has none, and asking
  // would be a failed request on every new booking.
  private async savedTravellers(): Promise<OrderTravellersResponse | null> {
    if (!this.remembered()) {
      return null;
    }
    try {
      return await this.api.invoke(getOrderTravellers, { orderId: this.orderId });
    } catch {
      return null;
    }
  }

  // The product shown for this order before (a per-viewer convenience): only which search to go back to.
  private lastSeenProduct(): string | null {
    try {
      return sessionStorage.getItem(`booking:${this.orderId}:product`);
    } catch {
      return null; // storage unavailable (or no browser): the flight search, as before
    }
  }

  private remembered(): boolean {
    try {
      return sessionStorage.getItem(`booking:${this.orderId}:travellers`) === '1';
    } catch {
      return false; // storage unavailable: start empty
    }
  }

  private remember(): void {
    try {
      sessionStorage.setItem(`booking:${this.orderId}:travellers`, '1');
    } catch {
      // storage unavailable: the form simply starts empty next time
    }
  }

  private buildTravellers(order: OrderResponse, saved: OrderTravellersResponse | null): void {
    const needed = order.items[0]?.travellers;
    if (!needed) {
      return;
    }
    const documents = needed.documentsRequired;
    const passports = documents || order.items[0].product !== 'Hotel';
    const types: TravellerType[] = [
      ...Array<TravellerType>(needed.adults).fill('Adult'),
      ...Array<TravellerType>(needed.children).fill('Child'),
      ...Array<TravellerType>(needed.infants).fill('Infant'),
    ];
    this.travellers.clear();
    this.picks.set(types.map(() => null));
    types.forEach((type, position) => {
      const known = saved?.travellers.find((t) => t.position === position && t.type === type);
      this.travellers.push(
        new FormGroup(
          {
            type: new FormControl<TravellerType>(type, { nonNullable: true }),
            givenNames: new FormControl(known?.givenNames ?? '', {
              nonNullable: true,
              validators: [Validators.required, Validators.pattern(latinName)],
            }),
            surname: new FormControl(known?.surname ?? '', {
              nonNullable: true,
              validators: [Validators.required, Validators.pattern(latinName)],
            }),
            dateOfBirth: new FormControl(known?.dateOfBirth ?? '', {
              nonNullable: true,
              validators: [Validators.required, ageForType(type, ageOnDate(order))],
            }),
            gender: new FormControl<TravellerGenderType>(
              (known?.gender as TravellerGenderType) ?? null,
              { validators: [Validators.required] },
            ),
            documentType: new FormControl<TravelDocumentKind>('Passport', {
              nonNullable: true,
            }),
            documentNumber: new FormControl('', {
              nonNullable: true,
              validators: passports
                ? [
                    Validators.required,
                    Validators.maxLength(20),
                    Validators.pattern(/^[A-Za-z0-9]+$/),
                  ]
                : [],
            }),
            issuingCountry: new FormControl('', {
              nonNullable: true,
              validators: documents ? [Validators.required, Validators.pattern(country)] : [],
            }),
            nationality: new FormControl('', {
              nonNullable: true,
              validators: passports ? [Validators.required, Validators.pattern(country)] : [],
            }),
            expiryDate: new FormControl('', {
              nonNullable: true,
              validators: passports ? [Validators.required, validUntil(ageOnDate(order))] : [],
            }),
            frequentFlyerAirline: new FormControl(known?.frequentFlyer?.airline ?? '', {
              nonNullable: true,
              validators: [Validators.pattern(airlineCode)],
            }),
            frequentFlyerNumber: new FormControl(known?.frequentFlyer?.number ?? '', {
              nonNullable: true,
              validators: [Validators.pattern(memberNumber)],
            }),
          },
          { validators: [completeFrequentFlyer] },
        ) as Traveller,
      );
    });
    if (saved?.contact) {
      this.contact.patchValue({
        email: saved.contact.email ?? '',
        phone: saved.contact.phone ?? null,
      });
    }
    if (saved?.invoice) {
      this.invoice.patchValue({ ...saved.invoice, region: saved.invoice.region ?? '' });
      this.invoiceWanted.setValue(true);
    }
  }
}

/** A line printed on the invoice: something in it, and no longer than the server takes. */
function required(maxLength: number): FormControl<string> {
  return new FormControl('', {
    nonNullable: true,
    validators: [
      Validators.required,
      Validators.pattern(notBlank),
      Validators.maxLength(maxLength),
    ],
  });
}

/** Sent only when given: without it, any number saved before is removed. */
function frequentFlyer(airline: string, number: string): { frequentFlyer?: FrequentFlyerRequest } {
  return airline && number
    ? { frequentFlyer: { airline: airline.toUpperCase(), number: number.toUpperCase() } }
    : {};
}

function count(number: number, one: string, many: string): string {
  return number ? `${number} ${number === 1 ? one : many}` : '';
}

function delay(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

/**
 * The date the server counts every traveller's age on: the order's last travel date, the latest of its items' (as the
 * server's traveller needs take it), not the first item's. Dates are yyyy-MM-dd, so the latest sorts last.
 */
function ageOnDate(order: OrderResponse): string | null {
  return order.items.reduce<string | null>((latest, item) => {
    const ageOn = item.travellers?.ageOn ?? null;
    return ageOn && (!latest || ageOn > latest) ? ageOn : latest;
  }, null);
}

/** A travel document must be valid to the last travel date, as the server checks it. Dates are yyyy-MM-dd. */
export function validUntil(lastDay: string | null): ValidatorFn {
  return (control: AbstractControl<string>): ValidationErrors | null =>
    lastDay && control.value && control.value < lastDay ? { expired: true } : null;
}

/**
 * Full years from a date of birth to another date, counted as the server counts them (DateOnly.AddYears): a 29 February
 * birthday falls on 28 February in a year without one. Both are yyyy-MM-dd.
 */
function ageAt(birth: string, on: string): number {
  const [by, bm, bd] = birth.split('-').map(Number);
  const [ry, rm, rd] = on.split('-').map(Number);
  const leapYear = (ry % 4 === 0 && ry % 100 !== 0) || ry % 400 === 0;
  const birthday = bm === 2 && bd === 29 && !leapYear ? 28 : bd;
  return ry - by - (rm < bm || (rm === bm && rd < birthday) ? 1 : 0);
}

/**
 * QA BUG-005: a date of birth that does not fit the traveller's type on the date ages are counted on (infants under 2,
 * children 2 to 11, adults 12 and over), flagged on that traveller before anything is sent. The server checks again.
 */
export function ageForType(type: TravellerType, ageOn: string | null): ValidatorFn {
  return (control: AbstractControl<string>): ValidationErrors | null => {
    const birth = control.value;
    if (!ageOn || !birth || !/^\d{4}-\d{2}-\d{2}$/.test(birth)) {
      return null;
    }
    const age = ageAt(birth, ageOn);
    const fits =
      type === 'Infant' ? age >= 0 && age < 2 : type === 'Child' ? age >= 2 && age < 12 : age >= 12;
    return fits ? null : { ageForType: true };
  };
}
