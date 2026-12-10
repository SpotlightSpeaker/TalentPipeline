import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { MenteeHandover, ReassignmentClient } from '../api.generated';
import { Icon } from '../shell/icon';

// Handovers for mentees transferred to this mentor: goals, agreed next actions, and the administrator-approved notes.
@Component({
  selector: 'talent-mentor-handovers',
  imports: [DatePipe, Icon],
  template: `
    @if (handovers().length) {
      <section class="mb-6 rounded-xl border border-line bg-surface p-5 [overflow-wrap:anywhere] sm:p-6" aria-labelledby="handovers-heading">
        <div class="mb-4 flex items-center gap-3">
          <span class="grid size-9 shrink-0 place-items-center rounded-lg bg-brand-soft text-brand-ink" aria-hidden="true">
            <talent-icon name="clipboard" />
          </span>
          <h2 class="m-0 text-lg" id="handovers-heading">Mentee handovers</h2>
        </div>
        <ul class="tile-list">
          @for (handover of handovers(); track handover.assignmentId) {
            <li>
              <article class="rounded-xl bg-surface-2 p-4 sm:p-5" [attr.aria-label]="'Handover for ' + handover.menteeName">
                <h3 class="mb-0.5">{{ handover.menteeName }}</h3>
                <p class="meta mb-4">Your mentee since {{ handover.startedAt | date: 'mediumDate' }}.</p>
                <dl class="details [&_dd]:whitespace-pre-line">
                  <dt>Goals</dt><dd>{{ handover.goals }}</dd>
                  <dt>Agreed next actions</dt><dd>{{ handover.agreedNextActions }}</dd>
                  <dt>Handover notes</dt><dd>{{ handover.notes }}</dd>
                </dl>
              </article>
            </li>
          }
        </ul>
      </section>
    }
  `,
})
export class MentorHandoversPanel {
  private readonly api = inject(ReassignmentClient);
  readonly handovers = signal<MenteeHandover[]>([]);

  constructor() {
    void firstValueFrom(this.api.listHandovers()).then(value => this.handovers.set(value), () => undefined);
  }
}
