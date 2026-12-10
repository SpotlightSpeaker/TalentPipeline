import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiException, MeetingFeedbackClient, MeetingFeedbackSurvey } from '../api.generated';
import { eventApiErrors } from '../events/event-api-error';
import { Icon } from '../shell/icon';

interface Answers {
  meetingValue: number | null;
  goalsAchieved: 'Yes' | 'Partly' | 'No' | null;
  nextActionsDefined: boolean | null;
  notes: string;
}

// The mentee's check-in survey for a reported mentorship meeting.
@Component({
  imports: [DatePipe, Icon, RouterLink],
  template: `
    <section class="page">
      <header class="page-header">
        @if (!showList) {
          <a class="mb-5 inline-flex items-center gap-1.5 text-sm font-medium" routerLink="/feedback/meetings">
            <talent-icon name="arrow-left" [size]="16" />All check-ins
          </a>
        }
        @if (selected(); as survey) {
          <p class="eyebrow">Meeting check-in</p>
          <h1>Meeting with {{ survey.mentorName }} on {{ survey.meetingHeldAt | date:'medium' }}</h1>
          <p class="page-description">
            @if (survey.status === 'Open') { Three quick questions about this meeting. Closes {{ survey.closesAt | date:'medium' }}. }
            @else if (survey.status === 'Submitted') { Submitted {{ survey.submittedAt | date:'medium' }}. }
            @else { Closed {{ survey.closesAt | date:'medium' }}. }
          </p>
        } @else {
          <h1>Meeting check-ins</h1>
          <p class="page-description">Tell the program how each mentorship meeting went. A check-in takes under a minute.</p>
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
                  Your mentor sees only combined results from several check-ins, never your individual answers. Program
                  administrators can see individual answers only when they review a serious concern, and each such access
                  is recorded.
                </span>
              </p>
            </div>
            <!-- Progress stays in view under the shell header while the survey scrolls. -->
            <div class="sticky top-(--header-height) z-10 grid gap-2 border-b border-line bg-surface px-5 py-4 sm:px-8">
              <p class="m-0 text-sm font-medium text-ink-2">{{ answeredCount() }} of 3 required questions answered</p>
              <div class="h-2 overflow-hidden rounded-full bg-surface-hover" aria-hidden="true">
                <div class="h-full rounded-full transition-[width] duration-150 ease-productive"
                  [class.bg-brand]="answeredCount() !== 3" [class.bg-success]="answeredCount() === 3"
                  [style.width.%]="answeredCount() / 3 * 100"></div>
              </div>
            </div>
            <div class="px-5 pb-6 sm:px-8 sm:pb-8">
              <fieldset class="m-0 border-b border-line py-6">
                <legend class="float-left mb-4 w-full p-0 text-base font-semibold text-ink">
                  <span class="mb-1 block text-xs font-medium text-ink-3" aria-hidden="true">Question 1 of 3</span>
                  Was the meeting valuable? <span class="text-sm font-normal text-ink-3">(required)</span>
                </legend>
                <!-- Each radio covers its whole choice, so the choice is the tap target and the radio keeps its name and keys. -->
                <div class="clear-both grid gap-2 sm:grid-cols-5">
                  @for (option of scale; track option.value) {
                    <label class="group relative flex min-h-12 items-center gap-3 rounded-xl border border-line-strong bg-surface px-4 py-2 text-ink transition-colors hover:border-brand hover:bg-surface-hover has-checked:border-brand has-checked:bg-brand-soft has-checked:shadow-[inset_0_0_0_1px_var(--brand)] has-focus-visible:outline-2 has-focus-visible:outline-offset-2 has-focus-visible:outline-(--focus) sm:min-h-20 sm:flex-col sm:justify-center sm:gap-1 sm:px-2 sm:text-center">
                      <input class="absolute inset-0 m-0 size-full cursor-pointer opacity-0" type="radio" name="meetingValue"
                        [checked]="answers().meetingValue === option.value" (change)="set('meetingValue', option.value)" />
                      <span class="min-w-5 text-xl/none font-semibold tabular-nums text-ink-2 group-has-checked:text-brand-ink sm:text-2xl/none">{{ option.value }}</span><span class="sr-only"> – </span>
                      <span class="text-sm font-medium group-has-checked:text-brand-ink">{{ option.label }}</span>
                    </label>
                  }
                </div>
              </fieldset>
              <fieldset class="m-0 border-b border-line py-6">
                <legend class="float-left mb-4 w-full p-0 text-base font-semibold text-ink">
                  <span class="mb-1 block text-xs font-medium text-ink-3" aria-hidden="true">Question 2 of 3</span>
                  Were your goals for the meeting achieved? <span class="text-sm font-normal text-ink-3">(required)</span>
                </legend>
                <div class="clear-both grid max-w-md grid-cols-3 gap-2">
                  @for (option of goals; track option) {
                    <label class="group relative flex min-h-12 items-center gap-3 rounded-xl border border-line-strong bg-surface px-4 py-2 text-ink transition-colors hover:border-brand hover:bg-surface-hover has-checked:border-brand has-checked:bg-brand-soft has-checked:shadow-[inset_0_0_0_1px_var(--brand)] has-focus-visible:outline-2 has-focus-visible:outline-offset-2 has-focus-visible:outline-(--focus) justify-center text-center">
                      <input class="absolute inset-0 m-0 size-full cursor-pointer opacity-0" type="radio" name="goalsAchieved"
                        [checked]="answers().goalsAchieved === option" (change)="set('goalsAchieved', option)" />
                      <span class="text-sm font-medium group-has-checked:text-brand-ink">{{ option }}</span>
                    </label>
                  }
                </div>
              </fieldset>
              <fieldset class="m-0 border-b border-line py-6">
                <legend class="float-left mb-4 w-full p-0 text-base font-semibold text-ink">
                  <span class="mb-1 block text-xs font-medium text-ink-3" aria-hidden="true">Question 3 of 3</span>
                  Were next actions defined? <span class="text-sm font-normal text-ink-3">(required)</span>
                </legend>
                <div class="clear-both grid max-w-xs grid-cols-2 gap-2">
                  <label class="group relative flex min-h-12 items-center gap-3 rounded-xl border border-line-strong bg-surface px-4 py-2 text-ink transition-colors hover:border-brand hover:bg-surface-hover has-checked:border-brand has-checked:bg-brand-soft has-checked:shadow-[inset_0_0_0_1px_var(--brand)] has-focus-visible:outline-2 has-focus-visible:outline-offset-2 has-focus-visible:outline-(--focus) justify-center text-center">
                    <input class="absolute inset-0 m-0 size-full cursor-pointer opacity-0" type="radio" name="nextActionsDefined"
                      [checked]="answers().nextActionsDefined === true" (change)="set('nextActionsDefined', true)" />
                    <span class="text-sm font-medium group-has-checked:text-brand-ink">Yes</span>
                  </label>
                  <label class="group relative flex min-h-12 items-center gap-3 rounded-xl border border-line-strong bg-surface px-4 py-2 text-ink transition-colors hover:border-brand hover:bg-surface-hover has-checked:border-brand has-checked:bg-brand-soft has-checked:shadow-[inset_0_0_0_1px_var(--brand)] has-focus-visible:outline-2 has-focus-visible:outline-offset-2 has-focus-visible:outline-(--focus) justify-center text-center">
                    <input class="absolute inset-0 m-0 size-full cursor-pointer opacity-0" type="radio" name="nextActionsDefined"
                      [checked]="answers().nextActionsDefined === false" (change)="set('nextActionsDefined', false)" />
                    <span class="text-sm font-medium group-has-checked:text-brand-ink">No</span>
                  </label>
                </div>
              </fieldset>
              <div class="field mb-0 mt-6">
                <label for="check-in-notes">Notes (optional)</label>
                <textarea id="check-in-notes" name="notes" rows="3" maxlength="1000" [value]="answers().notes"
                  (input)="set('notes', $any($event.target).value)"></textarea>
              </div>
              <div class="mt-8 flex flex-wrap items-center justify-between gap-4">
                <p class="field-note">You can submit this check-in once. Submitted answers cannot be changed.</p>
                <button type="submit" class="primary" [disabled]="busy()">Submit check-in</button>
              </div>
            </div>
          </form>
        } @else if (!confirmation()) {
          <p class="notice info" role="status">
            {{ survey.status === 'Submitted' ? 'You already submitted this check-in.' : 'This check-in has closed.' }}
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
                      <talent-icon name="clipboard" />
                    </span>
                    <div class="flex min-w-0 flex-1 flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
                      <div class="grid min-w-0 gap-1">
                        <div class="flex flex-wrap items-center gap-x-3 gap-y-1">
                          <h2 class="m-0 text-base/snug">Meeting with {{ survey.mentorName }} on {{ survey.meetingHeldAt | date:'medium' }}</h2>
                          <span class="tag" [class.blue]="survey.status === 'Open'" [class.green]="survey.status === 'Submitted'">{{ survey.status === 'Expired' ? 'Closed' : survey.status }}</span>
                        </div>
                        <p class="meta">
                          @if (survey.status === 'Open') { Closes {{ survey.closesAt | date:'medium' }} }
                          @else if (survey.status === 'Submitted') { Submitted {{ survey.submittedAt | date:'medium' }} }
                          @else { Closed {{ survey.closesAt | date:'medium' }} }
                        </p>
                      </div>
                      @if (survey.status === 'Open') {
                        <a class="primary small shrink-0 self-start sm:self-center" [routerLink]="['/feedback/meetings', survey.id]">
                          Answer the check-in <span class="sr-only">for {{ survey.meetingHeldAt | date:'medium' }}</span>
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
                <talent-icon name="clipboard" [size]="24" />
              </span>
              <h2 class="m-0 text-lg">No meeting check-ins yet</h2>
              <p class="m-0 max-w-md">A check-in arrives after you or your mentor report a held meeting. Report one on the Mentorship meetings page.</p>
              <a class="secondary mt-1" routerLink="/meetings">Go to mentorship meetings</a>
            </div>
          }
        } @else if (!messages().length) {
          <p class="meta" role="status">Loading check-ins…</p>
        }
      }
    </section>
  `,
})
export class MeetingFeedbackPage {
  private readonly api = inject(MeetingFeedbackClient);
  private readonly router = inject(Router);
  private readonly selectedId = inject(ActivatedRoute).snapshot.paramMap.get('id');

