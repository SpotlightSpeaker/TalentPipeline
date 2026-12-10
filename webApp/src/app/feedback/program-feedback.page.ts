import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiException, ProgramFeedbackClient, ProgramFeedbackSurvey } from '../api.generated';
import { eventApiErrors } from '../events/event-api-error';
import { Icon } from '../shell/icon';

type RatingKey = 'programRating' | 'matchSatisfaction' | 'careerGoals';

interface Answers {
  programRating: number | null;
  matchSatisfaction: number | null;
  careerGoals: number | null;
  wouldRecommend: boolean | null;
  comments: string;
}

/// The end-of-program survey for a mentor or mentee. Each invitation is answered once.
@Component({
  imports: [DatePipe, Icon, RouterLink],
  template: `
    <section class="page">
      <header class="page-header">
        @if (!showList) {
          <a class="mb-5 inline-flex items-center gap-1.5 text-sm font-medium" routerLink="/program-feedback">
            <talent-icon name="arrow-left" [size]="16" />All program surveys
          </a>
        }
        @if (selected(); as survey) {
          <p class="eyebrow">Program feedback</p>
          <h1>Mentorship program feedback</h1>
          <p class="page-description">
            @if (survey.status === 'Open') { A few quick questions about your mentorship. Closes {{ survey.closesAt | date:'medium' }}. }
            @else if (survey.status === 'Submitted') { Submitted {{ survey.submittedAt | date:'medium' }}. }
            @else { Closed {{ survey.closesAt | date:'medium' }}. }
          </p>
        } @else {
          <h1>Program feedback</h1>
          <p class="page-description">Tell the program how your mentorship worked for you once it is completed.</p>
        }
      </header>

      @if (confirmation()) {
        <p class="notice" role="status">{{ confirmation() }}</p>
      }
      @if (messages().length) {
        <div class="notice error" role="alert">
          @for (message of messages(); track $index) { <p>{{ message }}</p> }
        </div>
      }

      @if (selected(); as survey) {
        @if (survey.status === 'Open') {
          <form class="max-w-3xl rounded-2xl border border-line bg-surface" (submit)="$event.preventDefault(); submit(survey)">
            <div class="px-5 pt-5 sm:px-8 sm:pt-8">
              <p class="notice info m-0 flex max-w-none gap-3">
                <talent-icon name="lock" [size]="18" class="mt-px text-brand-ink" />
                <span>
                  Mentors see only combined results. Program administrators can see individual answers only when they
                  review a serious concern, and each such access is recorded.
                </span>
              </p>
            </div>
            <!-- Progress stays in view under the shell header while the survey scrolls. -->
            <div class="sticky top-(--header-height) z-10 grid gap-2 border-b border-line bg-surface px-5 py-4 sm:px-8">
              <p class="m-0 text-sm font-medium text-ink-2">{{ answeredCount(survey) }} of {{ questions(survey).length + 1 }} required questions answered</p>
              <div class="h-2 overflow-hidden rounded-full bg-surface-hover" aria-hidden="true">
                <div class="h-full rounded-full transition-[width] duration-150 ease-productive"
                  [class.bg-brand]="answeredCount(survey) !== questions(survey).length + 1"
                  [class.bg-success]="answeredCount(survey) === questions(survey).length + 1"
                  [style.width.%]="answeredCount(survey) / (questions(survey).length + 1) * 100"></div>
              </div>
            </div>
            <div class="px-5 pb-6 sm:px-8 sm:pb-8">
              @for (question of questions(survey); track question.key; let index = $index; let count = $count) {
                <fieldset class="m-0 border-b border-line py-6">
                  <legend class="float-left mb-4 w-full p-0 text-base font-semibold text-ink">
                    <span class="mb-1 block text-xs font-medium text-ink-3" aria-hidden="true">Question {{ index + 1 }} of {{ count + 1 }}</span>
                    {{ question.label }} <span class="text-sm font-normal text-ink-3">(required)</span>
                  </legend>
                  <!-- Each radio covers its whole choice, so the choice is the tap target and the radio keeps its name and keys. -->
                  <div class="clear-both grid gap-2 sm:grid-cols-5">
                    @for (option of scale; track option.value) {
                      <label class="group relative flex min-h-12 items-center gap-3 rounded-xl border border-line-strong bg-surface px-4 py-2 text-ink transition-colors hover:border-brand hover:bg-surface-hover has-checked:border-brand has-checked:bg-brand-soft has-checked:shadow-[inset_0_0_0_1px_var(--brand)] has-focus-visible:outline-2 has-focus-visible:outline-offset-2 has-focus-visible:outline-(--focus) sm:min-h-20 sm:flex-col sm:justify-center sm:gap-1 sm:px-2 sm:text-center">
                        <input class="absolute inset-0 m-0 size-full cursor-pointer opacity-0" type="radio" [name]="question.key" [value]="option.value"
                          [checked]="answers()[question.key] === option.value" (change)="setRating(question.key, option.value)" />
                        <span class="min-w-5 text-xl/none font-semibold tabular-nums text-ink-2 group-has-checked:text-brand-ink sm:text-2xl/none">{{ option.value }}</span><span class="sr-only"> – </span>
                        <span class="text-sm font-medium group-has-checked:text-brand-ink">{{ option.label }}</span>
                      </label>
                    }
                  </div>
                </fieldset>
              }
              <fieldset class="m-0 border-b border-line py-6">
                <legend class="float-left mb-4 w-full p-0 text-base font-semibold text-ink">
                  <span class="mb-1 block text-xs font-medium text-ink-3" aria-hidden="true">Question {{ questions(survey).length + 1 }} of {{ questions(survey).length + 1 }}</span>
                  Would you recommend the program? <span class="text-sm font-normal text-ink-3">(required)</span>
                </legend>
                <div class="clear-both grid max-w-xs grid-cols-2 gap-2">
                  <label class="group relative flex min-h-12 items-center gap-3 rounded-xl border border-line-strong bg-surface px-4 py-2 text-ink transition-colors hover:border-brand hover:bg-surface-hover has-checked:border-brand has-checked:bg-brand-soft has-checked:shadow-[inset_0_0_0_1px_var(--brand)] has-focus-visible:outline-2 has-focus-visible:outline-offset-2 has-focus-visible:outline-(--focus) justify-center text-center">
                    <input class="absolute inset-0 m-0 size-full cursor-pointer opacity-0" type="radio" name="wouldRecommend"
                      [checked]="answers().wouldRecommend === true" (change)="setRecommend(true)" />
                    <span class="text-sm font-medium group-has-checked:text-brand-ink">Yes</span>
                  </label>
                  <label class="group relative flex min-h-12 items-center gap-3 rounded-xl border border-line-strong bg-surface px-4 py-2 text-ink transition-colors hover:border-brand hover:bg-surface-hover has-checked:border-brand has-checked:bg-brand-soft has-checked:shadow-[inset_0_0_0_1px_var(--brand)] has-focus-visible:outline-2 has-focus-visible:outline-offset-2 has-focus-visible:outline-(--focus) justify-center text-center">
                    <input class="absolute inset-0 m-0 size-full cursor-pointer opacity-0" type="radio" name="wouldRecommend"
                      [checked]="answers().wouldRecommend === false" (change)="setRecommend(false)" />
                    <span class="text-sm font-medium group-has-checked:text-brand-ink">No</span>
                  </label>
                </div>
              </fieldset>
              <div class="field mb-0 mt-6">
                <label for="program-comments">Comments (optional)</label>
                <textarea id="program-comments" name="comments" rows="4" maxlength="1000" [value]="answers().comments"
                  aria-describedby="program-comments-note" (input)="setComments($any($event.target).value)"></textarea>
                <p id="program-comments-note" class="field-note">
                  If you describe a safety concern, harassment, discrimination, or misconduct, a program administrator will
                  follow up.
                </p>
              </div>
              <div class="mt-8 flex flex-wrap items-center justify-between gap-4">
                <p class="field-note">You can submit this survey once. Submitted answers cannot be changed.</p>
                <button type="submit" class="primary" [disabled]="busy()">Submit feedback</button>
              </div>
            </div>
          </form>
        } @else if (!confirmation()) {
          <p class="notice info" role="status">
            {{ survey.status === 'Submitted' ? 'You already submitted this survey.' : 'This survey has closed.' }}
          </p>
        }
      } @else if (showList) {
        @if (surveys(); as list) {
          @if (list.length) {
            <ul class="tile-list max-w-4xl">
              @for (survey of list; track survey.id) {
                <li>
                  <article class="flex gap-4 rounded-xl border border-line bg-surface p-5">
                    <span class="grid size-10 shrink-0 place-items-center rounded-lg bg-brand-soft text-brand-ink" aria-hidden="true">
                      <talent-icon name="star" />
                    </span>
                    <div class="flex min-w-0 flex-1 flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
                      <div class="grid min-w-0 gap-1">
                        <div class="flex flex-wrap items-center gap-x-3 gap-y-1">
                          <h2 class="m-0 text-base/snug">{{ title(survey) }}</h2>
                          <span class="tag" [class.blue]="survey.status === 'Open'" [class.green]="survey.status === 'Submitted'">{{ survey.status === 'Expired' ? 'Closed' : survey.status }}</span>
                        </div>
                        <p class="meta">
                          @if (survey.status === 'Open') { Closes {{ survey.closesAt | date:'medium' }} }
                          @else if (survey.status === 'Submitted') { Submitted {{ survey.submittedAt | date:'medium' }} }
                          @else { Closed {{ survey.closesAt | date:'medium' }} }
                        </p>
                      </div>
                      @if (survey.status === 'Open') {
                        <a class="primary small shrink-0 self-start sm:self-center" [routerLink]="['/program-feedback', survey.id]">
                          Give feedback<span class="sr-only">: {{ title(survey) }}</span>
                        </a>
                      }
                    </div>
                  </article>
                </li>
              }
            </ul>
          } @else {
            <div class="empty-state grid max-w-4xl justify-items-center gap-3 text-center">
              <span class="grid size-12 place-items-center rounded-xl bg-brand-soft text-brand-ink" aria-hidden="true">
                <talent-icon name="star" [size]="24" />
              </span>
              <h2 class="m-0 text-lg">No program surveys yet</h2>
              <p class="m-0 max-w-md">A survey arrives when your mentorship program is completed. Check your notifications for the invitation.</p>
              <a class="secondary mt-1" routerLink="/notifications">Open notifications</a>
            </div>
          }
        } @else if (!messages().length) {
          <p class="meta" role="status">Loading surveys…</p>
        }
      }
    </section>
  `,
})
export class ProgramFeedbackPage {
  private readonly api = inject(ProgramFeedbackClient);
  private readonly router = inject(Router);
  private readonly selectedId = inject(ActivatedRoute).snapshot.paramMap.get('id');

