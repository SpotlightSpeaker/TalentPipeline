import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule, NgForm } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import {
  ApiException, IdentityClient, MenteeReferral, MenteeReferralOverview, MentorReferral, OpportunitiesClient,
  OpportunityApplication, ParticipantSession, ReferralHistoryEntry, ReferralMatchFactorSummary, ReferralsClient,
} from '../api.generated';
import { Icon } from '../shell/icon';

export const referralStatusLabels: Record<string, string> = {
  pending: 'Waiting for your mentor',
  more_info_requested: 'More information requested',
  approved: 'Approved',
  referral_submitted: 'Referral submitted',
  declined: 'Declined',
  withdrawn: 'Withdrawn',
  expired: 'Closed because the mentor assignment ended',
};

const eventLabels: Record<string, string> = {
  requested: 'Request sent',
  more_info_requested: 'Mentor asked for more information',
  info_provided: 'Mentee replied',
  approved: 'Mentor approved',
  declined: 'Mentor declined',
  referral_submitted: 'Mentor recorded the referral as submitted',
  withdrawn: 'Mentee withdrew the request',
  mentor_access_ended: 'Mentor assignment ended; the mentor can no longer see this request',
  attachment_deleted: 'Resume deleted',
};

export const declineReasons = [
  { value: 'not_a_good_fit_yet', label: 'Not a good fit yet' },
  { value: 'outside_my_area', label: 'Outside my area' },
  { value: 'cannot_refer_for_this_team', label: 'Cannot refer for this team' },
];

const openStatuses = ['pending', 'more_info_requested', 'approved'];
const maxResumeBytes = 5 * 1024 * 1024;

@Component({
  imports: [DatePipe, FormsModule, Icon, NgTemplateOutlet, RouterLink],
  templateUrl: './referrals.page.html',
})
export class ReferralsPage {
  private readonly api = inject(ReferralsClient);
  private readonly opportunities = inject(OpportunitiesClient);
  private readonly identity = inject(IdentityClient);
  private readonly router = inject(Router);

  readonly session = signal<ParticipantSession | undefined>(undefined);
  readonly state = signal<'loading' | 'ready' | 'denied' | 'error'>('loading');
  readonly overview = signal<MenteeReferralOverview | undefined>(undefined);
  readonly tracker = signal<OpportunityApplication[]>([]);
  readonly inbox = signal<MentorReferral[]>([]);
  readonly errors = signal<string[]>([]);
  readonly notice = signal('');
  readonly busy = signal(false);
  readonly resume = signal<File | undefined>(undefined);
  readonly declineReasons = declineReasons;

  /** Saved or applied-to opportunities without an open request. */
  readonly referable = computed(() => {
    const open = new Set((this.overview()?.requests ?? []).filter(request => this.isOpen(request.status))
      .map(request => request.opportunityId));
    return this.tracker().filter(application => application.posting.status === 'open' && !open.has(application.posting.id));
  });

  request = { opportunityId: '', note: '' };
  replies: Record<string, string> = {};
  questions: Record<string, string> = {};
  declines: Record<string, { reason: string; message: string }> = {};

  constructor() {
    void this.load();
  }

  async load(): Promise<void> {
    try {
      const session = await firstValueFrom(this.identity.session());
      this.session.set(session);
      if (session.role === 'Student') {
        await this.loadMentee();
      } else if (session.role === 'Mentor') {
        this.inbox.set(await firstValueFrom(this.api.inbox()));
      } else {
        this.state.set('denied');
        return;
      }
      this.state.set('ready');
    } catch (error) {
      if (!(await this.handleAccess(error))) this.state.set('error');
    }
  }

  chooseResume(input: HTMLInputElement): void {
    this.resume.set(input.files?.[0] ?? undefined);
  }

  async send(form: NgForm, input: HTMLInputElement): Promise<void> {
    const file = this.resume();
    if (form.invalid || !file) return;
    if (!/\.(pdf|docx)$/i.test(file.name) || file.size === 0 || file.size > maxResumeBytes) {
      this.errors.set(['Attach a non-empty PDF or DOCX resume up to 5 MB.']);
      return;
    }
    await this.perform(async () => {
      await firstValueFrom(this.api.send(this.request.opportunityId, this.request.note, { data: file, fileName: file.name }));
      this.request = { opportunityId: '', note: '' };
      form.resetForm();
      input.value = '';
      this.resume.set(undefined);
      await this.loadMentee();
      this.notice.set('Referral request sent to your mentor.');
    }, 'The pilot could not send your referral request. Try again.');
  }

