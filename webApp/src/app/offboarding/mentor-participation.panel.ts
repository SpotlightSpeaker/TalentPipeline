import { DatePipe } from '@angular/common';
import { Component, inject, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ApiException, MentorParticipation, OffboardingClient } from '../api.generated';
import { Icon } from '../shell/icon';

const changeLabels: Record<string, string> = {
  Leave: 'On leave',
  Withdrawal: 'Withdrawn from the program',
  Completion: 'Completed the program',
};

// Lets a mentor with a saved profile report leave, withdrawal, program completion, or a return from leave.
@Component({
  selector: 'talent-mentor-participation',
  imports: [DatePipe, FormsModule, Icon],
  template: `
    @if (participation(); as current) {
      <section class="mb-6 rounded-xl border border-line bg-surface p-5 sm:p-6" aria-labelledby="participation-heading">
        <div class="mb-4 flex items-center gap-3">
          <span class="grid size-9 shrink-0 place-items-center rounded-lg bg-brand-soft text-brand-ink" aria-hidden="true">
            <talent-icon name="calendar" />
          </span>
          <h2 class="m-0 text-lg" id="participation-heading">Participation changes</h2>
        </div>
        @if (current.change) {
          <p class="notice warning">{{ label(current.change) }} since {{ current.reportedAt | date: 'mediumDate' }}. You will not receive new mentees.</p>
        } @else {
          <p class="mb-4 flex items-center gap-2 text-sm text-ink-2">
            <span class="size-2 shrink-0 rounded-full bg-success" aria-hidden="true"></span>You are taking part in the program.</p>
        }
        @if (status()) {
          <p class="notice" role="status">{{ status() }}</p>
        }
        @if (error()) {
          <p class="notice error" role="alert">{{ error() }}</p>
        }
        @if (options(current).length) {
          <form class="max-w-lg" (ngSubmit)="report()">
            <div class="field">
              <label for="participation-change">Change to report</label>
              <select id="participation-change" name="change" [(ngModel)]="change" required>
                <option value="" disabled>Choose a change</option>
                @for (option of options(current); track option.value) {
                  <option [value]="option.value">{{ option.label }}</option>
                }
              </select>
            </div>
            @if (change === 'Leave') {
              <div class="field">
                <label for="participation-start-date">Start date (optional)</label>
                <input id="participation-start-date" name="startDate" type="date" [(ngModel)]="startDate">
              </div>
              <div class="field">
                <label for="participation-return-date">Expected return date (optional)</label>
                <input id="participation-return-date" name="expectedReturnDate" type="date" [(ngModel)]="expectedReturnDate">
              </div>
            }
            @if (change && change !== 'Return') {
              <div class="field">
                <label for="participation-reason">Reason (optional)</label>
                <textarea id="participation-reason" name="reason" [(ngModel)]="reason" rows="3" maxlength="1000"
                  aria-describedby="participation-reason-help"></textarea>
                <p id="participation-reason-help" class="field-note">Only IBM Program Administrators can read this reason.</p>
              </div>
            }
            <div class="button-row">
              <button class="tertiary" type="submit" [disabled]="!change || busy()">Report change</button>
            </div>
          </form>
        }
      </section>
    }
  `,
})
export class MentorParticipationPanel {
  private readonly api = inject(OffboardingClient);
  readonly changed = output<void>();
  readonly participation = signal<MentorParticipation | null>(null);
  readonly busy = signal(false);
  readonly status = signal('');
  readonly error = signal('');
  change = '';
  reason = '';
  startDate = '';
  expectedReturnDate = '';

  constructor() {
    void this.load();
  }

  label(change: string): string {
    return changeLabels[change] ?? change;
  }

  // Leave can end with a return or become a withdrawal or completion; withdrawal and completion are final.
  options(current: MentorParticipation): { value: string; label: string }[] {
    if (current.change === 'Leave') {
      return [
        { value: 'Return', label: 'I am back from leave' },
        { value: 'Withdrawal', label: 'Withdraw from the program' },
        { value: 'Completion', label: 'I completed the program' },
      ];
    }
    return current.change ? [] : [
      { value: 'Leave', label: 'Going on leave' },
      { value: 'Withdrawal', label: 'Withdraw from the program' },
      { value: 'Completion', label: 'I completed the program' },
    ];
  }

  async load(): Promise<void> {
    try {
      this.participation.set(await firstValueFrom(this.api.readParticipation()));
    } catch (error) {
      // A mentor without a saved profile has nothing to report yet.
      if (!(error instanceof ApiException && error.status === 404)) this.error.set('Participation could not be loaded.');
    }
  }

  async report(): Promise<void> {
    if (!this.change || this.busy()) return;
    if (this.change === 'Withdrawal' && !window.confirm('Are you sure you want to withdraw from the program? This cannot be undone.')) return;
    this.busy.set(true);
    this.status.set('');
    this.error.set('');
    try {
      this.participation.set(await firstValueFrom(this.api.reportParticipationChange({
        change: this.change,
        reason: this.change === 'Return' ? undefined : this.reason.trim() || undefined,
        startDate: this.change === 'Leave' ? this.startDate || undefined : undefined,
        expectedReturnDate: this.change === 'Leave' ? this.expectedReturnDate || undefined : undefined,
      })));
      this.status.set('Participation change reported.');
      this.change = '';
      this.reason = '';
      this.startDate = '';
      this.expectedReturnDate = '';
      this.changed.emit();
    } catch (error) {
      const title = error instanceof ApiException ? (error.result as { title?: string } | null)?.title : undefined;
      this.error.set(title ?? 'The change could not be reported. Try again.');
    } finally {
      this.busy.set(false);
    }
  }
}
