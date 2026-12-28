import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { contactChannels } from '../site-footer/contact-channels';
import { SiteFooter } from '../site-footer/site-footer';
import { HelpPage } from './help-page';

describe('HelpPage', () => {
  it('Uses_the_footer_contact_channels', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    const help = TestBed.createComponent(HelpPage);
    const footer = TestBed.createComponent(SiteFooter);
    await help.whenStable();
    await footer.whenStable();

    const contactHrefs = (root: HTMLElement): string[] =>
      [...root.querySelectorAll('a')]
        .map((a) => a.getAttribute('href') ?? '')
        .filter((href) => href.startsWith('mailto:') || href.startsWith('https://wa.me/'));
    const expected = [
      `mailto:${contactChannels.email}`,
      ...contactChannels.whatsApp.map((number) => number.href),
    ];

    expect(contactHrefs(help.nativeElement)).toEqual(expected);
    for (const href of expected) {
      expect(contactHrefs(footer.nativeElement)).toContain(href);
    }
    expect(
      (help.nativeElement as HTMLElement).querySelector(
        `a[href="${contactChannels.contactPage.href}"]`,
      ),
    ).not.toBeNull();
    expect((help.nativeElement as HTMLElement).querySelector('a[href="/trips"]')).not.toBeNull();
  });
});
