import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiException, MentorshipMatch, MentorshipMeeting, MentorshipMeetingsClient } from '../api.generated';
import { eventApiErrors } from '../events/event-api-error';
import { Icon } from '../shell/icon';

/// Mentors and mentees report held meetings for their current match, or confirm the other participant's report.
@Component({
  imports: [DatePipe, FormsModule, Icon],
  template: `
    <section class="page">
      <header class="page-header">
        <h1>Mentorship meetings</h1>
        <p class="page-description">
          Report each meeting you hold with your match. A meeting counts once you and your match report the same time.
        </p>
      </header>

      @if (confirmation()) {
        <p class="notice" role="status">{{ confirmation() }}</p>
      }
      @if (messages().length) {
        <div class="notice error" role="alert">
          @for (message of messages(); track $index) { <p>{{ message }}</p> }
        </div>
      }

      @if (matches(); as list) {
        @if (list.length) {
          <div class="grid max-w-5xl gap-6">
            @for (match of list; track match.assignmentId) {
              <article class="rounded-2xl border border-line bg-surface">
                <div class="flex flex-wrap items-center gap-x-4 gap-y-3 border-b border-line p-5 sm:px-6">
                  <span class="grid size-11 shrink-0 place-items-center rounded-full bg-brand-soft font-semibold text-brand-ink" aria-hidden="true">
                    {{ match.partnerName.charAt(0).toUpperCase() }}
                  </span>
                  <div class="min-w-0 flex-1 basis-48">
                    <h2 class="m-0 text-lg/snug break-words">{{ match.myRole === 'Mentor' ? 'Mentee' : 'Mentor' }}: {{ match.partnerName }}</h2>
                    <p class="meta">Matched {{ match.startedAt | date:'mediumDate' }}</p>
                  </div>
                  @if (match.isEnded) {
                    <span class="tag grey">Past match</span>
                  } @else {
                    <span class="tag teal">Current match</span>
                  }
                  @if (match.isPaused) {
                    <span class="tag yellow">Paused</span>
                  }
                </div>
                <div class="grid items-start gap-6 p-5 sm:p-6 lg:grid-cols-[minmax(0,1fr)_minmax(0,1.4fr)] lg:gap-8">
                  @if (match.isEnded) {
                    <div class="rounded-xl bg-surface-2 p-5">
                      <p class="m-0 text-sm text-ink-2">This match has ended. The meeting history is shown for reference.</p>
                    </div>
                  } @else if (match.isPaused) {
                    <div class="rounded-xl bg-surface-2 p-5">
                      <p class="m-0 text-sm text-ink-2">This match is currently paused. Meeting reports are not available while the match is on hold.</p>
                    </div>
                  } @else {
                  <form class="rounded-xl bg-surface-2 p-5" (submit)="$event.preventDefault(); report(match, heldAt[match.assignmentId])">
                    <h3 class="mb-4 flex items-center gap-2">
                      <talent-icon name="calendar-plus" [size]="18" class="text-brand-ink" />Report a meeting
                    </h3>
                    <div class="field mb-0">
                      <label [for]="'held-' + match.assignmentId">Meeting date and time</label>
                      <input [id]="'held-' + match.assignmentId" [name]="'held-' + match.assignmentId" type="datetime-local"
                        [(ngModel)]="heldAt[match.assignmentId]" [max]="latest" [attr.aria-describedby]="'meeting-local-time-' + match.assignmentId" required>
                      <p [id]="'meeting-local-time-' + match.assignmentId" class="field-note">Use your local time. Report each meeting once; your
                        {{ match.myRole === 'Mentor' ? 'mentee' : 'mentor' }} confirms it by reporting the same time.</p>
                    </div>
                    <button type="submit" class="primary mt-5" [disabled]="busy()">Report meeting</button>
                  </form>
                  }
                  <div class="lg:pt-5">
                    <h3 class="mb-2 flex items-center gap-2">
                      <talent-icon name="calendar-check" [size]="18" class="text-brand-ink" />Reported meetings
                    </h3>
                    <ul class="m-0 list-none divide-y divide-line p-0">
                      @for (meeting of match.meetings; track meeting.id) {
                        <li class="mt-0 flex flex-wrap items-center gap-x-4 gap-y-2 py-3">
                          <span class="min-w-0 flex-1 basis-40 text-sm font-medium tabular-nums">{{ meeting.heldAt | date:'medium' }}</span>
                          <span class="tag whitespace-normal py-0.5" [class.green]="meeting.status === 'Confirmed'"
                            [class.yellow]="meeting.status !== 'Confirmed' && meeting.awaitingMyConfirmation">{{ describe(meeting) }}</span>
                          @if (meeting.awaitingMyConfirmation) {
                            <button type="button" class="tertiary small" [disabled]="busy()" (click)="confirm(match, meeting)">
                              Confirm meeting <span class="sr-only">on {{ meeting.heldAt | date:'medium' }}</span>
                            </button>
                          }
                        </li>
                      } @empty {
                        <li class="mt-0 py-3 text-sm text-ink-2">No meetings reported yet. Report your first meeting with the form.</li>
                      }
                    </ul>
                  </div>
                </div>
              </article>
            }
          </div>
        } @else {
          <div class="empty-state grid max-w-4xl justify-items-center gap-3 text-center">
            <span class="grid size-12 place-items-center rounded-xl bg-brand-soft text-brand-ink" aria-hidden="true">
              <talent-icon name="users" [size]="24" />
            </span>
            <h2 class="m-0 text-lg">No mentorship match yet</h2>
            <p class="m-0 max-w-md">You can report meetings here once the program assigns you a match.</p>
          </div>
        }
      } @else if (!messages().length) {
        <p class="meta" role="status">Loading your matches…</p>
      }
    </section>
  `,
})
export class MeetingsPage {
  private readonly api = inject(MentorshipMeetingsClient);
  private readonly router = inject(Router);

