import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { Meta } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { contactChannels } from '../site-footer/contact-channels';
import { legalPageFor } from './legal-pages';
import { PageBand } from '../ui/page-band';

/** The cookies this site sets (ADR 0028), for counsel's review: a technical list, not the cookie policy. */
const technicalCookies = [
  {
    name: '__Host-tb-customer',
    purpose: 'Keeps you signed in. It holds no password or token and cannot be read by scripts.',
    lifetime:
      'Until you sign out or close the browser; it ends after 60 minutes without use, and after 12 hours at most.',
  },
  {
    name: 'tb-customer-hint',
    purpose: 'Tells the site that you may be signed in, so it asks for your session only then.',
    lifetime: 'Until you sign out or close the browser.',
  },
  {
    name: '.AspNetCore.Correlation.* and .AspNetCore.OpenIdConnect.Nonce.*',
    purpose: 'Protect the sign-in itself against forgery.',
    lifetime: 'Only while you sign in; removed when the sign-in completes.',
  },
] as const;

/**
 * A legal page shell (CUS-23): one of the four known slugs (`legal/:page`, legal-pages.ts), prerendered. Until counsel
 * supplies the approved text (Q25) it shows a draft notice, the topics the page will cover and the facts already true,
 * and it asks search engines not to index it (robots noindex, removed when the page is left).
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, PageBand],
  selector: 'app-legal-page',
  templateUrl: './legal-page.html',
  styleUrls: ['../ui/support-page.css', './legal-page.css'],
})
export class LegalPage {
  private readonly route = inject(ActivatedRoute);

  /** The route's `:page`; only a known slug matches the route. A link to another legal page reuses this component. */
  private readonly slug = toSignal(this.route.paramMap.pipe(map((params) => params.get('page'))), {
    initialValue: this.route.snapshot.paramMap.get('page'),
  });

  protected readonly info = computed(() => legalPageFor(this.slug()));
  protected readonly contact = contactChannels;
  protected readonly cookies = technicalCookies;

  constructor() {
    // A draft must not be indexed. Meta works in the server render and the browser alike.
    const meta = inject(Meta);
    meta.updateTag({ name: 'robots', content: 'noindex' });
    inject(DestroyRef).onDestroy(() => meta.removeTag('name="robots"'));
  }
}
