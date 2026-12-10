import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ApiException, MenteeReassignment, ReassignmentClient } from '../api.generated';
import { Icon } from '../shell/icon';

// Shows a mentee whose mentor left the replacement currently recommended and lets them ask for another one before
// the administrator completes the transfer.
@Component({
  selector: 'talent-mentee-reassignment',
  imports: [DatePipe, FormsModule, Icon],
  template: `
    @if (reassignment(); as current) {
      @if (current.isOpen) {
        <section class="mb-6 rounded-xl border border-line bg-surface p-5 [overflow-wrap:anywhere] sm:p-6" aria-labelledby="reassignment-heading">
          <div class="section-header">
            <h2 class="text-lg" id="reassignment-heading">Finding you a new mentor</h2>
            <span class="tag blue">In progress</span>
          </div>
          <p class="text-ink-2">Since {{ current.openedAt | date: 'mediumDate' }} an IBM Program Administrator has been finding you a
            new mentor. Your current assignment stays in place until the transfer is complete.</p>
          @if (status()) {
            <p class="notice" role="status">{{ status() }}</p>
          }
          @if (error()) {
            <p class="notice error" role="alert">{{ error() }}</p>
          }
          @if (current.recommendation; as recommendation) {
            <p class="flex max-w-none items-center gap-3 rounded-xl bg-bob-soft px-4 py-3 text-bob-ink">
              <talent-icon name="sparkles" />
              <span>Recommended replacement: <strong class="font-semibold">{{ recommendation.mentorName }}</strong></span>
            </p>
            <form class="max-w-2xl" (ngSubmit)="askForAnother(recommendation.mentorId)">
              <div class="field mb-0">
                <label for="reassignment-concern">Concern for the administrator (optional)</label>
                <textarea id="reassignment-concern" name="concern" [(ngModel)]="concern" rows="2" maxlength="1000"></textarea>
              </div>
              <div class="button-row">
                <button type="submit" class="tertiary" [disabled]="busy()">Ask for another recommendation</button>
              </div>
            </form>
          } @else {
            <p class="meta">No replacement is recommended yet. The administrator will rank more mentors.</p>
          }
        </section>
      }
    }
  `,
})
export class MenteeReassignmentPanel {
  private readonly api = inject(ReassignmentClient);
  readonly reassignment = signal<MenteeReassignment | null>(null);
  readonly busy = signal(false);
  readonly status = signal('');
  readonly error = signal('');
  concern = '';

  constructor() {
    void firstValueFrom(this.api.readMine()).then(value => this.reassignment.set(value), () => undefined);
  }

  async askForAnother(mentorId: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.status.set('');
    this.error.set('');
    try {
      this.reassignment.set(await firstValueFrom(this.api.requestDifferentRecommendation({
        mentorId, concern: this.concern.trim() || undefined,
      })));
      this.concern = '';
      this.status.set('Your request was sent to the administrator.');
    } catch (error) {
      const title = error instanceof ApiException ? (error.result as { title?: string } | null)?.title : undefined;
      this.error.set(title ?? 'Your request could not be sent. Try again.');
      this.reassignment.set(await firstValueFrom(this.api.readMine()).catch(() => this.reassignment()));
    } finally {
      this.busy.set(false);
    }
  }
}
