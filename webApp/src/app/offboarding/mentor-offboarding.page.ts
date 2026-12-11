import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { AffectedMentee, ApiException, OffboardingClient, OffboardingMentor, OpenReassignmentCase, ProblemDetails, ReassignmentClient } from '../api.generated';
import { mentorStatusLabel } from '../mentor-profile.page';
import { Icon } from '../shell/icon';

const changeLabels: Record<string, string> = {
  Leave: 'On leave',
  Withdrawal: 'Withdrew from the program',
  Completion: 'Completed the program',
};

// The IBM Program Administrator's view of InActive mentors, their private reasons, and affected mentees.
@Component({
  imports: [DatePipe, RouterLink, Icon],
  template: `
    <section class="page">
      @if (pageState() === 'denied') {
        <header class="page-header">
          <h1>Access denied</h1>
          <p class="page-description">Only IBM Program Administrators can manage mentor offboarding.</p>
        </header>
      } @else if (pageState() === 'loading') {
        <p class="meta" role="status">Loading mentor offboarding…</p>
      } @else {
      <header class="page-header">
        <h1>Mentor offboarding</h1>
        <p class="page-description">
          Mentors who are InActive and the mentees they still hold. Pause their matches and open reassignment cases.
          Reasons are visible only to IBM Program Administrators.
        </p>
      </header>
      @if (error()) {
        <p class="notice error" role="alert">{{ error() }}</p>
      }
      @if (status()) {
        <p class="notice" role="status">{{ status() }}</p>
      }
      @if (cases() && mentors()) {
        <div class="stat-grid mb-10">
          <div class="stat"><span class="stat-label">Open reassignment cases</span><span class="stat-value">{{ cases()!.length }}</span></div>
          <div class="stat"><span class="stat-label">Past their target date</span>
            <span class="stat-value" [class.text-danger-ink]="overdueCount() > 0">{{ overdueCount() }}</span></div>
          <div class="stat"><span class="stat-label">InActive mentors</span><span class="stat-value">{{ mentors()!.length }}</span></div>
          <div class="stat"><span class="stat-label">Mentees affected</span><span class="stat-value">{{ affectedCount() }}</span></div>
        </div>
      }
      @if (cases(); as open) {
        <section class="page-section" aria-labelledby="open-cases-heading">
          <div class="section-header"><h2 id="open-cases-heading">Open reassignment cases</h2></div>
          @if (open.length) {
            <div class="table-wrap">
              <table class="data-table" aria-label="Open reassignment cases">
                <thead><tr><th scope="col">Mentee</th><th scope="col">Previous mentor</th><th scope="col">Opened</th><th scope="col">Target</th><th scope="col"><span class="visually-hidden">Case</span></th></tr></thead>
                <tbody>
                  @for (item of open; track item.caseId) {
                    <tr>
                      <th scope="row" class="min-w-40 font-medium [overflow-wrap:anywhere]">{{ item.menteeName }}</th>
                      <td class="min-w-40 [overflow-wrap:anywhere]">{{ item.departingMentorName }}</td>
                      <td class="whitespace-nowrap">{{ item.openedAt | date: 'mediumDate' }}</td>
                      <td>
                        <span class="cluster">
                          <span class="whitespace-nowrap">{{ item.dueAt | date: 'mediumDate' }}</span>
                          @if (item.isOverdue) { <span class="tag red">Overdue</span> }
                          @if (item.recommendationRequests) { <span class="tag yellow">Mentee asked for another recommendation</span> }
                        </span>
                      </td>
                      <td class="whitespace-nowrap text-right"><a class="tertiary small" [routerLink]="['/offboarding/cases', item.caseId]"
                        [attr.aria-label]="'Manage reassignment for ' + item.menteeName">Manage</a></td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          } @else {
            <div class="empty-state grid justify-items-start gap-3">
              <span class="grid size-10 place-items-center rounded-lg bg-brand-soft text-brand-ink" aria-hidden="true">
                <talent-icon name="inbox" />
              </span>
              <h3 class="m-0">No open reassignment cases</h3>
              <p class="m-0">Start one from a mentor's affected mentees below when a mentee needs a new mentor.</p>
            </div>
          }
        </section>
      }
      <section class="page-section" aria-labelledby="mentors-heading">
        <div class="section-header"><h2 id="mentors-heading">InActive mentors</h2></div>
        @if (mentors(); as list) {
          <ul class="tile-list">
            @for (mentor of list; track mentor.mentorId) {
              <li>
                <article class="grid gap-4 rounded-xl border border-line bg-surface p-5 [overflow-wrap:anywhere] sm:p-6"
                  [attr.aria-labelledby]="'mentor-' + mentor.mentorId">
                  <div class="flex flex-wrap items-center gap-x-4 gap-y-3">
                    <span class="grid size-11 shrink-0 place-items-center rounded-full bg-surface-hover text-base font-semibold uppercase text-ink-2"
                      aria-hidden="true">{{ mentor.mentorName.charAt(0) }}</span>
                    <div class="grid min-w-0 flex-1 gap-0.5">
                      <h3 class="m-0 text-lg" [id]="'mentor-' + mentor.mentorId">{{ mentor.mentorName }}</h3>
                      <p class="meta m-0">
                        {{ mentor.change ? label(mentor.change) + ' since ' + (mentor.reportedAt | date: 'mediumDate') : 'Not participating' }}
                      </p>
                    </div>
                    <span class="cluster">
                      <span class="tag" [class.red]="mentor.status === 'InActive'">{{ statusLabel(mentor.status) }}</span>
                      @if (mentor.change) {
                        <span class="tag" [class.yellow]="mentor.change === 'Leave'" [class.teal]="mentor.change !== 'Leave'">{{ label(mentor.change) }}</span>
                      }
                    </span>
                  </div>
                  @if (mentor.reason) {
                    <p class="m-0 max-w-none rounded-lg border-l-[3px] border-line-strong bg-surface-2 px-4 py-3 text-sm text-ink-2">Reason: {{ mentor.reason }}</p>
                  }
                  @if (mentor.affectedMentees.length) {
                    <div class="table-wrap">
                      <table class="data-table" [attr.aria-label]="'Mentees affected by ' + mentor.mentorName">
                        <thead><tr><th scope="col">Mentee</th><th scope="col">Assigned</th><th scope="col">State</th><th scope="col"><span class="visually-hidden">Actions</span></th></tr></thead>
                        <tbody>
                          @for (mentee of mentor.affectedMentees; track mentee.assignmentId) {
                            <tr>
                              <th scope="row" class="min-w-40 font-medium [overflow-wrap:anywhere]">{{ mentee.menteeName }}</th>
                              <td class="whitespace-nowrap">{{ mentee.startedAt | date: 'mediumDate' }}</td>
                              <td class="min-w-48 text-ink-2">{{ state(mentee) }}</td>
                              <td>
                                <span class="flex flex-wrap justify-end gap-2">
                                  @if (!mentee.pausedAt) {
                                    <button type="button" class="ghost small" [disabled]="busy()" (click)="pause(mentee)"
                                      [attr.aria-label]="'Pause assignment for ' + mentee.menteeName">Pause</button>
                                  }
                                  @if (!mentee.reassignmentCase) {
                                    <button type="button" class="tertiary small" [disabled]="busy()" (click)="openCase(mentee)"
                                      [attr.aria-label]="'Start reassignment for ' + mentee.menteeName">Start reassignment</button>
                                  }
                                </span>
                              </td>
                            </tr>
                          }
                        </tbody>
                      </table>
                    </div>
                  } @else {
                    <p class="meta m-0">No current mentees.</p>
                  }
                </article>
              </li>
            } @empty {
              <li class="empty-state grid justify-items-start gap-3">
                <span class="grid size-10 place-items-center rounded-lg bg-brand-soft text-brand-ink" aria-hidden="true">
                  <talent-icon name="user-minus" />
                </span>
                <h3 class="m-0">No mentor needs offboarding</h3>
                <p class="m-0">Mentors appear here after they report leave, withdrawal, or program completion.</p>
              </li>
            }
          </ul>
        } @else {
          <p class="meta" role="status">Loading mentors…</p>
        }
      </section>
      }
    </section>
  `,
})
export class MentorOffboardingPage {
  private readonly api = inject(OffboardingClient);
  private readonly reassignment = inject(ReassignmentClient);
  readonly cases = signal<OpenReassignmentCase[] | null>(null);
  private readonly router = inject(Router);
  readonly mentors = signal<OffboardingMentor[] | null>(null);
  readonly pageState = signal<'loading' | 'ready' | 'denied'>('loading');
  readonly busy = signal(false);
  readonly error = signal('');
  readonly status = signal('');
  readonly overdueCount = computed(() => this.cases()?.filter(item => item.isOverdue).length ?? 0);
  readonly affectedCount = computed(() =>
    this.mentors()?.reduce((sum, mentor) => sum + mentor.affectedMentees.length, 0) ?? 0);