  async reply(request: MenteeReferral): Promise<void> {
    const message = this.replies[request.id]?.trim();
    if (!message) return;
    await this.perform(async () => {
      this.replaceMentee(await firstValueFrom(this.api.reply(request.id, { message })));
      delete this.replies[request.id];
      this.notice.set('Reply sent to your mentor.');
    }, 'The pilot could not send your reply. Try again.');
  }

  async withdraw(request: MenteeReferral): Promise<void> {
    await this.perform(async () => {
      this.replaceMentee(await firstValueFrom(this.api.withdraw(request.id)));
      this.tracker.set(await firstValueFrom(this.opportunities.tracker()));
      this.notice.set('Referral request withdrawn.');
    }, 'The pilot could not withdraw this request. Try again.');
  }

  async removeResume(request: MenteeReferral): Promise<void> {
    await this.perform(async () => {
      this.replaceMentee(await firstValueFrom(this.api.deleteAttachment(request.id)));
      this.notice.set('Resume deleted. Your request and its history remain.');
    }, 'The pilot could not delete this resume. Try again.');
  }

  async approve(request: MentorReferral): Promise<void> {
    await this.decide(() => this.api.approve(request.id), 'Referral request approved.');
  }

  async askForInformation(request: MentorReferral): Promise<void> {
    const message = this.questions[request.id]?.trim();
    if (!message) return;
    await this.decide(() => this.api.requestInformation(request.id, { message }), 'Question sent to your mentee.');
    delete this.questions[request.id];
  }

  async decline(request: MentorReferral): Promise<void> {
    const { reason, message } = this.declineFor(request.id);
    await this.decide(() => this.api.decline(request.id, { reason: reason || undefined, message: message.trim() || undefined }),
      'Referral request declined.');
  }

  async recordSubmission(request: MentorReferral): Promise<void> {
    await this.decide(() => this.api.recordSubmission(request.id), 'Referral recorded as submitted.');
  }

  declineFor(id: string): { reason: string; message: string } {
    return this.declines[id] ??= { reason: '', message: '' };
  }

  isOpen(status: string): boolean {
    return openStatuses.includes(status);
  }

  /** Tag color for a request status. */
  statusTone(status: string): string {
    if (status === 'approved' || status === 'referral_submitted') return 'tag green';
    if (status === 'pending') return 'tag blue';
    if (status === 'more_info_requested') return 'tag yellow';
    if (status === 'declined') return 'tag red';
    return 'tag';
  }

  statusLabel(status: string): string {
    return referralStatusLabels[status] ?? status;
  }

  eventLabel(entry: ReferralHistoryEntry): string {
    return eventLabels[entry.event] ?? entry.event;
  }

  declineReasonLabel(reason: string | undefined): string | undefined {
    return declineReasons.find(option => option.value === reason)?.label;
  }

  attachmentUrl(id: string): string {
    return `/api/referrals/${encodeURIComponent(id)}/attachment`;
  }

  hasMatchFactor(factor: ReferralMatchFactorSummary | undefined): factor is ReferralMatchFactorSummary {
    return !!factor;
  }

  private async decide(action: () => ReturnType<ReferralsClient['approve']>, success: string): Promise<void> {
    await this.perform(async () => {
      const updated = await firstValueFrom(action());
      this.inbox.update(requests => requests.map(request => request.id === updated.id ? updated : request));
      this.notice.set(success);
    }, 'The pilot could not save your decision. Try again.');
  }

  private async loadMentee(): Promise<void> {
    const [overview, tracker] = await Promise.all([
      firstValueFrom(this.api.mine()), firstValueFrom(this.opportunities.tracker()),
    ]);
    this.overview.set(overview);
    this.tracker.set(tracker);
  }

  private replaceMentee(updated: MenteeReferral): void {
    this.overview.update(overview => overview && {
      ...overview,
      openCount: overview.requests.map(request => request.id === updated.id ? updated : request)
        .filter(request => this.isOpen(request.status)).length,
      requests: overview.requests.map(request => request.id === updated.id ? updated : request),
    } as MenteeReferralOverview);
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
      const missing = error instanceof ApiException && error.status === 404
        ? 'This request is no longer available. Refresh to see your current requests.' : undefined;
      this.errors.set(validation ? Object.values(validation).flat() : [message ?? missing ?? fallback]);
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
