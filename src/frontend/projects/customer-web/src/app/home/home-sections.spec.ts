import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HomeSections } from './home-sections';

describe('HomeSections', () => {
  let element: HTMLElement;
  let settle: () => Promise<unknown>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [HomeSections],
      providers: [provideRouter([])],
    }).compileComponents();
    const fixture = TestBed.createComponent(HomeSections);
    element = fixture.nativeElement as HTMLElement;
    settle = () => fixture.whenStable();
    await settle();
  });

  const text = (node: Element): string => node.textContent!.replace(/\s+/g, ' ').trim();
  const filter = (label: string): HTMLButtonElement =>
    [...element.querySelectorAll<HTMLButtonElement>('.filters button')].find(
      (b) => text(b) === label,
    )!;
  const offerTitles = (): string[] => [...element.querySelectorAll('.offer h3')].map(text);

  it('filters the offers, showing which filter is on', async () => {
    expect(filter('All offers').getAttribute('aria-pressed')).toBe('true');
    expect(offerTitles()).toHaveLength(4);

    filter('Hotels').click();
    await settle();
    expect(filter('Hotels').getAttribute('aria-pressed')).toBe('true');
    expect(filter('All offers').getAttribute('aria-pressed')).toBe('false');
    expect(offerTitles()).toEqual(['Stays across Tunisia', 'Beach stays by the sea']);

    filter('Flights').click();
    await settle();
    expect(offerTitles()).toEqual(['From Tunis to Europe and the Gulf']);
  });

  it('claims no discounts: no offer shows a price or a percentage', () => {
    expect(element.querySelector('.offers')!.textContent).not.toMatch(/%|\d+\s?(TND|EUR|USD)|€|\$/);
  });

  it('links each route from Tunis to its own page, and each place to a filled-in flight search', () => {
    const board = [...element.querySelectorAll<HTMLAnchorElement>('.board a')];
    expect(board.length).toBeGreaterThan(0);
    expect(board[0].getAttribute('href')).toBe('/flights/tunis-to-paris');
    for (const link of board) {
      expect(link.getAttribute('href')).toMatch(/^\/flights\/tunis-to-[a-z-]+$/);
    }

    const places = [...element.querySelectorAll<HTMLAnchorElement>('.places a')];
    expect(places[0].getAttribute('href')).toBe('/?to=CDG');
  });
});
