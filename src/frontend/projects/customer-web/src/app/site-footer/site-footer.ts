import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  DOCUMENT,
  inject,
  signal,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { legalPages } from '../legal/legal-pages';
import { contactChannels } from './contact-channels';

/**
 * The site footer, as on the Ahlan Trips site (ahlan-trips.com): the logo and motto, the head office's time in Tunis,
 * WhatsApp and back to top; then the company in a few words with its accounts, what to book, the company's own pages
 * (opened on its site), and how to reach the head office; the name in outline at the foot.
 */
@Component({
  selector: 'app-site-footer',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  templateUrl: './site-footer.html',
  styleUrl: './site-footer.css',
})
export class SiteFooter {
  private readonly document = inject(DOCUMENT);

  protected readonly year = new Date().getFullYear();

  /** The time at the head office, in the browser only (a prerendered page would show the build's time). */
  protected readonly tunisTime = signal<string | null>(null);

  protected readonly companyLinks = [
    { name: 'About Ahlan Trips', href: 'https://ahlan-trips.com/about' },
    { name: 'Corporate travel', href: 'https://ahlan-trips.com/corporate-travel' },
    { name: 'Visa assistance', href: 'https://ahlan-trips.com/visa-assistance' },
    contactChannels.contactPage,
  ] as const;

  protected readonly contact = contactChannels;

  /** The legal page shells (CUS-23), drafts until counsel supplies the texts (Q25). */
  protected readonly legalPages = legalPages;

  protected readonly whatsApp = contactChannels.whatsApp;

  protected readonly socialLinks = [
    {
      name: 'Ahlan Trips on LinkedIn',
      href: 'https://www.linkedin.com/company/ahlan-trips/',
      icon: 'M20.45 20.45h-3.55v-5.57c0-1.33-.03-3.04-1.85-3.04-1.85 0-2.14 1.45-2.14 2.94v5.67H9.35V9h3.41v1.56h.05c.48-.9 1.64-1.85 3.37-1.85 3.6 0 4.27 2.37 4.27 5.46v6.28zM5.34 7.43a2.06 2.06 0 1 1 0-4.13 2.06 2.06 0 0 1 0 4.13zm1.78 13.02H3.56V9h3.56v11.45zM22.22 0H1.77C.79 0 0 .77 0 1.73v20.54C0 23.23.79 24 1.77 24h20.45c.98 0 1.78-.77 1.78-1.73V1.73C24 .77 23.2 0 22.22 0z',
    },
    {
      name: 'Ahlan Trips on Instagram',
      href: 'https://www.instagram.com/ahlan.trips/',
      icon: 'M12 2.16c3.2 0 3.58.01 4.85.07 3.25.15 4.77 1.69 4.92 4.92.06 1.27.07 1.65.07 4.85s-.01 3.58-.07 4.85c-.15 3.23-1.66 4.77-4.92 4.92-1.27.06-1.64.07-4.85.07s-3.58-.01-4.85-.07c-3.26-.15-4.77-1.7-4.92-4.92-.06-1.27-.07-1.64-.07-4.85s.01-3.58.07-4.85C2.38 3.92 3.9 2.38 7.15 2.23 8.42 2.17 8.8 2.16 12 2.16zM12 0C8.74 0 8.33.01 7.05.07 2.7.27.27 2.69.07 7.05.01 8.33 0 8.74 0 12s.01 3.67.07 4.95c.2 4.36 2.62 6.78 6.98 6.98 1.28.06 1.69.07 4.95.07s3.67-.01 4.95-.07c4.35-.2 6.78-2.62 6.98-6.98.06-1.28.07-1.69.07-4.95s-.01-3.67-.07-4.95c-.2-4.35-2.62-6.78-6.98-6.98C15.67.01 15.26 0 12 0zm0 5.84a6.16 6.16 0 1 0 0 12.32 6.16 6.16 0 0 0 0-12.32zM12 16a4 4 0 1 1 0-8 4 4 0 0 1 0 8zm6.41-11.85a1.44 1.44 0 1 0 0 2.88 1.44 1.44 0 0 0 0-2.88z',
    },
    {
      name: 'Message Ahlan Trips on WhatsApp',
      href: contactChannels.whatsApp[0].href,
      icon: 'M17.47 14.38c-.3-.15-1.76-.87-2.03-.97-.27-.1-.47-.15-.67.15-.2.3-.77.97-.94 1.16-.17.2-.35.22-.64.08-.3-.15-1.26-.46-2.39-1.48-.88-.79-1.48-1.76-1.65-2.06-.17-.3-.02-.46.13-.6.13-.14.3-.35.45-.52.15-.18.2-.3.3-.5.1-.2.05-.37-.03-.52-.07-.15-.67-1.61-.92-2.2-.24-.58-.49-.5-.67-.51h-.57c-.2 0-.52.07-.8.37-.27.3-1.04 1.02-1.04 2.48s1.07 2.88 1.21 3.07c.15.2 2.1 3.2 5.08 4.49.71.31 1.26.49 1.7.63.71.22 1.36.19 1.87.12.57-.09 1.76-.72 2-1.41.25-.7.25-1.29.18-1.41-.08-.13-.28-.2-.57-.35m-5.42 7.4h-.01a9.87 9.87 0 0 1-5.03-1.38l-.36-.21-3.74.98 1-3.65-.24-.37a9.86 9.86 0 0 1-1.51-5.26c0-5.45 4.44-9.88 9.89-9.88 2.64 0 5.12 1.03 6.99 2.9a9.83 9.83 0 0 1 2.89 6.99c0 5.45-4.44 9.88-9.88 9.88m8.41-18.3A11.82 11.82 0 0 0 12.05 0C5.5 0 .16 5.34.16 11.89c0 2.1.55 4.14 1.59 5.95L.06 24l6.31-1.65a11.88 11.88 0 0 0 5.68 1.45h.01c6.55 0 11.89-5.34 11.89-11.89a11.82 11.82 0 0 0-3.48-8.41z',
    },
  ] as const;

  constructor() {
    const destroyRef = inject(DestroyRef);
    afterNextRender(() => {
      const officeClock = new Intl.DateTimeFormat('en-GB', {
        hour: '2-digit',
        minute: '2-digit',
        timeZone: 'Africa/Tunis',
      });
      const tick = (): void => this.tunisTime.set(officeClock.format(new Date()));
      tick();
      const clock = window.setInterval(tick, 30_000);
      destroyRef.onDestroy(() => window.clearInterval(clock));
    });
  }

  /** Back to the top of the page, with focus on the main content (as the skip link does), so keyboard users go too. */
  protected backToTop(): void {
    const view = this.document.defaultView;
    const smooth = !view?.matchMedia('(prefers-reduced-motion: reduce)').matches;
    view?.scrollTo({ top: 0, behavior: smooth ? 'smooth' : 'auto' });
    this.document.getElementById('main-content')?.focus({ preventScroll: true });
  }
}
