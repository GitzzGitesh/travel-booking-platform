import { TestBed } from '@angular/core/testing';
import type { FlightOfferResponse } from '@travel-booking/api-client';
import { installDialogShim } from '../ui/dialog.testing';
import { FareDialog } from './fare-dialog';

const option = (offerId: string, family: string, amount: string) => ({
  offerId,
  totalPrice: { amount, currency: 'TND' },
  serviceFee: { amount: '0', currency: 'TND' },
  expiresAt: '2027-01-15T09:30:00+00:00',
  fare: {
    family,
    priceBreakdown: null,
    validatingCarrier: null,
    baggage: null,
    refund: 'NotStated',
    change: 'NotStated',
    ticketingDeadline: null,
  },
});

describe('FareDialog', () => {
  it('compares the fares, opens on the price that was shown and answers with the fare chosen', async () => {
    installDialogShim();
    const fixture = TestBed.createComponent(FareDialog);
    const element = fixture.nativeElement as HTMLElement;
    const chosen: string[] = [];
    fixture.componentInstance.choose.subscribe((id) => chosen.push(id));
    await fixture.whenStable();

    const options = [
      option('s', 'Saver', '146.000'),
      option('f', 'Flexi', '181.000'),
      option('p', 'Refundable Plus', '226.000'),
    ];
    const at = { departureLocal: '2027-02-14T07:05:00', arrivalLocal: '2027-02-14T09:20:00' };
    const offer = {
      ...options[0],
      fareOptions: options,
      slices: [{ durationMinutes: 135, segments: [{ origin: 'TUN', destination: 'CDG', ...at }] }],
    } as unknown as FlightOfferResponse;
    fixture.componentInstance.open(offer, 's');
    await fixture.whenStable();

    const text = (selector: string) =>
      element.querySelector(selector)!.textContent!.replace(/\s+/g, ' ').trim();
    const fares = [...element.querySelectorAll<HTMLInputElement>('input[type="radio"]')];
    expect(fares.map((f) => f.checked)).toEqual([true, false, false]); // never a dearer one
    expect(text('.fare-card.recommended')).toContain('Flexi Recommended');
    expect(text('.sum')).toMatch(/^Saver ?TND 146\.000$/);

    fares[1].checked = true;
    fares[1].dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(text('.sum')).toMatch(/^Flexi ?TND 181\.000$/);

    element.querySelector<HTMLButtonElement>('.foot button')!.click();
    expect(chosen).toEqual(['f']);
    expect(element.querySelector('dialog')!.hasAttribute('open')).toBe(false);
  });
});
