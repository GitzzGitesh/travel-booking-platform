import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  afterNextRender,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import {
  Api,
  getAccountDeletionRequest,
  listSignedInDevices,
  requestAccountDeletion,
  signOutDevice,
  withdrawAccountDeletion,
  type DeviceResponse,
} from '@travel-booking/api-client';
import { CustomerSession } from '../customer-session';
import { instantDate } from '../flights/flight-format';
import { closeOnBackdropClick, openSheet } from '../ui/dialog';
import { Icon } from '../ui/icon';

/** Where saved cards will be (ADR 0006): none are kept today, and the card is entered with the payment partner. */
@Component({
  selector: 'app-payment-methods',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  template: `
    <section class="card section" aria-labelledby="methods-heading">
      <h2 id="methods-heading" class="titled">
        <span class="tile-icon"><app-icon name="wallet" /></span>Payment methods
      </h2>
      <p>You have no saved cards.</p>
      <p class="note">
        You enter your card when you pay, on our payment partner’s secure form. We never see or keep
        its number. Saving a card for next time is not available yet.
      </p>
      <div class="actions">
        <button type="button" class="btn btn-outline" disabled>
          Add a card (not available yet)
        </button>
      </div>
    </section>
  `,
  styleUrl: './account-section.css',
})
export class PaymentMethods {}

/** The browsers the customer is signed in on (ADR 0062); signing one out ends its session at once. */
@Component({
  selector: 'app-signed-in-devices',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  template: `
    <section class="card section" aria-labelledby="devices-heading">
      <h2 id="devices-heading" class="titled">
        <span class="tile-icon"><app-icon name="shield" /></span>Where you are signed in
      </h2>
      @if (devices(); as devices) {
        <ul class="list">
          @for (device of devices; track device.deviceId) {
            <li>
              <span>
                <strong>{{ device.name }}</strong>
                @if (device.current) {
                  <span class="badge badge-success">This device</span>
                }
                <br /><span class="meta"
                  >Signed in {{ instantDate(device.signedInAt) }}, last used
                  {{ instantDate(device.lastSeenAt) }}</span
                >
              </span>
              <button
                type="button"
                class="btn btn-outline btn-sm"
                [disabled]="busy()"
                (click)="signOut(device)"
              >
                Sign out<span class="visually-hidden"> {{ device.name }}</span>
              </button>
            </li>
          } @empty {
            <li>No other devices.</li>
          }
        </ul>
      } @else if (!failed()) {
        <p role="status">Loading your devices…</p>
      }
      @if (failed()) {
        <p class="alert alert-error" role="alert">
          Something went wrong. Please try again shortly.
        </p>
      }
      <p class="visually-hidden" role="status">{{ status() }}</p>
    </section>
  `,
  styleUrl: './account-section.css',
})
export class SignedInDevices {
  private readonly api = inject(Api);
  private readonly session = inject(CustomerSession);
  protected readonly instantDate = instantDate;
  protected readonly devices = signal<readonly DeviceResponse[] | null>(null);
  protected readonly busy = signal(false);
  protected readonly failed = signal(false);
  protected readonly status = signal('');

  constructor() {
    afterNextRender(async () => {
      try {
        this.devices.set((await this.api.invoke(listSignedInDevices)).devices);
      } catch {
        this.failed.set(true);
      }
    });
  }

  protected async signOut(device: DeviceResponse): Promise<void> {
    if (device.current) {
      await this.session.signOut(); // the whole sign-out, at the sign-in provider too
      return;
    }
    this.busy.set(true);
    this.failed.set(false);
    try {
      await this.api.invoke(signOutDevice, { deviceId: device.deviceId });
      this.devices.update(
        (devices) => devices?.filter((d) => d.deviceId !== device.deviceId) ?? null,
      );
      this.status.set(`${device.name} is signed out.`);
    } catch {
      this.failed.set(true);
    } finally {
      this.busy.set(false);
    }
  }
}

/** Asking us to delete the account (ADR 0062): a request our team handles, which can be taken back until then. */
@Component({
  selector: 'app-delete-account',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  template: `
    <section class="card section" aria-labelledby="delete-heading">
      <h2 id="delete-heading" class="titled">
        <span class="tile-icon"><app-icon name="cancel" /></span>Delete your account
      </h2>
      @if (requestedAt(); as at) {
        <p role="status">
          You asked us to delete your account on {{ instantDate(at) }}. Our team will do it; until
          then your account works as usual.
        </p>
        <div class="actions">
          <button type="button" class="btn btn-outline" [disabled]="busy()" (click)="withdraw()">
            Keep my account
          </button>
        </div>
      } @else {
        <p class="note">
          We delete your details, saved travellers and lists. We keep what the law requires about
          bookings you made.
        </p>
        <div class="actions">
          <button type="button" class="btn btn-outline" [disabled]="busy()" (click)="ask()">
            Ask to delete my account
          </button>
        </div>
      }
      @if (failed()) {
        <p class="alert alert-error" role="alert">Something went wrong. Please try again.</p>
      }
    </section>
    <dialog
      #sheet
      class="modal-sheet centred"
      aria-labelledby="confirm-delete-heading"
      (click)="closeOnBackdropClick($event)"
    >
      <div class="sheet-head"><h2 id="confirm-delete-heading">Delete your account?</h2></div>
      <div class="sheet-body">
        <p>
          Our team gets your request. Booked trips are not cancelled: cancel them first if you no
          longer want them.
        </p>
      </div>
      <div class="sheet-foot">
        <button type="button" class="btn btn-ghost" (click)="sheet.close()">Keep my account</button>
        <button type="button" class="btn btn-primary" (click)="sheet.close(); confirm()">
          Ask to delete it
        </button>
      </div>
    </dialog>
  `,
  styleUrl: './account-section.css',
})
export class DeleteAccount {
  private readonly api = inject(Api);
  private readonly sheet = viewChild.required<ElementRef<HTMLDialogElement>>('sheet');
  protected readonly closeOnBackdropClick = closeOnBackdropClick;
  protected readonly instantDate = instantDate;
  protected readonly requestedAt = signal<string | null>(null);
  protected readonly busy = signal(true);
  protected readonly failed = signal(false);

  constructor() {
    afterNextRender(() =>
      this.act(async () =>
        this.requestedAt.set((await this.api.invoke(getAccountDeletionRequest)).requestedAt),
      ),
    );
  }

  protected ask(): void {
    openSheet(this.sheet().nativeElement);
  }

  protected confirm(): Promise<void> {
    return this.act(async () =>
      this.requestedAt.set((await this.api.invoke(requestAccountDeletion)).requestedAt),
    );
  }

  protected withdraw(): Promise<void> {
    return this.act(async () => {
      await this.api.invoke(withdrawAccountDeletion);
      this.requestedAt.set(null);
    });
  }

  private async act(work: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    this.failed.set(false);
    try {
      await work();
    } catch {
      this.failed.set(true);
    } finally {
      this.busy.set(false);
    }
  }
}
