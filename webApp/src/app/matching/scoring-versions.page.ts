import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import {
  ApiException, HttpValidationProblemDetails, MatchingWeights, ScoringPreview, ScoringVersion, ScoringVersionsClient,
} from '../api.generated';
import { Icon } from '../shell/icon';

type Factor = 'skillsAlignment' | 'careerAndMentoringGoals' | 'professionalBackground' | 'experience' | 'interests';

export const factors: { key: Factor; label: string }[] = [
  { key: 'skillsAlignment', label: 'Skills alignment' },
  { key: 'careerAndMentoringGoals', label: 'Career and mentoring goals' },
  { key: 'professionalBackground', label: 'Professional background' },
  { key: 'experience', label: 'Experience' },
  { key: 'interests', label: 'Interests' },
];

@Component({
  imports: [DatePipe, DecimalPipe, FormsModule, Icon],
  templateUrl: './scoring-versions.page.html',
})
export class ScoringVersionsPage {
  private readonly api = inject(ScoringVersionsClient);
  private readonly router = inject(Router);

  readonly factors = factors;
  readonly versions = signal<ScoringVersion[] | null>(null);
  readonly draft = signal<Record<Factor, number | null>>(
    { skillsAlignment: null, careerAndMentoringGoals: null, professionalBackground: null, experience: null, interests: null });
  readonly preview = signal<ScoringPreview | null>(null);
  readonly state = signal<'loading' | 'ready' | 'denied'>('loading');
  readonly busy = signal(false);
  readonly error = signal('');
  readonly status = signal('');

  readonly current = computed(() => this.versions()?.[0] ?? null);
  readonly total = computed(() => factors.reduce((sum, factor) => sum + (this.draft()[factor.key] ?? 0), 0));
  readonly complete = computed(() => factors.every(factor => {
    const value = this.draft()[factor.key];
    return value !== null && Number.isInteger(value) && value >= 0 && value <= 100;
  }));
  readonly canPreview = computed(() => this.complete() && this.total() === 100);
  // Publishing is offered only for the exact draft the administrator has just previewed.
  readonly canPublish = computed(() => {
    const previewed = this.preview()?.draftWeights;
    return this.canPreview() && !!previewed && factors.every(factor => previewed[factor.key] === this.draft()[factor.key]);
  });

  constructor() {
    void this.initialLoad();
  }

  private async initialLoad(): Promise<void> {
    try {
      await this.loadVersions();
      const current = this.current();
      if (current) this.draft.set(this.toDraft(current.weights));
      this.state.set('ready');
    } catch (error) {
      if (error instanceof ApiException && error.status === 401) {
        await this.router.navigateByUrl('/sign-in');
      } else if (error instanceof ApiException && error.status === 403) {
        this.state.set('denied');
      } else {
        this.state.set('ready');
        this.error.set('Scoring versions could not be loaded.');
      }
    }
  }

  setWeight(factor: Factor, value: number | null): void {
    this.draft.update(draft => ({ ...draft, [factor]: value }));
  }

  movement(published: number, draft: number): string {
    if (published === draft) return 'No change';
    return published > draft ? `Up ${published - draft}` : `Down ${draft - published}`;
  }

  async runPreview(): Promise<void> {
    await this.perform(async () => {
      this.preview.set(await firstValueFrom(this.api.preview(this.weights())));
    }, 'The draft could not be previewed.');
  }

  async publish(): Promise<void> {
    await this.perform(async () => {
      const version = await firstValueFrom(this.api.publish(this.weights()));
      await this.loadVersions();
      this.preview.set(null);
      this.status.set(`Published ${version.version}. New rankings use these weights; earlier recommendations keep their original scores and version.`);
    }, 'The scoring version could not be published.');
  }

  private weights(): MatchingWeights {
    const draft = this.draft();
    return {
      skillsAlignment: draft.skillsAlignment ?? 0, careerAndMentoringGoals: draft.careerAndMentoringGoals ?? 0,
      professionalBackground: draft.professionalBackground ?? 0, experience: draft.experience ?? 0,
      interests: draft.interests ?? 0,
    };
  }

  private toDraft(weights: MatchingWeights): Record<Factor, number | null> {
    return {
      skillsAlignment: weights.skillsAlignment, careerAndMentoringGoals: weights.careerAndMentoringGoals,
      professionalBackground: weights.professionalBackground, experience: weights.experience, interests: weights.interests,
    };
  }

  private async loadVersions(): Promise<void> {
    this.versions.set(await firstValueFrom(this.api.list()));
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
      } else if (error instanceof ApiException && error.status === 400) {
        const problem = error.result as HttpValidationProblemDetails | undefined;
        this.error.set(Object.values(problem?.errors ?? {}).flat()[0] ?? fallback);
      } else {
        this.error.set(fallback);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
