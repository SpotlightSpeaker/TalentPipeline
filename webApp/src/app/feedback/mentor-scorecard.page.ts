import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { MentorScorecard, MentorScorecardClient } from '../api.generated';
import { eventApiErrors } from '../events/event-api-error';
import { Icon } from '../shell/icon';

// A mentor's own whole-program scorecard, updated weekly from responses and events before the start of the current
// week. Each metric needs a minimum number of responses or events; below it the page shows "Not enough data", and
// above it only a band such as "3-9", so no single mentee's answer can be inferred.
@Component({
  imports: [DatePipe, DecimalPipe, Icon],
  template: `
    <section class="page">
      <header class="page-header">
        <h1>My scorecard</h1>
        <p class="page-description">How your mentoring is going across the whole program, from mentee check-ins and referral requests.</p>
      </header>
      @if (messages().length) {
        <div class="notice error" role="alert">
          @for (message of messages(); track $index) { <p>{{ message }}</p> }
        </div>
      }
      @if (scorecard(); as card) {
        <div class="notice info flex gap-3">
          <talent-icon name="clock" [size]="18" class="mt-px text-brand-ink" />
          <div>
            <p>Whole program, across all of your matches. A metric is shown only when it is based on at least
              {{ card.minimumObservations }} responses or events. You never see an individual mentee's answers.</p>
            <p>Updated weekly: includes responses and events up to {{ card.asOf | date:'EEEE d MMMM y, HH:mm':'UTC' }} UTC.</p>
          </div>
        </div>

        <section class="page-section" aria-labelledby="summary-heading">
          <div class="section-header"><h2 id="summary-heading">At a glance</h2></div>
          <div class="grid gap-4 md:grid-cols-3">
            <div class="stat grid content-start gap-1">
              <div class="mb-1 flex items-center justify-between gap-3">
                <span class="stat-label">Mentorship participation</span>
                <span class="grid size-9 shrink-0 place-items-center rounded-lg bg-brand-soft text-brand-ink" aria-hidden="true"><talent-icon name="users" [size]="18" /></span>
              </div>
              @if (card.participation.available) {
                <span class="stat-value mt-0">{{ card.participation.observationBand }}</span>
                <span class="text-sm text-ink-2">Completed check-ins</span>
              } @else {
                <span class="tag justify-self-start">Not enough data</span>
                <span class="mt-1 text-sm text-ink-3">Needs at least {{ card.minimumObservations }} check-ins.</span>
              }
            </div>
            <div class="stat grid content-start gap-1">
              <div class="mb-1 flex items-center justify-between gap-3">
                <span class="stat-label">Student satisfaction</span>
                <span class="grid size-9 shrink-0 place-items-center rounded-lg bg-brand-soft text-brand-ink" aria-hidden="true"><talent-icon name="star" [size]="18" /></span>
              </div>
              @if (card.studentSatisfaction.available) {
                <span class="stat-value mt-0">{{ card.studentSatisfaction.average | number:'1.1-1' }}<span class="text-base font-normal text-ink-2"> out of 5</span></span>
                <span class="text-sm text-ink-2">{{ card.studentSatisfaction.favorablePercent | number:'1.1-1' }}% rated 4 or 5</span>
              } @else {
                <span class="tag justify-self-start">Not enough data</span>
                <span class="mt-1 text-sm text-ink-3">Needs at least {{ card.minimumObservations }} ratings.</span>
              }
            </div>
            <div class="stat grid content-start gap-1">
              <div class="mb-1 flex items-center justify-between gap-3">
                <span class="stat-label">Referral response speed</span>
                <span class="grid size-9 shrink-0 place-items-center rounded-lg bg-brand-soft text-brand-ink" aria-hidden="true"><talent-icon name="clock" [size]="18" /></span>
              </div>
              @if (card.responseSpeed.available) {
                <span class="stat-value mt-0">{{ card.responseSpeed.medianHours | number:'1.1-1' }}<span class="text-base font-normal text-ink-2"> hours</span></span>
                <span class="text-sm text-ink-2">Median time to first response</span>
              } @else {
                <span class="tag justify-self-start">Not enough data</span>
                <span class="mt-1 text-sm text-ink-3">Needs at least {{ card.minimumObservations }} referral requests.</span>
              }
            </div>
          </div>
        </section>

        <section class="page-section" aria-labelledby="details-heading">
          <div class="section-header"><h2 id="details-heading">How each metric is calculated</h2></div>
          <div class="table-wrap">
            <table class="data-table" aria-label="Scorecard metrics">
              <thead>
                <tr><th scope="col">Metric</th><th scope="col">Result</th><th scope="col">Based on</th><th scope="col">How it is calculated</th></tr>
              </thead>
              <tbody>
                <tr>
                  <th scope="row" class="font-medium">Mentorship participation</th>
                  @if (card.participation.available) {
                    <td>{{ card.participation.observationBand }} completed check-ins</td>
                    <td>{{ card.participation.observationBand }} check-ins</td>
                  } @else {
                    <td colspan="2" class="text-ink-3">Not enough data</td>
                  }
                  <td class="text-ink-2">Meeting check-ins your mentees completed.</td>
                </tr>
                <tr>
                  <th scope="row" class="font-medium">Student satisfaction</th>
                  @if (card.studentSatisfaction.available) {
                    <td>{{ card.studentSatisfaction.average | number:'1.1-1' }} out of 5 ·
                      {{ card.studentSatisfaction.favorablePercent | number:'1.1-1' }}% rated 4 or 5</td>
                    <td>{{ card.studentSatisfaction.observationBand }} ratings</td>
                  } @else {
                    <td colspan="2" class="text-ink-3">Not enough data</td>
                  }
                  <td class="text-ink-2">Average of mentee ratings for "Was the meeting valuable?" and program match satisfaction.</td>
                </tr>
                <tr>
                  <th scope="row" class="font-medium">Referral response speed</th>
                  @if (card.responseSpeed.available) {
                    <td>{{ card.responseSpeed.medianHours | number:'1.1-1' }} hours (median)</td>
                    <td>{{ card.responseSpeed.observationBand }} referral requests</td>
                  } @else {
                    <td colspan="2" class="text-ink-3">Not enough data</td>
                  }
                  <td class="text-ink-2">Median time from a referral request to your first response.</td>
                </tr>
              </tbody>
            </table>
          </div>
        </section>
      } @else if (!messages().length) {
        <p class="meta" role="status">Loading your scorecard…</p>
      }
    </section>
  `,
})
export class MentorScorecardPage {
  private readonly api = inject(MentorScorecardClient);
  private readonly router = inject(Router);

  readonly scorecard = signal<MentorScorecard | null>(null);
  readonly messages = signal<string[]>([]);

  constructor() {
    void this.load();
  }

  private async load(): Promise<void> {
    try {
      this.scorecard.set(await firstValueFrom(this.api.get()));
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, 'Could not load your scorecard. Refresh to try again.'));
    }
  }
}
