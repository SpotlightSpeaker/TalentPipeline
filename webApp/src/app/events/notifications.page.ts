import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { IdentityClient, InAppNotification, NotificationsClient, ParticipantSession } from '../api.generated';
import { Icon, IconName } from '../shell/icon';
import { eventApiErrors } from './event-api-error';

@Component({
  imports: [DatePipe, Icon, RouterLink],
  template: `
    <section class="page">
      <header class="page-header">
        <h1>Notifications</h1>
        <p class="page-description">Updates about your events, surveys and mentorship in one place.</p>
      </header>
      @if (messages().length) {
        <div class="notice error" role="alert">
          @for (message of messages(); track $index) { <p>{{ message }}</p> }
        </div>
      }

      @if (notifications(); as inbox) {
        @if (inbox.length) {
          <ul class="tile-list max-w-3xl">
            @for (item of inbox; track item.id) {
              <li>
                <article class="flex gap-4 rounded-xl border border-line bg-surface p-4 sm:p-5">
                  <span class="grid size-10 shrink-0 place-items-center rounded-lg bg-brand-soft text-brand-ink" aria-hidden="true">
                    <talent-icon [name]="icon(item.kind)" />
                  </span>
                  <div class="grid min-w-0 flex-1 gap-1 wrap-anywhere">
                    <p class="m-0">{{ item.message }}</p>
                    <time class="meta" [attr.datetime]="item.createdAt">{{ item.createdAt | date:'medium' }}</time>
                    @if (item.kind === 'EventFeedbackInvitation' || item.kind === 'EventFeedbackReminder') {
                      <a class="mt-1 justify-self-start text-sm font-medium" [routerLink]="['/feedback', item.subjectId]">Open survey</a>
                    } @else if (item.kind === 'MeetingFeedbackInvitation' || item.kind === 'MeetingFeedbackReminder') {
                      <a class="mt-1 justify-self-start text-sm font-medium" [routerLink]="['/feedback/meetings', item.subjectId]">Open check-in</a>
                    } @else if (item.kind === 'MentorshipMeetingReported') {
                      <a class="mt-1 justify-self-start text-sm font-medium" routerLink="/meetings">Review meeting</a>
                    }
                    @if (item.kind === 'ProgramFeedbackInvitation' || item.kind === 'ProgramFeedbackReminder') {
                      <a class="mt-1 justify-self-start text-sm font-medium" [routerLink]="['/program-feedback', item.subjectId]">Open survey</a>
                    }
                    @if (item.kind === 'ProgramFeedbackCommentFlagged') {
                      <a class="mt-1 justify-self-start text-sm font-medium" routerLink="/program-feedback/review">Review flagged comments</a>
                    }
                  </div>
                </article>
              </li>
            }
          </ul>
        } @else {
          <div class="empty-state grid max-w-3xl justify-items-start gap-3">
            <span class="grid size-12 place-items-center rounded-xl bg-brand-soft text-brand-ink" aria-hidden="true">
              <talent-icon name="bell" [size]="24" />
            </span>
            <h2 class="m-0 text-lg">No notifications yet</h2>
            <p class="m-0">Event registrations, survey invitations and meeting updates appear here when they happen.</p>
          </div>
        }
      } @else if (!messages().length) {
        <p class="meta" role="status">Loading notifications…</p>
      }
    </section>
  `,
})
export class NotificationsPage {
  private readonly api = inject(NotificationsClient);
  private readonly identity = inject(IdentityClient);
  private readonly router = inject(Router);

  readonly session = signal<ParticipantSession | null>(null);
  readonly notifications = signal<InAppNotification[] | null>(null);
  readonly messages = signal<string[]>([]);

  constructor() {
    void this.load();
  }

  /** An icon for the kind of update, so the list scans by topic. */
  icon(kind: string): IconName {
    if (kind.startsWith('EventFeedback') || kind.startsWith('ProgramFeedback')) return 'clipboard';
    if (kind.startsWith('Meeting') || kind.startsWith('MentorshipMeeting')) return 'message';
    if (kind.startsWith('Mentor') || kind.startsWith('Reassignment')) return 'users';
    if (kind.startsWith('Event')) return 'calendar';
    return 'bell';
  }

  private async load(): Promise<void> {
    try {
      this.session.set(await firstValueFrom(this.identity.session()));
      this.notifications.set(await firstValueFrom(this.api.list()));
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, 'Could not load notifications. Refresh to try again.'));
    }
  }
}
