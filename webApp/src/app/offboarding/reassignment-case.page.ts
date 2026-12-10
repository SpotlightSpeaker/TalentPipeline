import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiException, HttpValidationProblemDetails, ProblemDetails, RankedMentor, ReassignmentCaseDetail, ReassignmentClient } from '../api.generated';
import { Icon } from '../shell/icon';

// The IBM Program Administrator's reassignment case: replacement ranking, the mentee's requests for a different
// recommendation, the handover for the new mentor, private notes, and the transfer.
@Component({
  imports: [DatePipe, DecimalPipe, FormsModule, RouterLink, Icon],
  template: `
    <section class="page">
      <header class="page-header">
        <p class="mb-3 text-sm"><a class="inline-flex items-center gap-1.5" routerLink="/offboarding"><talent-icon name="arrow-left" [size]="16" />Mentor offboarding</a></p>
        @if (detail(); as current) {
          <h1>Reassignment for {{ current.menteeName }}</h1>
          <p class="page-description">
            Rank replacement mentors, write and approve the handover, then move the mentee to their new mentor.
          </p>
          <dl class="mt-6 grid grid-cols-1 gap-4 rounded-xl border border-line bg-surface p-4 [overflow-wrap:anywhere] min-[25rem]:grid-cols-2 md:grid-cols-4 sm:px-5">
            <div><dt class="text-sm text-ink-3">Status</dt><dd class="mt-1">
              @if (current.transfer) { <span class="tag green">Transferred</span> }
              @else if (current.isOverdue) { <span class="tag red">Overdue</span> }
              @else { <span class="tag blue">Open</span> }
            </dd></div>
            <div><dt class="text-sm text-ink-3">Previous mentor</dt><dd class="mt-1 font-medium">{{ current.departingMentorName }}</dd></div>
            <div><dt class="text-sm text-ink-3">Opened</dt><dd class="mt-1 font-medium">{{ current.openedAt | date: 'mediumDate' }}</dd></div>
            <div><dt class="text-sm text-ink-3">Target</dt><dd class="mt-1 font-medium" [class.text-danger-ink]="current.isOverdue && !current.transfer">{{ current.dueAt | date: 'mediumDate' }}</dd></div>
          </dl>
          <ol class="mt-4 grid list-none gap-2 p-0 sm:grid-cols-3 [&>li+li]:mt-0" aria-label="Case progress">
            @for (step of [
              { label: 'Rank replacement mentors', done: !!current.ranking },
              { label: 'Approve the handover', done: !!current.handover.approvedAt || !!current.transfer },
              { label: 'Transfer the mentee', done: !!current.transfer }
            ]; track step.label) {
              <li class="flex items-center gap-3 rounded-xl border border-line bg-surface px-4 py-3 text-sm font-medium">
                <span class="grid size-7 shrink-0 place-items-center rounded-full text-xs font-semibold"
                  [class.bg-success-soft]="step.done" [class.text-success-ink]="step.done"
                  [class.bg-surface-hover]="!step.done" [class.text-ink-2]="!step.done">
                  @if (step.done) { <talent-icon name="check" [size]="16" /> } @else { {{ $index + 1 }} }
                </span>
                <span>{{ step.label }}<span class="visually-hidden">{{ step.done ? ', done' : ', to do' }}</span></span>
              </li>
            }
          </ol>
        } @else {
          <h1>Reassignment case</h1>
        }
      </header>
      @if (error()) {
        <p class="notice error" role="alert">{{ error() }}</p>
      }
      @if (status()) {
        <p class="notice" role="status">{{ status() }}</p>
      }
      @if (detail(); as current) {
        <div class="two-column [overflow-wrap:anywhere]">
          <div class="stack-lg min-w-0">
            <section aria-labelledby="ranking-heading">
              <div class="section-header">
                <h2 id="ranking-heading">Replacement recommendations</h2>
                @if (!current.closedAt) {
                  <button type="button" [class.primary]="!current.ranking" [class.tertiary]="!!current.ranking"
                    class="small" [disabled]="busy()" (click)="rank()">
                    <talent-icon name="sparkles" [size]="16" />
                    {{ current.ranking ? 'Rank again' : 'Rank replacements' }}
                  </button>
                }
              </div>
              @if (current.ranking; as ranking) {
                <p class="mb-4 flex flex-wrap items-center gap-x-3 gap-y-1 text-sm text-ink-2">
                  <span class="inline-flex items-center gap-1.5 rounded-full bg-bob-soft px-2.5 py-1 text-xs font-medium text-bob-ink">
                    <talent-icon name="sparkles" [size]="16" /> Ranked by Bob</span>
                  <span>Ranked {{ ranking.createdAt | date: 'medium' }} with formula {{ ranking.formulaVersion }}.</span>
                </p>
                @if (ranking.candidates.length) {
                  <div class="table-wrap">
                    <table class="data-table" aria-label="Replacement recommendations">
                      <thead><tr><th scope="col">Rank</th><th scope="col">Mentor</th><th scope="col">Score</th></tr></thead>
                      <tbody>
                        @for (candidate of ranking.candidates; track candidate.mentorId) {
                          <tr>
                            <td>
                              <span class="inline-grid h-7 min-w-7 place-items-center rounded-full bg-bob-soft px-1.5 text-xs font-semibold text-bob-ink">#{{ candidate.rank }}</span>
                            </td>
                            <th scope="row" class="min-w-48 font-medium">
                              {{ candidate.mentorName }}
                              @if (declined(candidate)) { <span class="tag yellow ml-2">The mentee asked for another</span> }
                            </th>
                            <td class="w-40 min-w-32">
                              <span class="mb-1.5 block font-semibold tabular-nums text-bob-ink">{{ candidate.score | number: '1.2-2' }}</span>
                              <span class="block h-1.5 overflow-hidden rounded-full bg-surface-hover" aria-hidden="true">
                                <span class="block h-full max-w-full rounded-full bg-bob" [style.width.%]="candidate.score"></span></span>
                            </td>
                          </tr>
                        }
                      </tbody>
                    </table>
                  </div>
                } @else {
                  <div class="empty-state grid justify-items-start gap-3">
                    <span class="grid size-10 place-items-center rounded-lg bg-brand-soft text-brand-ink" aria-hidden="true">
                      <talent-icon name="users" />
                    </span>
                    <h3 class="m-0">No eligible mentor has an open slot.</h3>
                    <p class="m-0">Rank again after a mentor opens a slot or joins the program.</p>
                  </div>
                }
              } @else {
                <div class="empty-state grid justify-items-start gap-3">
                  <span class="grid size-10 place-items-center rounded-lg bg-brand-soft text-brand-ink" aria-hidden="true">
                    <talent-icon name="sparkles" />
                  </span>
                  <h3 class="m-0">No replacements ranked yet</h3>
                  @if (!current.closedAt) {
                    <p class="m-0">Select Rank replacements to score mentors with open slots against this mentee's profile.</p>
                  }
                </div>
              }
            </section>

            @if (!current.closedAt) {
              <section aria-labelledby="handover-heading">
                <div class="section-header">
                  <h2 id="handover-heading">Handover</h2>
                  <span class="tag" [class.green]="current.handover.approvedAt">{{ current.handover.approvedAt ? 'Approved ' + (current.handover.approvedAt | date: 'medium') : 'Not approved yet' }}</span>
                </div>
                <form class="tile" (ngSubmit)="saveHandover()">
                  <div class="field">
                    <label for="handover-goals">Mentee goals</label>
                    <textarea id="handover-goals" name="goals" [(ngModel)]="goals" rows="3" maxlength="2000"></textarea>
                  </div>
                  <div class="field">
                    <label for="handover-actions">Agreed next actions</label>
                    <textarea id="handover-actions" name="agreedNextActions" [(ngModel)]="agreedNextActions" rows="3" maxlength="2000"></textarea>
                  </div>
                  <div class="field">
                    <label for="handover-notes">Handover notes for the new mentor</label>
                    <textarea id="handover-notes" name="notes" [(ngModel)]="notes" rows="4" maxlength="4000"></textarea>
                  </div>
                  <div class="field rounded-xl border border-line bg-surface-2 p-4">
                    <label for="handover-private">Private notes</label>
                    <textarea id="handover-private" name="privateNotes" [(ngModel)]="privateNotes" rows="3" maxlength="4000"
                      aria-describedby="handover-private-help"></textarea>
                    <p id="handover-private-help" class="field-note">Only IBM Program Administrators can read private notes. They are never shared with mentors.</p>
                  </div>
                  <label class="choice items-start"><input class="mt-0.5" type="checkbox" name="approve" [(ngModel)]="approve" /> I reviewed this handover and approve sharing it with the new mentor</label>
                  <div class="button-row">
                    <button type="submit" class="primary" [disabled]="busy()">Save handover</button>
                  </div>
                </form>
              </section>
            }
          </div>

          <aside class="stack min-w-0" aria-label="Transfer">
            @if (current.transfer; as transfer) {
              <section class="tile grid gap-3" aria-labelledby="transfer-heading">
                <span class="grid size-10 place-items-center rounded-lg bg-success-soft text-success-ink" aria-hidden="true">
                  <talent-icon name="check" />
                </span>
                <h2 class="m-0 text-lg" id="transfer-heading">Transfer complete</h2>
                <p class="m-0 text-ink-2">{{ current.menteeName }} moved to {{ transfer.mentorName }} on {{ transfer.transferredAt | date: 'medium' }}.
                  The previous assignment with {{ current.departingMentorName }} is kept as history.</p>
              </section>
            } @else {
              <p class="notice info m-0">The previous assignment stays current until you complete the transfer.</p>
            }

            @if (current.recommendationRequests.length) {
              <section class="tile" aria-labelledby="requests-heading">
                <h2 class="text-lg" id="requests-heading">The mentee asked for a different recommendation</h2>
                <ul class="m-0 grid list-none gap-2 p-0 [&>li+li]:mt-0">
                  @for (request of current.recommendationRequests; track request.mentorId) {
                    <li class="rounded-lg bg-surface-2 px-3 py-2 text-sm">Instead of {{ request.mentorName }} ({{ request.requestedAt | date: 'medium' }}){{ request.concern ? ': ' + request.concern : '' }}</li>
                  }
                </ul>
                <p class="meta mt-3">Later rankings leave these mentors out.</p>
              </section>
            }

            @if (!current.closedAt && current.ranking?.candidates?.length) {
              <section class="tile" aria-labelledby="complete-heading">
                <h2 class="text-lg" id="complete-heading">Complete the transfer</h2>
                <form (ngSubmit)="transfer()">
                  <div class="field">
                    <label for="transfer-mentor">New mentor</label>
                    <select id="transfer-mentor" name="mentorId" [(ngModel)]="mentorId" required>
                      <option value="" disabled>Choose a mentor</option>
                      @for (candidate of current.ranking!.candidates; track candidate.mentorId) {
                        <option [value]="candidate.mentorId">{{ candidate.mentorName }} ({{ candidate.score | number: '1.2-2' }}){{ declined(candidate) ? ' · mentee asked for another' : '' }}</option>
                      }
                    </select>
                  </div>
                  <div class="field">
                    <label for="transfer-reason">Reason (required below {{ current.ranking!.lowScoreThreshold }})</label>
                    <textarea id="transfer-reason" name="reason" [(ngModel)]="reason" rows="2" maxlength="1000"></textarea>
                  </div>
                  <fieldset>
                    <legend>Copy staff on the transfer notice</legend>
                    <div class="choice-group">
                      @for (staff of current.staffRecipients; track staff.userId) {
                        <label class="choice items-start"><input class="mt-0.5" type="checkbox" [name]="'copy-' + staff.userId"
                          [ngModel]="copies.has(staff.userId)" (ngModelChange)="toggleCopy(staff.userId, $event)" />
                          {{ staff.userName }} ({{ staff.role === 'UniversityAdministrator' ? 'University Administrator' : 'IBM Program Administrator' }})</label>
                      } @empty {
                        <p class="meta">No staff to copy.</p>
                      }
                    </div>
                  </fieldset>
                  <p class="field-note">The mentee and both mentors are always notified. Staff get a copy only when selected.</p>
                  <div class="button-row">
                    <button type="submit" class="primary w-full" [disabled]="busy() || !mentorId">Complete transfer</button>
                  </div>
                </form>
              </section>
            }
          </aside>
        </div>
      } @else if (!error()) {
        <p class="meta" role="status">Loading the case…</p>
      }
    </section>
  `,
})
export class ReassignmentCasePage {
  private readonly api = inject(ReassignmentClient);
  private readonly router = inject(Router);
  private readonly caseId = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  readonly detail = signal<ReassignmentCaseDetail | null>(null);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly status = signal('');
  goals = '';
  agreedNextActions = '';
  notes = '';
  privateNotes = '';
  approve = false;
  mentorId = '';
  reason = '';
  readonly copies = new Set<string>();

