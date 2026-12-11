import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import {
  ApiException, FlaggedComment, FlaggedCommentDetail, ProgramCommentSummary, ProgramFeedbackClient, ProgramFeedbackGroup,
  ProgramFeedbackResults,
} from '../api.generated';
import { eventApiErrors } from '../events/event-api-error';
import { Icon } from '../shell/icon';

const actionLabels: Record<string, string> = {
  FlaggedCommentViewed: 'Opened',
  FlaggedCommentReviewed: 'Marked reviewed',
};

// The IBM Program Administrator's program feedback view: combined results, flagged comments, and the AI summary.
// Opening a flagged comment shows the individual answer and is recorded in its access log.
@Component({
  imports: [DatePipe, DecimalPipe, Icon],
  template: `
    <section class="page">
      @if (state() === 'denied') {
        <header class="page-header">
          <h1>Access denied</h1>
          <p class="page-description">Only IBM Program Administrators can review program feedback.</p>
        </header>
      } @else if (state() === 'loading') {
        <p class="meta" role="status">Loading program feedback review…</p>
      } @else {
      <header class="page-header">
        <h1>Program feedback review</h1>
        <p class="page-description">
          Combined results from the end-of-program survey, comments flagged for follow-up, and an AI summary of comment themes.
        </p>
      </header>
      @if (status()) {
        <p class="notice" role="status">{{ status() }}</p>
      }
      @if (messages().length) {
        <div class="notice error" role="alert">
          @for (message of messages(); track $index) { <p>{{ message }}</p> }
        </div>
      }

      <section class="page-section" aria-labelledby="results-heading">
        <div class="section-header">
          <div>
            <h2 id="results-heading">Results</h2>
            @if (results(); as report) {
              <p class="mt-1 text-sm text-ink-2">{{ report.invited }} invited. Groups with fewer than five responses are not shown.</p>
            }
          </div>
        </div>
        @if (results(); as report) {
          <div class="stack">
            <div class="stat-grid">
              <div class="stat">
                <span class="stat-label">Invited</span>
                <span class="stat-value">{{ report.invited }}</span>
              </div>
              @if (report.overall.suppressed) {
                <div class="stat">
                  <span class="stat-label">All respondents</span>
                  <span class="tag mt-3">Not enough responses</span>
                </div>
              } @else {
                <div class="stat">
                  <span class="stat-label">Responses</span>
                  <span class="stat-value">{{ report.overall.responses }}</span>
                </div>
                <div class="stat">
                  <span class="stat-label">Program rating</span>
                  <span class="stat-value">{{ report.overall.averageProgramRating | number:'1.1-1' }}<span class="text-base font-normal text-ink-2"> / 5</span></span>
                  <div class="mt-3 h-1.5 overflow-hidden rounded-full bg-surface-hover" aria-hidden="true">
                    <div class="h-full rounded-full bg-brand" [style.width.%]="(report.overall.averageProgramRating ?? 0) / 5 * 100"></div>
                  </div>
                </div>
                <div class="stat">
                  <span class="stat-label">Would recommend</span>
                  <span class="stat-value">{{ report.overall.recommendPercent | number:'1.0-0' }}%</span>
                  <div class="mt-3 h-1.5 overflow-hidden rounded-full bg-surface-hover" aria-hidden="true">
                    <div class="h-full rounded-full bg-brand" [style.width.%]="report.overall.recommendPercent"></div>
                  </div>
                </div>
              }
            </div>
            <div class="table-wrap">
              <table class="data-table" aria-label="Program feedback results">
                <thead>
                  <tr><th scope="col">Group</th><th scope="col" class="numeric">Responses</th><th scope="col" class="numeric">Program rating</th>
                    <th scope="col" class="numeric">Match satisfaction</th><th scope="col" class="numeric">Satisfied matches</th><th scope="col" class="numeric">Would recommend</th></tr>
                </thead>
                <tbody>
                  @for (row of groups(report); track row.label) {
                    <tr>
                      <th scope="row" class="font-medium">{{ row.label }}</th>
                      @if (row.group.suppressed) {
                        <td colspan="5" class="text-ink-3">Not enough responses</td>
                      } @else {
                        <td class="numeric">{{ row.group.responses }}</td>
                        <td class="numeric">{{ row.group.averageProgramRating | number:'1.1-1' }}</td>
                        <td class="numeric">{{ row.group.averageMatchSatisfaction === undefined ? '–' : (row.group.averageMatchSatisfaction | number:'1.1-1') }}</td>
                        <td class="numeric">{{ row.group.matchSatisfiedPercent === undefined ? '–' : (row.group.matchSatisfiedPercent | number:'1.1-1') + '%' }}</td>
                        <td class="numeric">{{ row.group.recommendPercent | number:'1.1-1' }}%</td>
                      }
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          </div>
        } @else if (!messages().length) {
          <p class="meta" role="status">Loading results…</p>
        }
      </section>

      <section class="page-section" aria-labelledby="flags-heading">
        <div class="section-header">
          <div>
            <h2 id="flags-heading">Flagged comments</h2>
            <p class="mt-1 text-sm text-ink-2">Comments that mention safety, harassment, discrimination, or misconduct. Opening a comment is recorded.</p>
          </div>
        </div>
        @if (flags(); as list) {
          @if (list.length) {
            <ul class="tile-list">
              @for (flag of list; track flag.id) {
                <li>
                  <article class="grid gap-3 rounded-xl border border-line bg-surface p-5" [attr.aria-label]="'Flagged comment from ' + flag.flaggedAt">
                    <div class="flex items-start gap-4">
                      <span class="grid size-10 shrink-0 place-items-center rounded-lg" aria-hidden="true"
                        [class.bg-danger-soft]="flag.status === 'Open'" [class.text-danger-ink]="flag.status === 'Open'"
                        [class.bg-surface-hover]="flag.status !== 'Open'" [class.text-ink-2]="flag.status !== 'Open'">
                        <talent-icon name="flag" />
                      </span>
                      <div class="grid min-w-0 flex-1 gap-1.5">
                        <div class="flex flex-wrap items-center justify-between gap-2">
                          <div class="cluster">
                            @for (category of flag.categories; track category) {
                              <span class="tag yellow">{{ category }}</span>
                            }
                          </div>
                          <span class="tag" [class.red]="flag.status === 'Open'" [class.green]="flag.status === 'Reviewed'">{{ flag.status }}</span>
                        </div>
                        <p class="meta">{{ flag.respondentRole }} · Flagged {{ flag.flaggedAt | date:'medium' }}</p>
                      </div>
                    </div>
                    @if (opened()?.id === flag.id) {
                      @if (opened(); as detail) {
                        <div class="mt-2 grid gap-5 border-t border-line pt-5">
                          <blockquote class="m-0 whitespace-pre-wrap rounded-r-lg border-l-4 border-line-strong bg-surface-2 px-4 py-3">{{ detail.comment }}</blockquote>
                          <p class="m-0 text-sm text-ink-2">Mentor: {{ detail.mentorName }}@if (detail.menteeName) { · Mentee: {{ detail.menteeName }} }</p>
                          @if (detail.reviewedAt) {
                            <p class="notice m-0">Reviewed by {{ detail.reviewedBy }} on {{ detail.reviewedAt | date:'medium' }}@if (detail.reviewNote) {: {{ detail.reviewNote }} }</p>
                          } @else {
                            <div class="field mb-0">
                              <label [for]="'review-note-' + detail.id">Review note (optional)</label>
                              <textarea [id]="'review-note-' + detail.id" rows="3" maxlength="1000" [value]="note()" (input)="note.set($any($event.target).value)"></textarea>
                            </div>
                            <div>
                              <button type="button" class="primary" [disabled]="busy()" (click)="review(detail)">Mark reviewed</button>
                            </div>
                          }
                          <div>
                            <h4 class="mb-2">Access log</h4>
                            <ul class="m-0 grid list-none gap-1.5 p-0 text-sm text-ink-2" aria-label="Access log">
                              @for (entry of detail.accessLog; track $index) {
                                <li class="mt-0 flex gap-2">
                                  <talent-icon name="clock" [size]="16" class="mt-0.5 text-ink-3" />
                                  <span>{{ actionLabel(entry.action) }} by {{ entry.administratorName }} on {{ entry.occurredAt | date:'medium' }}</span>
                                </li>
                              }
                            </ul>
                          </div>
                        </div>
                      }
                    } @else {
                      <div class="sm:pl-14">
                        <button type="button" class="tertiary small" [disabled]="busy()" (click)="open(flag)">Open comment</button>
                      </div>
                    }
                  </article>
                </li>
              }
            </ul>
          } @else {
            <div class="empty-state grid justify-items-center gap-3 text-center">
              <span class="grid size-12 place-items-center rounded-xl bg-brand-soft text-brand-ink" aria-hidden="true">
                <talent-icon name="flag" [size]="24" />
              </span>
              <h3 class="m-0 text-lg">No flagged comments</h3>
              <p class="m-0 max-w-md">Comments that need follow-up appear here, and you are notified when one arrives.</p>
            </div>
          }
        } @else if (!messages().length) {
          <p class="meta" role="status">Loading flagged comments…</p>
        }
      </section>

      <section class="page-section" aria-labelledby="summary-heading">
        <div class="section-header">
          <div>
            <h2 id="summary-heading">Comment summary</h2>
            <p class="mt-1 text-sm text-ink-2">Names, emails, and phone numbers are removed before comments are sent to Bob. A summary needs at least five comments.</p>
          </div>
          <button type="button" class="secondary small" [disabled]="busy()" (click)="summarize()">
            <talent-icon name="sparkles" [size]="16" class="text-bob-ink" />Summarize comments
          </button>
        </div>
        @if (summary(); as result) {
          <article class="grid gap-6 rounded-2xl border border-bob/30 bg-bob-soft p-5 sm:p-6" aria-label="Comment summary">
            <div class="flex items-start gap-4">
              <span class="grid size-10 shrink-0 place-items-center rounded-lg bg-bob text-on-brand" aria-hidden="true">
                <talent-icon name="sparkles" />
              </span>
              <div class="grid gap-1">
                <p class="m-0 text-sm font-semibold text-bob-ink">AI-generated summary · {{ result.modelVersion }}</p>
                <p class="m-0 text-sm text-ink-2">Based on {{ result.commentCount }} comments. {{ result.redactionCount }} personal details were removed first.</p>
              </div>
            </div>
            <div class="grid gap-3">
              <div class="grid grid-cols-3 gap-3">
                <div class="rounded-xl bg-surface p-4"><span class="stat-label">Positive</span><span class="stat-value text-2xl">{{ result.positive }}</span></div>
                <div class="rounded-xl bg-surface p-4"><span class="stat-label">Neutral</span><span class="stat-value text-2xl">{{ result.neutral }}</span></div>
                <div class="rounded-xl bg-surface p-4"><span class="stat-label">Negative</span><span class="stat-value text-2xl">{{ result.negative }}</span></div>
              </div>
              <div class="flex h-2 gap-0.5 overflow-hidden rounded-full bg-surface" aria-hidden="true">
                <div class="bg-success" [style.width.%]="share(result, result.positive)"></div>
                <div class="bg-line-strong" [style.width.%]="share(result, result.neutral)"></div>
                <div class="bg-danger" [style.width.%]="share(result, result.negative)"></div>
              </div>
            </div>
            <div>
              <h3 class="mb-3">Themes</h3>
              <ul class="m-0 grid list-none gap-2 p-0" aria-label="Themes">
                @for (theme of result.themes; track theme) {
                  <li class="mt-0 flex gap-3 rounded-lg bg-surface px-4 py-3 text-sm">
                    <span class="mt-1.5 size-2 shrink-0 rounded-full bg-bob" aria-hidden="true"></span>{{ theme }}
                  </li>
                } @empty {
                  <li class="mt-0 rounded-lg bg-surface px-4 py-3 text-sm text-ink-2">No recurring themes.</li>
                }
              </ul>
            </div>
          </article>
        } @else {
          <div class="grid justify-items-center gap-3 rounded-xl border border-dashed border-bob/40 bg-surface px-6 py-10 text-center text-ink-2">
            <span class="grid size-12 place-items-center rounded-xl bg-bob-soft text-bob-ink" aria-hidden="true">
              <talent-icon name="sparkles" [size]="24" />
            </span>
            <h3 class="m-0 text-lg">No summary yet</h3>
            <p class="m-0 max-w-md">Select Summarize comments and Bob groups the survey comments into themes and counts their tone.</p>
          </div>
        }
      </section>
      }
    </section>
  `,
})
export class ProgramFeedbackReviewPage {
  private readonly api = inject(ProgramFeedbackClient);
  private readonly router = inject(Router);

