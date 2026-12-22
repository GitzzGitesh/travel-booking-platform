import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { SearchHero } from './search-hero';

describe('SearchHero', () => {
  async function render(product: 'flights' | 'hotels'): Promise<HTMLElement> {
    await TestBed.configureTestingModule({
      imports: [SearchHero],
      providers: [provideRouter([])],
    }).compileComponents();
    const fixture = TestBed.createComponent(SearchHero);
    fixture.componentRef.setInput('product', product);
    fixture.componentRef.setInput('heading', 'Search hotels');
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
  }

  const text = (node: Element): string => node.textContent!.replace(/\s+/g, ' ').trim();

  it('links only Flights and Hotels, marking the current one', async () => {
    const element = await render('hotels');
    const nav = element.querySelector('nav[aria-label="Search for"]')!;
    const links = [...nav.querySelectorAll('a')].map((a) => [
      text(a),
      a.getAttribute('href'),
      a.getAttribute('aria-current'),
    ]);

    expect(links).toEqual([
      ['Flights', '/', null],
      ['Hotels', '/hotels', 'page'],
    ]);
    expect(element.querySelector('h1#search-heading')?.textContent).toBe('Search hotels');
  });

  it('shows the products not booked here yet as coming soon, with nothing to click or focus', async () => {
    const element = await render('flights');
    const soon = [...element.querySelectorAll('nav[aria-label="Search for"] li')].filter(
      (li) => !li.querySelector('a'),
    );

    expect(soon.map(text)).toEqual([
      'Villas and homestays Soon',
      'Holiday packages Soon',
      'Visa Soon',
      'Travel insurance Soon',
    ]);
    for (const item of soon) {
      expect(item.querySelector('a, button, [tabindex]')).toBeNull();
    }
  });
});
