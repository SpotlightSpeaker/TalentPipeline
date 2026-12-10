import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import {
  AnalyticsSummary, ApiException, FeedbackRating, IdentityClient, ParticipantSession, ParticipationAnalyticsClient,
  ParticipationReport, ReportCount,
} from '../api.generated';
import { Icon } from '../shell/icon';

const administratorRoles = ['IbmProgramAdministrator', 'UniversityAdministrator'];

@Component({
  imports: [DatePipe, FormsModule, Icon],
  templateUrl: './participation.page.html',
})
export class ParticipationPage {
  private readonly api = inject(ParticipationAnalyticsClient);
  private readonly identity = inject(IdentityClient);
  private readonly router = inject(Router);

  readonly session = signal<ParticipantSession | undefined>(undefined);
  readonly state = signal<'loading' | 'ready' | 'denied' | 'error'>('loading');
  readonly report = signal<ParticipationReport | undefined>(undefined);
  readonly errors = signal<string[]>([]);
  readonly notice = signal('');
  readonly busy = signal(false);
  readonly trendKey = signal('registeredParticipants');
  readonly summary = signal<AnalyticsSummary | undefined>(undefined);
  readonly participation = computed(() => this.section('participation'));
  readonly pipeline = computed(() => this.section('pipeline'));
  readonly engagement = computed(() => this.section('engagement'));
  readonly reassignment = computed(() => this.section('reassignment'));
  readonly trend = computed(() => this.report()?.trends.find(item => item.key === this.trendKey()));
  readonly trendScale = computed(() =>
    Math.max(1, ...(this.trend()?.points ?? []).map(point => point.count.value ?? 0)));

  filters = { role: '', from: '', to: '' };

  constructor() {
    void this.start();
  }

  private async start(): Promise<void> {
    try {
      const session = await firstValueFrom(this.identity.session());
      this.session.set(session);
      if (!administratorRoles.includes(session.role)) {
        this.state.set('denied');
        return;
      }
      await this.load();
    } catch (error) {
      await this.fail(error);
    }
  }

  async applyFilters(): Promise<void> {
    this.notice.set('');
    await this.load();
  }

  async refresh(): Promise<void> {
    this.busy.set(true);
    this.errors.set([]);
    try {
      await firstValueFrom(this.api.refresh());
      await this.load();
      this.notice.set('Participation figures refreshed.');
    } catch (error) {
      await this.fail(error, 'The refresh did not complete. The figures from the last successful refresh are still shown.');
    } finally {
      this.busy.set(false);
    }
  }

  async exportCsv(): Promise<void> {
    this.busy.set(true);
    this.errors.set([]);
    try {
      const file = await firstValueFrom(this.api.export(...this.query()));
      const url = URL.createObjectURL(file.data);
      const link = document.createElement('a');
      link.href = url;
      link.download = file.fileName ?? 'participation.csv';
      link.click();
      setTimeout(() => URL.revokeObjectURL(url));
    } catch (error) {
      await this.fail(error, 'The export could not be created. Try again.');
    } finally {
      this.busy.set(false);
    }
  }

  async summarize(): Promise<void> {
    this.busy.set(true);
    this.errors.set([]);
    try {
      this.summary.set(await firstValueFrom(this.api.summarize(...this.query())));
    } catch (error) {
      await this.fail(error, 'Bob could not summarize the dashboard. Try again.');
    } finally {
      this.busy.set(false);
    }
  }

  average(rating: FeedbackRating): string {
    if (rating.responses.suppressed) return '<5';
    return rating.average === undefined || rating.average === null ? '—' : rating.average.toFixed(1);
  }

  show(count: ReportCount): string {
    return count.suppressed ? '<5' : String(count.value ?? 0);
  }

  describe(count: ReportCount): string {
    return count.suppressed ? 'fewer than five, withheld for privacy' : String(count.value ?? 0);
  }

  barWidth(count: ReportCount): string {
    return count.suppressed ? '2.5rem' : `${((count.value ?? 0) / this.trendScale()) * 100}%`;
  }

  private section(name: string) {
    return this.report()?.metrics.filter(item => item.section === name) ?? [];
  }

  private async load(): Promise<void> {
    this.errors.set([]);
    this.summary.set(undefined);
    try {
      const report = await firstValueFrom(this.api.report(...this.query()));
      // The API widens dates to whole weeks; show the range it applied.
      this.filters.from = report.filter.from ?? '';
      this.filters.to = report.filter.to ?? '';
      this.report.set(report);
      this.state.set('ready');
    } catch (error) {
      await this.fail(error);
    }
  }

  private query(): [string | undefined, string | undefined, string | undefined] {
    return [this.filters.role || undefined, this.filters.from || undefined, this.filters.to || undefined];
  }

  private async fail(error: unknown, message = 'The pilot could not load participation analytics. Try again.'): Promise<void> {
    if (error instanceof ApiException && error.status === 401) {
      await this.router.navigateByUrl('/sign-in');
    } else if (error instanceof ApiException && error.status === 403) {
      this.state.set('denied');
    } else if (error instanceof ApiException && error.status === 409) {
      this.errors.set(['Refresh the dashboard before asking Bob for a summary.']);
    } else if (error instanceof ApiException && error.status === 400) {
      this.errors.set(validationMessages(error.response));
    } else if (this.state() === 'loading') {
      this.state.set('error');
    } else {
      this.errors.set([message]);
    }
  }
}

function validationMessages(response: string): string[] {
  try {
    const problem = JSON.parse(response) as { errors?: Record<string, string[]> };
    const messages = Object.values(problem.errors ?? {}).flat();
    return messages.length ? messages : ['Check the filters and try again.'];
  } catch {
    return ['Check the filters and try again.'];
  }
}
