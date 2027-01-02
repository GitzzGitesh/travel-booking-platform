import { ChangeDetectionStrategy, Component, effect, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { CustomerSession } from '../customer-session';
import { Icon } from '../ui/icon';
import { Notices } from './notices';

/** The header's bell: how many notices are unread, and the way to them. For a signed-in customer only. */
@Component({
  selector: 'app-notice-bell',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, RouterLink],
  template: `
    <a routerLink="/account/notifications">
      <app-icon name="bell" />
      <span class="visually-hidden"
        >Notifications{{ notices.unread() ? ', ' + notices.unread() + ' unread' : '' }}</span
      >
      @if (notices.unread()) {
        <span class="count" aria-hidden="true">{{
          notices.unread() > 9 ? '9+' : notices.unread()
        }}</span>
      }
    </a>
  `,
  styles: `
    a {
      position: relative;
      display: grid;
      place-items: center;
      width: 44px;
      height: 44px;
      border-radius: 50%;
      color: inherit;
    }
    a:hover {
      background: rgb(242 96 12 / 0.12);
    }
    .count {
      position: absolute;
      inset-block-start: 4px;
      inset-inline-end: 2px;
      min-width: 18px;
      padding-inline: 4px;
      border-radius: 9px;
      background: var(--color-accent-text);
      color: #fff;
      font-size: 0.6875rem;
      font-weight: 700;
      line-height: 18px;
      text-align: center;
    }
  `,
})
export class NoticeBell {
  protected readonly notices = inject(Notices);
  private readonly session = inject(CustomerSession);

  private readonly read = effect(() => {
    if (this.session.signedIn()) {
      void this.notices.load();
    }
  });
}
