import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule, NgForm } from '@angular/forms';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import {
  ApiException, IdentityClient, MatchFactor, MatchFactorQualification, OpportunitiesClient, OpportunityApplication,
  OpportunityPosting, ParticipantSession, PrivatePostingDraft,
} from './api.generated';
import { Icon } from './shell/icon';

const opportunityTypes = [
  { value: 'internship', label: 'Internship' },
  { value: 'co-op', label: 'Co-op' },
  { value: 'full-time', label: 'Full-time' },
];

const workModes = [
  { value: 'on-site', label: 'On-site' },
  { value: 'hybrid', label: 'Hybrid' },
  { value: 'remote', label: 'Remote' },
];

function emptyPosting() {
  return {
    title: '', type: '', postingUrl: '', businessUnit: '', location: '', workMode: '', term: '', deadline: '',
    requisitionId: '', description: '', interestTags: '', requiredQualifications: '', preferredQualifications: '',
  };
}

function emptyPrivatePosting() {
  return { postingUrl: '', description: '', title: '', type: '', location: '', deadline: '', requisitionId: '' };
}

interface DraftQualification {
  label: string;
  priority: 'required' | 'preferred';
  needsReview: boolean;
}

export const privatePostingLimit = 3;

const applicationStatusLabels: Record<string, string> = {
  saved: 'Saved',
  applied: 'Submitted',
  referral_requested: 'Referral requested',
  referral_more_info_requested: 'Mentor asked for more information',
  referral_approved: 'Referral approved by your mentor',
  referral_received: 'Referral received',
};

export const matchOutcomes = [
  { outcome: 'matched', label: 'Matched' },
  { outcome: 'partial', label: 'Partially matched' },
  { outcome: 'missing', label: 'Missing' },
  { outcome: 'unverified', label: 'Not verified' },
] as const;

function optional(value: string): string | undefined {
  return value.trim() || undefined;
}

function splitList(value: string): string[] {
  return value.split(/[,\n]/).map(item => item.trim()).filter(Boolean);
}

@Component({
  imports: [DatePipe, FormsModule, Icon, NgTemplateOutlet],
  templateUrl: './opportunities.page.html',
})
export class OpportunitiesPage {
  private readonly api = inject(OpportunitiesClient);
  private readonly identity = inject(IdentityClient);
  private readonly router = inject(Router);
  private readonly today = new Date().toISOString().slice(0, 10);
  private readonly closingSoon = new Date(Date.now() + 7 * 86_400_000).toISOString().slice(0, 10);

  readonly types = opportunityTypes;
  readonly workModes = workModes;
  readonly session = signal<ParticipantSession | undefined>(undefined);
  readonly administrator = computed(() => this.session()?.role === 'IbmProgramAdministrator');
  readonly state = signal<'loading' | 'ready' | 'denied' | 'error'>('loading');
  readonly postings = signal<OpportunityPosting[]>([]);
  readonly tracker = signal<OpportunityApplication[]>([]);
  readonly trackedPostings = computed(() => new Map(this.tracker().map(application => [application.posting.id, application])));
  readonly errors = signal<string[]>([]);
  readonly notice = signal('');
  readonly busy = signal(false);
  readonly pendingConfirmation = signal<{ id: string; from: 'board' | 'tracker' } | undefined>(undefined);
  readonly editing = signal<string | undefined>(undefined);
  readonly privateLimit = privatePostingLimit;
  readonly priorities = ['required', 'preferred'] as const;
  readonly privateCount = signal(0);
  readonly draft = signal<PrivatePostingDraft | undefined>(undefined);
  readonly draftQualifications = signal<DraftQualification[]>([]);
  readonly vocabulary = computed(() => this.draft()?.vocabulary ?? []);
  readonly matchOutcomes = matchOutcomes;
  /** Dot color beside each Match Factor outcome group. */
  readonly outcomeDot: Record<string, string> = {
    matched: 'bg-success', partial: 'bg-warning', missing: 'bg-danger', unverified: 'bg-line-strong',
  };
  readonly matchFactors = signal<ReadonlyMap<string, MatchFactor>>(new Map());

  posting = emptyPosting();
  privatePosting = emptyPrivatePosting();
  newQualification: { label: string; priority: 'required' | 'preferred' } = { label: '', priority: 'required' };
  filters = { search: '', type: '', location: '', workMode: '', term: '', interestTag: '', deadlineBefore: '', sort: 'newest' };

  constructor() {
    void this.load();
  }