  readonly results = signal<ProgramFeedbackResults | null>(null);
  readonly flags = signal<FlaggedComment[] | null>(null);
  readonly opened = signal<FlaggedCommentDetail | null>(null);
  readonly summary = signal<ProgramCommentSummary | null>(null);
  readonly note = signal('');
  readonly state = signal<'loading' | 'ready' | 'denied'>('loading');
  readonly busy = signal(false);
  readonly status = signal('');
  readonly messages = signal<string[]>([]);

  constructor() {
    void this.load();
  }

  private async load(): Promise<void> {
    try {
      this.results.set(await firstValueFrom(this.api.results()));
      this.flags.set(await firstValueFrom(this.api.listFlags()));
      this.state.set('ready');
    } catch (error) {
      if (error instanceof ApiException && error.status === 403) {
        this.state.set('denied');
      } else {
        this.state.set('ready');
        this.messages.set(await eventApiErrors(this.router, error, 'Could not load program feedback. Refresh to try again.'));
      }
    }
  }

  groups(report: ProgramFeedbackResults): { label: string; group: ProgramFeedbackGroup }[] {
    return [
      { label: 'All respondents', group: report.overall },
      { label: 'Mentees', group: report.mentees },
      { label: 'Mentors', group: report.mentors },
    ];
  }

