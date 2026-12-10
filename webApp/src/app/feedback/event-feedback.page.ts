import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiException, EventFeedbackClient, EventFeedbackSurvey } from '../api.generated';
import { eventApiErrors } from '../events/event-api-error';
import { Icon } from '../shell/icon';

interface Answers {
  eventQuality: number | null;
  speakerQuality: number | null;
  relevance: number | null;
  mostUseful: string;
  improvements: string;
}

const ratingQuestions = [
  { key: 'eventQuality', label: 'Event quality' },
  { key: 'speakerQuality', label: 'Speaker quality' },
  { key: 'relevance', label: 'Relevance to my goals' },
] as const;

@Component({
  imports: [DatePipe, Icon, RouterLink],
  templateUrl: './event-feedback.page.html',
})
export class EventFeedbackPage {
  private readonly api = inject(EventFeedbackClient);
  private readonly router = inject(Router);
  private readonly selectedId = inject(ActivatedRoute).snapshot.paramMap.get('id');

  readonly questions = ratingQuestions;
  readonly scale = [
    { value: 1, label: 'Poor' }, { value: 2, label: 'Fair' }, { value: 3, label: 'Good' },
    { value: 4, label: 'Very good' }, { value: 5, label: 'Excellent' },
  ];
  readonly surveys = signal<EventFeedbackSurvey[] | null>(null);
  readonly selected = computed(() => this.surveys()?.find(survey => survey.id === this.selectedId) ?? null);
  readonly answers = signal<Answers>({ eventQuality: null, speakerQuality: null, relevance: null, mostUseful: '', improvements: '' });
  readonly answeredCount = computed(() => this.questions.filter(question => this.answers()[question.key] !== null).length);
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

  statusLabel(survey: EventFeedbackSurvey): string {
    return survey.status === 'Submitted' ? 'Submitted' : survey.status === 'Expired' ? 'Closed' : 'Open';
  }

  setRating(key: (typeof ratingQuestions)[number]['key'], value: number): void {
    this.answers.update(answers => ({ ...answers, [key]: value }));
  }

  setText(key: 'mostUseful' | 'improvements', value: string): void {
    this.answers.update(answers => ({ ...answers, [key]: value }));
  }

  async submit(survey: EventFeedbackSurvey): Promise<void> {
    if (this.busy()) return;
    const answers = this.answers();
    const missing = this.questions.filter(question => answers[question.key] === null).map(question => `Rate ${question.label.toLowerCase()}.`);
    if (missing.length) {
      this.messages.set(missing);
      return;
    }

    this.busy.set(true);
    this.messages.set([]);
    try {
      await firstValueFrom(this.api.submit(survey.id, {
        eventQuality: answers.eventQuality!,
        speakerQuality: answers.speakerQuality!,
        relevance: answers.relevance!,
        mostUseful: answers.mostUseful.trim() || undefined,
        improvements: answers.improvements.trim() || undefined,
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