  constructor() {
    void this.perform(async () => this.show(await firstValueFrom(this.api.readCase(this.caseId))),
      'The case could not be loaded.');
  }

  declined(candidate: RankedMentor): boolean {
    return this.detail()?.recommendationRequests.some(request => request.mentorId === candidate.mentorId) ?? false;
  }

  toggleCopy(userId: string, selected: boolean): void {
    if (selected) this.copies.add(userId);
    else this.copies.delete(userId);
  }

  rank(): Promise<void> {
    return this.perform(async () => {
      this.show(await firstValueFrom(this.api.rankReplacements(this.caseId)));
      this.mentorId = '';
      this.status.set('Replacement recommendations ranked.');
    }, 'Replacements could not be ranked.');
  }

  saveHandover(): Promise<void> {
    return this.perform(async () => {
      this.show(await firstValueFrom(this.api.saveHandover(this.caseId, {
        goals: this.goals, agreedNextActions: this.agreedNextActions, notes: this.notes,
        privateNotes: this.privateNotes, approve: this.approve,
      })));
      this.status.set(this.approve ? 'Handover approved.' : 'Handover saved. Approve it before the transfer.');
    }, 'The handover could not be saved.');
  }

  transfer(): Promise<void> {
    const ranking = this.detail()?.ranking;
    if (!ranking || !this.mentorId) return Promise.resolve();
    return this.perform(async () => {
      this.show(await firstValueFrom(this.api.transfer(this.caseId, {
        rankingId: ranking.rankingId, mentorId: this.mentorId, reason: this.reason.trim() || undefined,
        copyStaffIds: [...this.copies],
      })));
      this.status.set('Transfer complete. The mentee and both mentors were notified.');
    }, 'The transfer could not be completed. The previous assignment is unchanged.');
  }

  private show(detail: ReassignmentCaseDetail): void {
    this.detail.set(detail);
    this.goals = detail.handover.goals;
    this.agreedNextActions = detail.handover.agreedNextActions ?? '';
    this.notes = detail.handover.notes ?? '';
    this.privateNotes = detail.handover.privateNotes ?? '';
    this.approve = !!detail.handover.approvedAt;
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
        this.error.set('Your account cannot manage reassignment cases.');
      } else if (error instanceof ApiException && error.status === 404) {
        this.error.set('This reassignment case was not found.');
      } else if (error instanceof ApiException && error.status === 400) {
        const errors = (error.result as HttpValidationProblemDetails | undefined)?.errors ?? {};
        this.error.set(Object.values(errors).flat()[0] ?? fallback);
      } else if (error instanceof ApiException && error.status === 409) {
        this.error.set((error.result as ProblemDetails | undefined)?.title ?? fallback);
        const refreshed = await firstValueFrom(this.api.readCase(this.caseId)).catch(() => null);
        if (refreshed) this.detail.set(refreshed);
      } else {
        this.error.set(fallback);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