  readonly scale = [
    { value: 1, label: 'Poor' }, { value: 2, label: 'Fair' }, { value: 3, label: 'Good' },
    { value: 4, label: 'Very good' }, { value: 5, label: 'Excellent' },
  ];
  readonly goals = ['Yes', 'Partly', 'No'] as const;
  readonly surveys = signal<MeetingFeedbackSurvey[] | null>(null);
  readonly selected = computed(() => this.surveys()?.find(survey => survey.id === this.selectedId) ?? null);
  readonly answers = signal<Answers>({ meetingValue: null, goalsAchieved: null, nextActionsDefined: null, notes: '' });
  readonly answeredCount = computed(() => {
    const answers = this.answers();
    return [answers.meetingValue, answers.goalsAchieved, answers.nextActionsDefined].filter(value => value !== null).length;
  });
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
      if (this.selectedId && !this.selected()) this.messages.set(['This check-in is not available to your account.']);
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, 'Could not load your check-ins. Refresh to try again.'));
    }
  }

  set<K extends keyof Answers>(key: K, value: Answers[K]): void {
    this.answers.update(answers => ({ ...answers, [key]: value }));
  }

  async submit(survey: MeetingFeedbackSurvey): Promise<void> {
    if (this.busy()) return;
    const answers = this.answers();
    const missing = [
      answers.meetingValue === null ? 'Rate whether the meeting was valuable.' : '',
      answers.goalsAchieved === null ? 'Say whether your goals for the meeting were achieved.' : '',
      answers.nextActionsDefined === null ? 'Say whether next actions were defined.' : '',
    ].filter(Boolean);
    if (missing.length) {
      this.messages.set(missing);
      return;
    }

    this.busy.set(true);
    this.messages.set([]);
    try {
      await firstValueFrom(this.api.submit(survey.id, {
        meetingValue: answers.meetingValue!,
        goalsAchieved: answers.goalsAchieved!,
        nextActionsDefined: answers.nextActionsDefined!,
        notes: answers.notes.trim() || undefined,
      }));
      this.confirmation.set('Thank you. Your check-in was submitted and cannot be changed.');
    } catch (error) {
      this.messages.set(error instanceof ApiException && error.status === 404
        ? ['This check-in is not available to your account.']
        : await eventApiErrors(this.router, error, 'Could not submit your check-in. Try again.'));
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
