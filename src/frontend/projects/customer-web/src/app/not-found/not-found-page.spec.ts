import { RESPONSE_INIT } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { NotFoundPage } from './not-found-page';

describe('NotFoundPage', () => {
  async function open(url: string): Promise<HTMLElement> {
    TestBed.configureTestingModule({
      providers: [provideRouter([{ path: '**', component: NotFoundPage }])],
    });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    return harness.routeNativeElement!;
  }

  it('Does_not_echo_the_url', async () => {
    const element = await open('/no-such-page-x7q?name=%3Cscript%3E');

    expect(TestBed.inject(Router).url).toContain('no-such-page-x7q');
    expect(element.textContent).not.toContain('no-such-page-x7q');
    expect(element.innerHTML).not.toContain('script');
    expect(element.querySelector('h1')?.textContent).toBe("We can't find that page");
  });

  it('Links_to_search_trips_help', async () => {
    const element = await open('/missing');

    const links = [...element.querySelectorAll('nav[aria-label="Where to go next"] a')].map((a) => [
      a.textContent?.trim(),
      a.getAttribute('href'),
    ]);
    expect(links).toEqual([
      ['Search flights›', '/'],
      ['Search hotels›', '/hotels'],
      ['Manage your bookings›', '/trips'],
      ['Help and support›', '/help'],
    ]);
  });

  it('Sets_404_and_no_store_in_a_server_render', () => {
    const response = { status: 200, headers: new Headers() };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: RESPONSE_INIT, useValue: response }],
    });

    TestBed.createComponent(NotFoundPage);

    expect(response.status).toBe(404);
    expect(response.headers.get('Cache-Control')).toBe('no-store');
  });
});