  readonly matches = signal<MentorshipMatch[] | null>(null);
  readonly busy = signal(false);
  readonly messages = signal<string[]>([]);
  readonly confirmation = signal('');
  readonly heldAt: Record<string, string> = {};
  readonly latest = toLocalInput(new Date());

  constructor() {
    void this.load();
  }

  private async load(): Promise<void> {
    try {
      this.matches.set(await firstValueFrom(this.api.listMatches()));
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, 'Could not load your meetings. Refresh to try again.'));
    }
  }

  describe(meeting: MentorshipMeeting): string {
    if (meeting.status === 'Confirmed') return 'Confirmed by both participants';
    return meeting.awaitingMyConfirmation
      ? `Reported by your ${meeting.reportedBy.toLowerCase()}, awaiting your confirmation`
      : 'Reported by you, awaiting confirmation';
  }

  async report(match: MentorshipMatch, local: string | undefined): Promise<void> {
    if (!local) {
      this.messages.set(['Enter the meeting date and time.']);
      return;
    }
    await this.send(match, new Date(local).toISOString(), 'Meeting reported.');
    if (!this.messages().length) delete this.heldAt[match.assignmentId];
  }

  confirm(match: MentorshipMatch, meeting: MentorshipMeeting): Promise<void> {
    return this.send(match, meeting.heldAt, 'Meeting confirmed.');
  }

  private async send(match: MentorshipMatch, heldAt: string, done: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.messages.set([]);
    this.confirmation.set('');
    try {
      await firstValueFrom(this.api.report(match.assignmentId, { heldAt }));
      this.confirmation.set(done);
      this.matches.set(await firstValueFrom(this.api.listMatches()));
    } catch (error) {
      this.messages.set(error instanceof ApiException && error.status === 404
        ? ['This match is no longer current. Refresh to see your matches.']
        : await eventApiErrors(this.router, error, 'Could not record the meeting. Try again.'));
    } finally {
      this.busy.set(false);
    }
  }
}

function toLocalInput(date: Date): string {
  return new Date(date.getTime() - date.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
}
