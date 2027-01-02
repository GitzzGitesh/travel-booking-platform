import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  Api,
  deletePriceAlert,
  listPriceAlerts,
  type MoneyResponse,
  type PriceAlertResponse,
} from '@travel-booking/api-client';
import { formatMoney, localDate } from '../flights/flight-format';
import { RouteLine } from '../flights/route-line';
import { localToday } from '../shared/offer-search';
import { EmptyScene } from '../ui/empty-scene';
import { AccountShell } from './account-shell';
import { lowestToday } from './price-alert-button';

interface Watched {
  readonly alert: PriceAlertResponse;
  readonly now: MoneyResponse | 'checking' | 'unknown' | 'past';
}

/** The customer's price alerts (ADR 0062), each compared with today's lowest price when the page opens. */
@Component({
  selector: 'app-price-alerts-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AccountShell, EmptyScene, RouteLine, RouterLink],
  template: `
    <app-account-shell
      heading="Price alerts"
      invitation="Sign in to watch the price of a route."
      [state]="state()"
      (retry)="load()"
    >
      @if (watched().length === 0) {
        <div class="card empty-state arrive">
          <app-empty-scene />
          <p class="quote">No alerts yet.</p>
          <p>Search for a flight, then press “Set a price alert” above the results.</p>
          <a class="btn btn-primary" routerLink="/">Search for a flight</a>
        </div>
      } @else {
        <p class="note">
          We compare prices for one adult each time you open this page. We do not send alert emails
          yet.
        </p>
        <ul class="alerts">
          @for (row of watched(); track row.alert.alertId; let i = $index) {
            @let reached = isReached(row);
            <li class="card arrive" [class.reached]="reached" [style.--i]="i">
              <div class="route">
                <h2>
                  {{ row.alert.origin }}<app-route-line /><span class="visually-hidden"> to </span
                  >{{ row.alert.destination }}
                </h2>
                <p>
                  {{ localDate(row.alert.departureDate)
                  }}{{ row.alert.returnDate ? ' – ' + localDate(row.alert.returnDate) : '' }}
                </p>
              </div>
              <dl>
                <div>
                  <dt class="cap">You wait for</dt>
                  <dd>{{ formatMoney(row.alert.targetPrice) }}</dd>
                </div>
                <div>
                  <dt class="cap">When set</dt>
                  <dd>{{ formatMoney(row.alert.startPrice) }}</dd>
                </div>
                <div aria-live="polite">
                  <dt class="cap">Today</dt>
                  <dd>
                    @switch (row.now) {
                      @case ('checking') {
                        Checking…
                      }
                      @case ('unknown') {
                        Not known
                      }
                      @case ('past') {
                        Date passed
                      }
                      @default {
                        <strong>{{ formatMoney($any(row.now)) }}</strong>
                      }
                    }
                  </dd>
                </div>
              </dl>
              <div class="act">
                <span class="badge" [class.badge-success]="reached">{{
                  reached ? 'Price reached' : row.now === 'past' ? 'Ended' : 'Watching'
                }}</span>
                <button type="button" class="btn btn-ghost btn-sm" (click)="remove(row.alert)">
                  Remove<span class="visually-hidden">
                    the alert from {{ row.alert.origin }} to {{ row.alert.destination }}</span
                  >
                </button>
                @if (row.now !== 'past') {
                  <a
                    class="btn btn-sm"
                    [class.btn-primary]="reached"
                    [class.btn-outline]="!reached"
                    routerLink="/"
                    [queryParams]="params(row.alert)"
                    >{{ reached ? 'Book now' : 'See flights' }}</a
                  >
                }
              </div>
            </li>
          }
        </ul>
      }
      @if (error()) {
        <p class="alert alert-error" role="alert">
          We could not remove the alert. Please try again.
        </p>
      }
    </app-account-shell>
  `,
  styles: `
    .note {
      color: var(--color-muted);
      font-size: var(--text-footnote);
    }
    .alerts {
      display: grid;
      gap: var(--space-4);
      margin: 0;
      padding: 0;
      list-style: none;
    }
    li {
      display: grid;
      gap: var(--space-4);
      padding: var(--space-4) var(--space-5);
    }
    .reached {
      box-shadow: inset 4px 0 0 var(--color-brand);
    }
    :host-context([dir='rtl']) .reached {
      box-shadow: inset -4px 0 0 var(--color-brand);
    }
    h2 {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      font-size: var(--text-title);
      font-weight: 700;
    }
    app-route-line {
      width: 4rem;
    }
    dl {
      display: grid;
      grid-template-columns: repeat(3, minmax(0, 1fr));
      gap: var(--space-3);
      margin: 0;
    }
    dd {
      margin: var(--space-1) 0 0;
      overflow-wrap: anywhere;
    }
    .act {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: var(--space-2) var(--space-3);
    }
    .act .badge {
      margin-inline-end: auto;
    }
    @media (min-width: 900px) {
      li {
        grid-template-columns: 13rem minmax(0, 1fr) auto;
        align-items: center;
      }
    }
  `,
})
export class PriceAlertsPage {
  private readonly api = inject(Api);
  protected readonly formatMoney = formatMoney;
  protected readonly localDate = localDate;

  protected readonly state = signal<'loading' | 'error' | 'ready'>('loading');
  protected readonly watched = signal<readonly Watched[]>([]);
  protected readonly error = signal(false);

  protected isReached({ alert, now }: Watched): boolean {
    return (
      typeof now === 'object' &&
      now.currency === alert.targetPrice.currency &&
      Number(now.amount) <= Number(alert.targetPrice.amount)
    );
  }

  protected params(alert: PriceAlertResponse): Record<string, string> {
    return {
      from: alert.origin,
      to: alert.destination,
      depart: alert.departureDate,
      ...(alert.returnDate ? { return: alert.returnDate } : {}),
    };
  }

  protected async load(): Promise<void> {
    this.state.set('loading');
    try {
      const { alerts } = await this.api.invoke(listPriceAlerts);
      const today = localToday();
      this.watched.set(
        alerts.map((alert) => ({
          alert,
          now: alert.departureDate < today ? 'past' : 'checking',
        })),
      );
      this.state.set('ready');
    } catch {
      this.state.set('error');
      return;
    }
    for (const { alert, now } of this.watched()) {
      if (now === 'checking') {
        const price = await lowestToday(this.api, alert).catch(() => null);
        this.watched.update((rows) =>
          rows.map((row) =>
            row.alert.alertId === alert.alertId ? { alert, now: price ?? 'unknown' } : row,
          ),
        );
      }
    }
  }

  protected async remove(alert: PriceAlertResponse): Promise<void> {
    this.error.set(false);
    try {
      await this.api.invoke(deletePriceAlert, { alertId: alert.alertId });
      this.watched.update((rows) => rows.filter((row) => row.alert.alertId !== alert.alertId));
    } catch {
      this.error.set(true);
    }
  }
}