  /** The share of summarized comments with one tone, as a percentage for the tone bar. */
  share(summary: ProgramCommentSummary, count: number): number {
    const total = summary.positive + summary.neutral + summary.negative;
    return total ? count / total * 100 : 0;
  }

  actionLabel(action: string): string {
    return actionLabels[action] ?? action;
  }

  async open(flag: FlaggedComment): Promise<void> {
    await this.run(async () => {
      this.opened.set(await firstValueFrom(this.api.openFlag(flag.id)));
      this.note.set('');
    }, 'Could not open the comment. Try again.');
  }

  async review(detail: FlaggedCommentDetail): Promise<void> {
    await this.run(async () => {
      this.opened.set(await firstValueFrom(this.api.reviewFlag(detail.id, { note: this.note().trim() || undefined })));
      this.flags.set(await firstValueFrom(this.api.listFlags()));
      this.status.set('Flagged comment marked reviewed.');
    }, 'Could not mark the comment reviewed. Try again.');
  }

  async summarize(): Promise<void> {
    await this.run(async () => {
      this.summary.set(await firstValueFrom(this.api.summarize()));
      this.status.set('Comment summary created.');
    }, 'Could not summarize comments. Try again.');
  }

  private async run(action: () => Promise<void>, fallback: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.messages.set([]);
    this.status.set('');
    try {
      await action();
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, fallback));
    } finally {
      this.busy.set(false);
    }
  }
}
