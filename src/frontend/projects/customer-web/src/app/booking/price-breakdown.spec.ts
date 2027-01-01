import { TestBed } from '@angular/core/testing';
import { PriceBreakdown, chargesServiceFee } from './price-breakdown';

const xts = (amount: string) => ({ amount, currency: 'XTS' });

describe('PriceBreakdown', () => {
  function render(inputs: Record<string, unknown>): string {
    const fixture = TestBed.createComponent(PriceBreakdown);
    for (const [name, value] of Object.entries(inputs)) {
      fixture.componentRef.setInput(name, value);
    }
    fixture.detectChanges();
    return ((fixture.nativeElement as HTMLElement).textContent ?? '').replace(/\s+/g, ' ');
  }

  it('lists each passenger type with the per-person fare and taxes the server sent, the fee and the total', () => {
    const text = render({
      passengers: [
        { type: 'Adult', count: 2, baseFare: xts('110.00'), taxesAndFees: xts('20.00') },
        { type: 'Infant', count: 1, baseFare: xts('11.00'), taxesAndFees: xts('2.00') },
      ],
      serviceFee: xts('6.00'),
      total: xts('279.00'),
    });

    expect(text).toMatch(/2 adults\s*XTS\s*110\.00 \+ XTS\s*20\.00 taxes each/);
    expect(text).toMatch(/1 infant\s*XTS\s*11\.00 \+ XTS\s*2\.00 taxes(?! each)/);
    expect(text).toMatch(/Service fee\s*XTS\s*6\.00/);
    expect(text).toMatch(/Total\s*XTS\s*279\.00/);
  });

  it('shows a promo code’s discount as an amount taken off, and no line without one', () => {
    const inputs = { fareTotal: xts('117.00'), serviceFee: xts('5.00') };
    expect(
      render({ ...inputs, discount: xts('12.20'), promoCode: 'SUMMER10', total: xts('109.80') }),
    ).toMatch(/Discount \(SUMMER10\)\s*−XTS\s*12\.20\s*Total\s*XTS\s*109\.80/);
    expect(render({ ...inputs, total: xts('122.00') })).not.toContain('Discount');
  });

  it('shows the fare as one line when there is no per-passenger breakdown', () => {
    const text = render({
      fareTotal: xts('117.00'),
      serviceFee: xts('5.00'),
      total: xts('122.00'),
    });

    expect(text).toMatch(/Fare\s*XTS\s*117\.00/);
    expect(text).toMatch(/Total\s*XTS\s*122\.00/);
  });

  it('hides the service fee line when there is no fee', () => {
    const text = render({
      fareTotal: xts('122.00'),
      serviceFee: xts('0.0000'),
      total: xts('122.00'),
    });

    expect(text).not.toContain('Service fee');
    expect(text).toMatch(/Total\s*XTS\s*122\.00/);
  });

  it('never computes an amount: the total is the server total even when the lines would not add up', () => {
    const text = render({
      fareTotal: xts('100.00'),
      serviceFee: xts('5.00'),
      total: xts('999.00'),
    });

    expect(text).toMatch(/Total\s*XTS\s*999\.00/);
    expect(text).not.toContain('105');
  });

  it('labels the list for assistive technology', () => {
    const fixture = TestBed.createComponent(PriceBreakdown);
    fixture.componentRef.setInput('total', xts('1.00'));
    fixture.componentRef.setInput('label', 'What you pay');
    fixture.detectChanges();

    const list = (fixture.nativeElement as HTMLElement).querySelector('dl');
    expect(list?.getAttribute('aria-label')).toBe('What you pay');
  });

  it('counts a fee only when it is more than zero', () => {
    expect(chargesServiceFee(xts('0'))).toBe(false);
    expect(chargesServiceFee(xts('0.000'))).toBe(false);
    expect(chargesServiceFee(null)).toBe(false);
    expect(chargesServiceFee(undefined)).toBe(false);
    expect(chargesServiceFee(xts('0.001'))).toBe(true);
  });
});
