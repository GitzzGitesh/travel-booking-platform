import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { contactChannels } from '../site-footer/contact-channels';
import { PageBand } from '../ui/page-band';

/**
 * Help and support (CUS-24), prerendered. Only what is already true in the product: how to reach us (the footer's
 * channels, contact-channels.ts), where a booking and its references are, how a cancellation is asked for (Q22), and
 * which bookings are not taken online (Q13). No opening hours, phone line or response times are promised.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, PageBand],
  selector: 'app-help-page',
  templateUrl: './help-page.html',
  styleUrls: ['../ui/support-page.css', './help-page.css'],
})
export class HelpPage {
  protected readonly contact = contactChannels;
}