  async load(): Promise<void> {
    try {
      const session = await firstValueFrom(this.identity.session());
      this.session.set(session);
      if (session.role !== 'Student' && !this.administrator()) {
        this.state.set('denied');
        return;
      }
      await Promise.all([
        this.loadBoard().then(() => this.privateCount.set(this.postings().filter(posting => posting.source === 'private').length)),
        this.administrator() ? Promise.resolve() : this.loadTracker(),
      ]);
      this.state.set('ready');
    } catch (error) {
      if (!(await this.handleAccess(error))) this.state.set('error');
    }
  }

  async search(): Promise<void> {
    await this.perform(() => this.loadBoard(), 'The pilot could not search opportunities. Try again.');
  }

  async publish(form: NgForm): Promise<void> {
    if (form.invalid) return;
    await this.perform(async () => {
      const request = {
        ...this.posting,
        deadline: optional(this.posting.deadline),
        interestTags: splitList(this.posting.interestTags),
        requiredQualifications: splitList(this.posting.requiredQualifications),
        preferredQualifications: splitList(this.posting.preferredQualifications),
      };
      const id = this.editing();
      await firstValueFrom(id ? this.api.edit(id, request) : this.api.publish(request));
      this.cancelEdit();
      this.postings.set(await this.fetchBoard());
      this.notice.set(id ? 'Posting updated.' : 'Opportunity published.');
    }, 'The pilot could not save this posting. Try again.');
  }

  async extractRequirements(form: NgForm): Promise<void> {
    if (form.invalid) return;
    await this.perform(async () => {
      const draft = await firstValueFrom(this.api.draftPrivate({
        postingUrl: this.privatePosting.postingUrl, description: this.privatePosting.description,
      }));
      this.draft.set(draft);
      this.draftQualifications.set(draft.qualifications.map(skill => ({
        label: skill.label, priority: skill.priority === 'preferred' ? 'preferred' : 'required', needsReview: skill.needsReview,
      })));
      this.notice.set('Bob drafted the qualifications below. Check them before you save the posting.');
    }, 'Bob could not read this job description. Try again.');
  }

  draftLabels(priority: 'required' | 'preferred'): DraftQualification[] {
    return this.draftQualifications().filter(skill => skill.priority === priority);
  }

  removeQualification(label: string): void {
    this.draftQualifications.update(skills => skills.filter(skill => skill.label !== label));
  }

  moveQualification(label: string): void {
    this.draftQualifications.update(skills => skills.map(skill => skill.label === label
      ? { ...skill, priority: skill.priority === 'required' ? 'preferred' : 'required' }
      : skill));
  }

  addQualification(event?: Event): void {
    event?.preventDefault();
    const label = this.newQualification.label.trim();
    if (!label) return;
    const known = this.vocabulary().find(term => term.toLowerCase() === label.toLowerCase());
    const added = { label: known ?? label, priority: this.newQualification.priority, needsReview: !known };
    this.draftQualifications.update(skills => [
      ...skills.filter(skill => skill.label.toLowerCase() !== added.label.toLowerCase()), added,
    ]);
    this.newQualification = { label: '', priority: this.newQualification.priority };
  }

  async savePrivatePosting(form: NgForm): Promise<void> {
    if (form.invalid || !this.draft()) return;
    await this.perform(async () => {
      const { postingUrl, description, title, type, location, deadline, requisitionId } = this.privatePosting;
      await firstValueFrom(this.api.savePrivate({
        postingUrl, description, title, type, location: optional(location), deadline: optional(deadline),
        requisitionId: optional(requisitionId), businessUnit: undefined, workMode: undefined, term: undefined,
        requiredQualifications: this.draftLabels('required').map(skill => skill.label),
        preferredQualifications: this.draftLabels('preferred').map(skill => skill.label),
      }));
      this.discardDraft();
      this.privateCount.update(count => count + 1);
      this.postings.set(await this.fetchBoard());
      this.notice.set('Private posting saved. Only you can see it.');
    }, 'The pilot could not save this posting. Try again.');
  }

  discardDraft(): void {
    this.draft.set(undefined);
    this.draftQualifications.set([]);
    this.privatePosting = emptyPrivatePosting();
  }

  edit(posting: OpportunityPosting): void {
    this.editing.set(posting.id);
    this.errors.set([]);
    this.notice.set('');
    this.posting = {
      title: posting.title, type: posting.type, postingUrl: posting.postingUrl, businessUnit: posting.businessUnit,
      location: posting.location, workMode: posting.workMode ?? '', term: posting.term, deadline: posting.deadline ?? '',
      requisitionId: posting.requisitionId ?? '', description: posting.description, interestTags: posting.interestTags.join(', '),
      requiredQualifications: this.qualificationLabels(posting, 'required').join(', '),
      preferredQualifications: this.qualificationLabels(posting, 'preferred').join(', '),
    };
    document.getElementById('posting-title')?.focus();
  }

