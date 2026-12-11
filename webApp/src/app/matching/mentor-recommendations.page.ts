import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import {
  ApiException, HttpValidationProblemDetails, MatchingClient, MatchRequestSummary, MentorRankingReview, ProblemDetails, RankedMentor,
} from '../api.generated';
import { Icon } from '../shell/icon';

const factorLabels: Record<string, string> = {
  skillsAlignment: 'Skills alignment',
  careerAndMentoringGoals: 'Career and mentoring goals',
  professionalBackground: 'Professional background',
  experience: 'Experience',
  interests: 'Interests',
};

@Component({
  imports: [DatePipe, DecimalPipe, Icon],
  templateUrl: './mentor-recommendations.page.html',
})
export class MentorRecommendationsPage {
  private readonly api = inject(MatchingClient);
  private readonly router = inject(Router);

  readonly requests = signal<MatchRequestSummary[] | null>(null);
  readonly review = signal<MentorRankingReview | null>(null);
  readonly state = signal<'loading' | 'ready' | 'denied'>('loading');
  readonly busy = signal(false);
  readonly error = signal('');
  readonly status = signal('');
  readonly reason = signal('');
  readonly counts = computed(() => {
    const requests = this.requests() ?? [];
    const waiting = requests.filter(request => request.menteeStatus === 'UnMatched');
    return {
      waiting: waiting.length,
      unranked: waiting.filter(request => !request.latestRankingId).length,
      assigned: requests.length - waiting.length,
    };
  });

  constructor() {
    void this.initialLoad();
  }

  private async initialLoad(): Promise<void> {
    try {
      this.requests.set(await firstValueFrom(this.api.listRequests()));
      this.state.set('ready');
    } catch (error) {
      if (error instanceof ApiException && error.status === 401) {
        await this.router.navigateByUrl('/sign-in');
      } else if (error instanceof ApiException && error.status === 403) {
        this.state.set('denied');
      } else {
        this.state.set('ready');
        this.error.set('Match requests could not be loaded.');
      }
    }
  }

  factorLabel(factor: string): string {
    return factorLabels[factor] ?? factor;
  }

  requestState(request: MatchRequestSummary): string {
    if (request.menteeStatus !== 'UnMatched') return 'Mentor assigned';
    return request.latestRankingId ? 'Ranked · unmatched' : 'Not ranked yet';
  }

  async open(request: MatchRequestSummary): Promise<void> {
    await this.perform(async () => {
      this.review.set(await firstValueFrom(this.api.readRanking(request.requestId)));
    }, 'The recommendations could not be loaded.');
  }

  async rank(review: MentorRankingReview): Promise<void> {
    await this.perform(async () => {
      this.review.set(await firstValueFrom(this.api.rank(review.request.requestId)));
      this.status.set('Bob ranked the current eligible mentors.');
      this.requests.set(await firstValueFrom(this.api.listRequests()));
    }, 'Bob could not rank mentors for this request.');
  }

  isOpen(review: MentorRankingReview): boolean {
    return review.request.menteeStatus === 'UnMatched';
  }

  needsReason(review: MentorRankingReview, candidate: RankedMentor): boolean {
    return !!review.ranking && candidate.score < review.ranking.lowScoreThreshold;
  }

  async assign(review: MentorRankingReview, candidate: RankedMentor): Promise<void> {
    if (this.needsReason(review, candidate) && !this.reason().trim()) {
      this.error.set(`Record a reason for selecting ${candidate.mentorName}, who scored below ${review.ranking!.lowScoreThreshold}.`);
      return;
    }
    await this.decide(review, () => this.api.assign(review.request.requestId, {
      rankingId: review.ranking!.rankingId, mentorId: candidate.mentorId, reason: this.reasonOrUndefined(),
    }), 'Mentor assigned.', 'The mentor could not be assigned.');
  }

  async leaveUnmatched(review: MentorRankingReview): Promise<void> {
    await this.decide(review, () => this.api.leaveUnmatched(review.request.requestId, {
      rankingId: review.ranking!.rankingId, reason: this.reasonOrUndefined(),
    }), 'The mentee remains unmatched.', 'The decision could not be recorded.');
  }

  private async decide(review: MentorRankingReview, save: () => ReturnType<MatchingClient['assign']>, saved: string,
    fallback: string): Promise<void> {
    await this.perform(async () => {
      try {
        this.review.set(await firstValueFrom(save()));
      } catch (error) {
        // A competing decision or capacity change: show the current list so the administrator can refresh.
        if (error instanceof ApiException && error.status === 409)
          this.review.set(await firstValueFrom(this.api.readRanking(review.request.requestId)));
        throw error;
      }
      this.reason.set('');
      this.status.set(saved);
      this.requests.set(await firstValueFrom(this.api.listRequests()));
    }, fallback);
  }

  private reasonOrUndefined(): string | undefined {
    return this.reason().trim() || undefined;
  }

  private async loadRequests(): Promise<void> {
    this.requests.set(await firstValueFrom(this.api.listRequests()));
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
        this.state.set('denied');
      } else if (error instanceof ApiException && error.status === 409) {
        this.error.set((error.result as ProblemDetails | undefined)?.title ?? fallback);
      } else if (error instanceof ApiException && error.status === 400) {
        const errors = (error.result as HttpValidationProblemDetails | undefined)?.errors ?? {};
        this.error.set(Object.values(errors).flat()[0] ?? fallback);
      } else {
        this.error.set(fallback);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