  readonly scale = [
    { value: 1, label: 'Poor' }, { value: 2, label: 'Fair' }, { value: 3, label: 'Good' },
    { value: 4, label: 'Very good' }, { value: 5, label: 'Excellent' },
  ];
  readonly surveys = signal<ProgramFeedbackSurvey[] | null>(null);
  readonly selected = computed(() => this.surveys()?.find(survey => survey.id === this.selectedId) ?? null);
  readonly answers = signal<Answers>({ programRating: null, matchSatisfaction: null, careerGoals: null, wouldRecommend: null, comments: '' });
  readonly busy = signal(false);
  readonly messages = signal<string[]>([]);
  readonly confirmation = signal('');
  readonly showList = !this.selectedId;

  constructor() {
    void this.load();
  }

  private async load(): Promise<void> {
    try {
      this.surveys.set(await firstValueFrom(this.api.list()));
      if (this.selectedId && !this.selected()) this.messages.set(['This survey is not available to your account.']);
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, 'Could not load your surveys. Refresh to try again.'));
    }
  }

  title(survey: ProgramFeedbackSurvey): string {
    return survey.matchPartnerName ? `Mentorship program with ${survey.matchPartnerName}` : 'Mentorship program';
  }

  questions(survey: ProgramFeedbackSurvey): { key: RatingKey; label: string }[] {
    return [
      { key: 'programRating', label: 'Overall program rating' },
      ...(survey.asksMatchSatisfaction
        ? [{ key: 'matchSatisfaction' as const, label: `How satisfied were you with your match with ${survey.matchPartnerName}?` }]
        : []),
      { key: 'careerGoals', label: 'Did the program help your career goals?' },
    ];
  }

  answeredCount(survey: ProgramFeedbackSurvey): number {
    const answers = this.answers();
    return this.questions(survey).filter(question => answers[question.key] !== null).length
      + (answers.wouldRecommend === null ? 0 : 1);
  }

  setRating(key: RatingKey, value: number): void {
    this.answers.update(answers => ({ ...answers, [key]: value }));
  }

  setRecommend(value: boolean): void {
    this.answers.update(answers => ({ ...answers, wouldRecommend: value }));
  }

  setComments(value: string): void {
    this.answers.update(answers => ({ ...answers, comments: value }));
  }

  async submit(survey: ProgramFeedbackSurvey): Promise<void> {
    if (this.busy()) return;
    const answers = this.answers();
    const missing = this.questions(survey).filter(question => answers[question.key] === null)
      .map(question => question.key === 'matchSatisfaction' ? 'Rate your match.' : `Answer "${question.label}".`);
    if (answers.wouldRecommend === null) missing.push('Say whether you would recommend the program.');
    if (missing.length) {
      this.messages.set(missing);
      return;
    }

    this.busy.set(true);
    this.messages.set([]);
    try {
      await firstValueFrom(this.api.submit(survey.id, {
        programRating: answers.programRating!,
        matchSatisfaction: survey.asksMatchSatisfaction ? answers.matchSatisfaction! : undefined,
        careerGoals: answers.careerGoals!,
        wouldRecommend: answers.wouldRecommend!,
        comments: answers.comments.trim() || undefined,
      }));
      this.confirmation.set('Thank you. Your feedback was submitted and cannot be changed.');
    } catch (error) {
      this.messages.set(error instanceof ApiException && error.status === 404
        ? ['This survey is not available to your account.']
        : await eventApiErrors(this.router, error, 'Could not submit your feedback. Try again.'));
    } finally {
      this.busy.set(false);
      try {
        this.surveys.set(await firstValueFrom(this.api.list()));
      } catch {
        // Keep the current view; the next load shows the latest status.
      }
    }
  }
}