  cancelEdit(): void {
    this.editing.set(undefined);
    this.posting = emptyPosting();
  }

  async close(id: string): Promise<void> {
    await this.perform(async () => {
      await firstValueFrom(this.api.close(id));
      this.postings.update(postings => postings.map(posting => posting.id === id ? { ...posting, status: 'closed' } : posting));
      this.notice.set('Posting closed.');
    }, 'The pilot could not close this posting. Try again.');
  }

  async shortlist(id: string): Promise<void> {
    await this.perform(async () => {
      this.updateTracker(await firstValueFrom(this.api.shortlist(id)));
      this.notice.set('Saved to your shortlist.');
    }, 'The pilot could not save this opportunity. Try again.');
  }

  async confirm(id: string): Promise<void> {
    await this.perform(async () => {
      this.updateTracker(await firstValueFrom(this.api.confirmSubmission(id, { submitted: true })));
      this.pendingConfirmation.set(undefined);
      this.notice.set('Submission recorded in your application tracker.');
    }, 'The pilot could not record your submission. Try again.');
  }

  /** Bob recalculates on every request, so showing it again reflects newly approved inputs. */
  async showMatchFactor(id: string): Promise<void> {
    await this.perform(async () => {
      const factor = await firstValueFrom(this.api.matchFactor(id));
      this.matchFactors.update(factors => new Map(factors).set(id, factor));
    }, 'Bob could not calculate the Match Factor. Try again.');
  }

  matchQualifications(factor: MatchFactor, outcome: string): MatchFactorQualification[] {
    return factor.qualifications.filter(qualification => qualification.outcome === outcome);
  }

  evidenceText(qualification: MatchFactorQualification): string {
    return qualification.evidence.map(fact => fact.term).join(', ');
  }

  isOpen(posting: OpportunityPosting): boolean {
    return posting.status === 'open' && (!posting.deadline || posting.deadline >= this.today);
  }

  postingStatus(posting: OpportunityPosting): string {
    if (posting.status === 'closed') return 'Closed';
    if (!posting.deadline) return 'Open';
    if (posting.deadline < this.today) return 'Deadline passed';
    return posting.deadline <= this.closingSoon ? 'Closing within 7 days' : 'Open';
  }

  /** Tag color for the posting status shown on cards. */
  statusTone(posting: OpportunityPosting): string {
    const status = this.postingStatus(posting);
    if (status === 'Open') return 'tag green';
    if (status === 'Closing within 7 days') return 'tag yellow';
    return 'tag';
  }

  applicationStatus(status: string): string {
    return applicationStatusLabels[status] ?? status;
  }

  qualificationLabels(posting: OpportunityPosting, priority: string): string[] {
    return posting.qualifications.filter(skill => skill.priority === priority).map(skill => skill.label);
  }

  typeLabel(type: string): string {
    return opportunityTypes.find(option => option.value === type)?.label ?? type;
  }

  private async loadBoard(): Promise<void> {
    this.postings.set(await this.fetchBoard());
  }

  private fetchBoard(): Promise<OpportunityPosting[]> {
    const { search, type, location, workMode, term, interestTag, deadlineBefore, sort } = this.filters;
    return firstValueFrom(this.api.list(optional(search), optional(type), optional(location), optional(workMode),
      optional(term), optional(interestTag), optional(deadlineBefore), sort));
  }

  private async loadTracker(): Promise<void> {
    this.tracker.set(await firstValueFrom(this.api.tracker()));
  }

  private updateTracker(updated: OpportunityApplication): void {
    this.tracker.update(current => [updated, ...current.filter(application => application.id !== updated.id)]);
  }

  private async perform(action: () => Promise<void>, fallback: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.errors.set([]);
    this.notice.set('');
    try {
      await action();
    } catch (error) {
      if (await this.handleAccess(error)) return;
      const validation = error instanceof ApiException && error.status === 400
        ? error.result?.errors as Record<string, string[]> | undefined
        : undefined;
      const message = error instanceof ApiException && error.status === 409 ? error.result?.message : undefined;
      this.errors.set(validation ? Object.values(validation).flat() : [message ?? fallback]);
    } finally {
      this.busy.set(false);
    }
  }

  private async handleAccess(error: unknown): Promise<boolean> {
    if (error instanceof ApiException && error.status === 401) {
      await this.router.navigateByUrl('/sign-in');
      return true;
    }
    if (error instanceof ApiException && error.status === 403) {
      this.state.set('denied');
      return true;
    }
    return false;
  }
}
