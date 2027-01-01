import { nextSteps } from './next-steps';

describe('nextSteps', () => {
  it('Confirmed_flight_gives_generic_check_in_advice', () => {
    const steps = nextSteps('Confirmed', 'Flight')!.steps.join(' ');

    expect(steps).toContain('e-ticket numbers');
    expect(steps).toContain('Check in with the airline');
    expect(steps).not.toContain('hotel');
  });

  it('Confirmed_flight_does_not_refer_to_a_document_the_customer_may_not_have_entered', () => {
    // documentsRequired = false asks for no document, so the advice is about carrying one, not the one entered.
    const steps = nextSteps('Confirmed', 'Flight')!.steps.join(' ');

    expect(steps).toContain('Take a valid passport or identity document for each traveller');
    expect(steps).not.toContain('you entered');
  });

  it('Confirmed_hotel_tells_what_to_give_at_check_in_and_that_cancelling_is_a_request', () => {
    const steps = nextSteps('Confirmed', 'Hotel')!.steps.join(' ');

    expect(steps).toContain('give the hotel your booking reference');
    expect(steps).toContain('To cancel your stay, ask us on this page');
    expect(steps).not.toContain('change'); // there is no self-service change
    expect(steps).not.toContain('airline');
  });

  it('PartiallyConfirmed_says_only_the_confirmed_part_is_charged_and_the_rest_released_or_refunded', () => {
    for (const [product, supplier] of [
      ['Flight', 'airline'],
      ['Hotel', 'hotel'],
    ]) {
      const steps = nextSteps('PartiallyConfirmed', product)!.steps;

      expect(steps[0]).toContain(`charged only for what the ${supplier} confirmed`);
      // True both for a released hold and for a cancelled item that was already captured (Confirmed + Cancelled).
      expect(steps[0]).toContain('released or refunded');
      expect(steps.length).toBeGreaterThan(1); // and then what to do with the confirmed part
    }
  });

  it('Pending_makes_no_claim_about_who_confirmed_and_no_live_update_promise', () => {
    // Pending also covers a booked flight waiting for tickets and an order in manual review (maybe never charged).
    for (const product of ['Flight', 'Hotel']) {
      const steps = nextSteps('Pending', product)!.steps.join(' ');

      expect(steps).toContain('charged only once your booking is complete');
      expect(steps).not.toMatch(/confirm/i);
      expect(steps).not.toContain('updates by itself');
    }
  });

  it('Failed_and_Abandoned_say_nothing_was_charged', () => {
    for (const status of ['Failed', 'Abandoned']) {
      expect(nextSteps(status, 'Flight')!.steps.join(' ')).toContain('Nothing was charged');
      expect(nextSteps(status, 'Flight')!.steps.join(' ')).toContain('another flight');
      expect(nextSteps(status, 'Hotel')!.steps.join(' ')).toContain('another stay');
    }
  });

  it('Cancelled_points_to_the_refund_on_the_page', () => {
    for (const product of ['Flight', 'Hotel']) {
      expect(nextSteps('Cancelled', product)!.steps.join(' ')).toContain('If a refund is due');
    }
  });

  it('Awaiting_payment_and_unknown_statuses_show_no_card', () => {
    expect(nextSteps('AwaitingPayment', 'Flight')).toBeNull();
    expect(nextSteps('SomethingNew', 'Hotel')).toBeNull();
  });
});
