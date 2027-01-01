import { TestBed } from '@angular/core/testing';
import { HoldTimer, clock } from './hold-timer';

describe('HoldTimer', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2027-01-01T12:00:00Z'));
  });
  afterEach(() => vi.useRealTimers());

  it('counts down to the offer’s own expiry, then says the price is no longer held', async () => {
    const fixture = TestBed.createComponent(HoldTimer);
    fixture.componentRef.setInput('since', '2027-01-01T11:50:00Z');
    fixture.componentRef.setInput('until', '2027-01-01T12:01:05Z');
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('[role="timer"]')?.textContent?.trim()).toBe('1:05');

    await vi.advanceTimersByTimeAsync(5000);
    fixture.detectChanges();
    expect(element.textContent).toContain('1:00');

    await vi.advanceTimersByTimeAsync(61_000);
    fixture.detectChanges();
    expect(element.querySelector('[role="timer"]')).toBeNull();
    expect(element.querySelector('[role="status"]')?.textContent).toContain('no longer held');
  });

  it('writes hours only when there are some', () => {
    expect(clock(65)).toBe('1:05');
    expect(clock(3729)).toBe('1:02:09');
  });
});