  constructor() {
    void this.initialLoad();
  }

  private async initialLoad(): Promise<void> {
    try {
      await this.reload();
      this.pageState.set('ready');
    } catch (error) {
      if (error instanceof ApiException && error.status === 401) {
        await this.router.navigateByUrl('/sign-in');
      } else if (error instanceof ApiException && error.status === 403) {
        this.pageState.set('denied');
      } else {
        this.pageState.set('ready');
        this.error.set('Mentors could not be loaded.');
      }
    }
  }

  label(change: string): string {
    return changeLabels[change] ?? change;
  }

  statusLabel(status: string): string {
    return mentorStatusLabel(status);
  }

  state(mentee: AffectedMentee): string {
    const states = [];
    if (mentee.pausedAt) states.push(`Paused ${new Date(mentee.pausedAt).toLocaleDateString()}`);
    if (mentee.reassignmentCase) {
      states.push(`Reassignment case opened ${new Date(mentee.reassignmentCase.openedAt).toLocaleDateString()}`
        + (mentee.reassignmentCase.isOverdue ? ' (overdue)' : ''));
    }
    return states.length ? states.join(' · ') : 'Active assignment';
  }

  pause(mentee: AffectedMentee): Promise<void> {
    return this.perform(async () => {
      await firstValueFrom(this.api.pauseAssignment(mentee.assignmentId));
      this.mentors.set(await firstValueFrom(this.api.listMentors()));
      this.status.set(`Paused the assignment for ${mentee.menteeName}.`);
    }, 'The assignment could not be paused.');
  }

  openCase(mentee: AffectedMentee): Promise<void> {
    return this.perform(async () => {
      await firstValueFrom(this.api.openReassignmentCase(mentee.assignmentId));
      await this.reload();
      this.status.set(`Opened a reassignment case for ${mentee.menteeName}.`);
    }, 'The reassignment case could not be opened.');
  }

  private async reload(): Promise<void> {
    const [mentors, cases] = await Promise.all([
      firstValueFrom(this.api.listMentors()), firstValueFrom(this.reassignment.listOpenCases()),
    ]);
    this.mentors.set(mentors);
    this.cases.set(cases);
  }

  private async perform(action: () => Promise<void>, fallback: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.status.set('');
    try {
      await action();
    } catch (error) {
      if (error instanceof ApiException && error.status === 401) {
        await this.router.navigateByUrl('/sign-in');
      } else if (error instanceof ApiException && error.status === 403) {
        this.pageState.set('denied');
      } else if (error instanceof ApiException && error.status === 409) {
        this.error.set((error.result as ProblemDetails | undefined)?.title ?? fallback);
        this.mentors.set(await firstValueFrom(this.api.listMentors()).catch(() => this.mentors()));
      } else {
        this.error.set(fallback);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
