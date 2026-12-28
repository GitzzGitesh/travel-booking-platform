import { DatePipe } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, listStaffDirectory, setStaffAmadeusSign } from '@travel-booking/admin-api-client';
import type { StaffDirectoryEntry } from '@travel-booking/admin-api-client';
import { describeProblem } from '../shared/problems';
import { ReasonForm } from '../shared/reason-form';
import { StaffSession } from '../staff-session';

/** The server's rule for an Amadeus sign (Modules.Access StaffMember): 2 to 8 letters or digits, stored upper case. */
export const amadeusSignPattern = /^[A-Za-z0-9]{2,8}$/;

const signProblems: Record<string, string> = {
  'amadeus-sign-taken': 'Another staff member already has this Amadeus sign.',
  'staff-member-not-found': 'This staff member was not found. Reload the directory.',
  'invalid-request': 'The server refused the sign or the reason: check both.',
  'staff-account-required': 'A staff account is required.',
};

/**
 * BO-1: who works here, as recorded from their work account at sign-in (name and email: personal data, shown to staff
 * with access.staff.read only), and the Amadeus sign each one books under. An administrator sets or clears a sign; the
 * change is audited with the sign and the reason, never the name or email.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, ReasonForm, RouterLink],
  selector: 'adm-staff-directory',
  template: `
    <h1>Staff directory</h1>
    <p>
      Names and emails come from each person's work account when they sign in.
      <a routerLink="/access">Staff access</a> shows who holds which role.
    </p>

    @if (state() === 'error') {
      <p class="alert alert-error" role="alert">
        The staff directory could not be loaded. Try again shortly.
      </p>
    }
    @if (message(); as message) {
      <p
        class="alert"
        [class.alert-error]="message.error"
        [class.alert-info]="!message.error"
        role="status"
      >
        {{ message.text }}
      </p>
    }

    <div class="table-scroll">
      <table>
        <caption class="visually-hidden">
          Staff members
        </caption>
        <thead>
          <tr>
            <th scope="col">Name</th>
            <th scope="col">Email</th>
            <th scope="col">Amadeus sign</th>
            <th scope="col">Staff id</th>
            <th scope="col">First signed in (UTC)</th>
            @if (canEdit) {
              <th scope="col"><span class="visually-hidden">Action</span></th>
            }
          </tr>
        </thead>
        <tbody>
          @for (member of staff(); track member.staffId) {
            <tr>
              <td>{{ member.displayName ?? 'Not recorded' }}</td>
              <td>{{ member.email ?? 'Not recorded' }}</td>
              <td class="mono">{{ member.amadeusSign ?? 'None' }}</td>
              <td class="mono">{{ member.staffId }}</td>
              <td>{{ member.createdAt | date: 'yyyy-MM-dd HH:mm' : 'UTC' }}</td>
              @if (canEdit) {
                <td>
                  <button
                    class="btn btn-outline btn-sm"
                    type="button"
                    [attr.aria-expanded]="editing()?.staffId === member.staffId"
                    [attr.aria-controls]="editorId"
                    (click)="edit(member)"
                  >
                    Set sign
                    <span class="visually-hidden">for {{ nameOf(member) }}</span>
                  </button>
                </td>
              }
            </tr>
          } @empty {
            @if (state() === 'loaded') {
              <tr>
                <td [attr.colspan]="canEdit ? 6 : 5">Nobody has signed in yet.</td>
              </tr>
            }
          }
        </tbody>
      </table>
    </div>
    @if (state() === 'loading') {
      <p role="status">Loading…</p>
    } @else if (nextCursor()) {
      <button class="btn btn-outline" type="button" (click)="loadMore()">Load more</button>
    }

    @if (editing(); as member) {
      <section class="action" [id]="editorId" aria-labelledby="sign-editor-title">
        <h2 id="sign-editor-title">Amadeus sign for {{ nameOf(member) }}</h2>
        <div class="sign-field">
          <label for="amadeus-sign">Amadeus sign</label>
          <input
            #signInput
            id="amadeus-sign"
            name="sign"
            type="text"
            autocomplete="off"
            spellcheck="false"
            maxlength="8"
            aria-describedby="amadeus-sign-hint"
            [attr.aria-invalid]="signInvalid()"
            [disabled]="busy()"
            [value]="sign()"
            (input)="sign.set($any($event.target).value)"
          />
          <span id="amadeus-sign-hint" class="hint">
            @if (signInvalid()) {
              <strong>Use 2 to 8 letters or digits, or leave it empty to clear the sign.</strong>
            } @else {
              2 to 8 letters or digits, unique among staff. Empty clears it.
            }
          </span>
        </div>
        <adm-reason-form
          action="Save sign"
          primary
          [busy]="busy()"
          (submitted)="save(member, $event)"
        />
        <button class="btn btn-ghost" type="button" [disabled]="busy()" (click)="cancel()">
          Cancel
        </button>
      </section>
    }
  `,
  styles: `
    .sign-field {
      display: grid;
      gap: var(--space-1);
      max-inline-size: 24rem;
      margin-block-end: var(--space-3);
    }
    .hint {
      font-size: var(--text-xs);
    }
  `,
})
export class StaffDirectory {
  private readonly api = inject(Api);
  private readonly injector = inject(Injector);

  protected readonly canEdit = inject(StaffSession).can('access.staff.manage');
  protected readonly editorId = 'amadeus-sign-editor';

  protected readonly staff = signal<StaffDirectoryEntry[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly state = signal<'loading' | 'loaded' | 'error'>('loading');
  protected readonly message = signal<{ text: string; error: boolean } | null>(null);

  protected readonly editing = signal<StaffDirectoryEntry | null>(null);
  protected readonly sign = signal('');
  protected readonly signInvalid = signal(false);
  protected readonly busy = signal(false);

  private readonly signInput = viewChild<ElementRef<HTMLInputElement>>('signInput');

  constructor() {
    void this.load();
  }

  protected nameOf(member: StaffDirectoryEntry): string {
    return member.displayName ?? member.staffId;
  }

  protected edit(member: StaffDirectoryEntry): void {
    this.message.set(null);
    this.signInvalid.set(false);
    this.sign.set(member.amadeusSign ?? '');
    this.editing.set(member);
    // Focus moves to the field the person opened, so keyboard and screen-reader users land in the editor.
    afterNextRender(() => this.signInput()?.nativeElement.focus(), { injector: this.injector });
  }

  protected cancel(): void {
    this.editing.set(null);
  }

  protected async save(member: StaffDirectoryEntry, reason: string): Promise<void> {
    if (this.busy()) {
      return;
    }
    const sign = this.sign().trim();
    this.signInvalid.set(sign !== '' && !amadeusSignPattern.test(sign));
    if (this.signInvalid()) {
      return;
    }
    this.busy.set(true);
    this.message.set(null);
    try {
      const saved = await this.api.invoke(setStaffAmadeusSign, {
        staffId: member.staffId,
        body: { sign: sign === '' ? null : sign, reason },
      });
      this.staff.update((staff) => staff.map((s) => (s.staffId === saved.staffId ? saved : s)));
      this.editing.set(null);
      this.message.set({
        text: saved.amadeusSign
          ? `Amadeus sign ${saved.amadeusSign} saved for ${this.nameOf(saved)}.`
          : `Amadeus sign cleared for ${this.nameOf(saved)}.`,
        error: false,
      });
    } catch (error) {
      this.message.set({ text: describeProblem(error, signProblems), error: true });
    } finally {
      this.busy.set(false);
    }
  }

  protected loadMore(): void {
    void this.load(this.nextCursor() ?? undefined);
  }

  private async load(cursor?: string): Promise<void> {
    this.state.set('loading');
    try {
      const page = await this.api.invoke(listStaffDirectory, { cursor });
      this.staff.update((staff) => (cursor ? [...staff, ...page.staff] : page.staff));
      this.nextCursor.set(page.nextCursor);
      this.state.set('loaded');
    } catch {
      this.state.set('error');
    }
  }
}
