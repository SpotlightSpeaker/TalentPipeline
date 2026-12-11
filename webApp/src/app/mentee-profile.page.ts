import { DatePipe } from '@angular/common';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { MenteeReassignmentPanel } from './offboarding/mentee-reassignment.panel';
import { Icon, IconName } from './shell/icon';
import {
  ApiException, MatchingClient, MenteeMatchRequest, MenteeProfessionalEvidence, MenteeProfileClient, MenteeProfileResponse,
  ResumeUploadReview,
} from './api.generated';

const evidenceFields = [
  { key: 'skills', label: 'Skills' },
  { key: 'careerGoals', label: 'Career goals' },
  { key: 'professionalBackground', label: 'Professional background' },
  { key: 'experience', label: 'Experience' },
  { key: 'interests', label: 'Professional interests' },
  { key: 'education', label: 'Education and qualifications' },
] as const;

type StepState = 'complete' | 'current' | 'attention' | 'waiting' | 'upcoming';
interface ProfileStep { title: string; state: StepState; status: string; detail: string }

const stepTags: Record<StepState, string> = {
  complete: 'green', current: 'blue', attention: 'red', waiting: 'purple', upcoming: '',
};

// How each stepper state looks: the card, the numbered circle, and the icon that replaces the number.
const stepLooks: Record<StepState, { card: string; marker: string; icon?: IconName }> = {
  complete: { card: 'border-line bg-surface', marker: 'bg-success-soft text-success-ink', icon: 'check' },
  current: { card: 'border-brand bg-surface ring-1 ring-brand', marker: 'bg-brand-solid text-on-brand' },
  attention: { card: 'border-danger/40 bg-danger-soft', marker: 'bg-danger text-white', icon: 'alert' },
  waiting: { card: 'border-line bg-surface', marker: 'bg-bob-soft text-bob-ink', icon: 'clock' },
  upcoming: { card: 'border-line bg-surface-2', marker: 'border border-line-strong bg-surface text-ink-3' },
};

@Component({
  imports: [DatePipe, Icon, MenteeReassignmentPanel, ReactiveFormsModule],
  templateUrl: './mentee-profile.page.html',
})
export class MenteeProfilePage {
  private readonly client = inject(MenteeProfileClient);
  private readonly matching = inject(MatchingClient);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private pollTimer?: ReturnType<typeof setTimeout>;
  private readVersion = 0;
  private reviewedDraft?: { uploadId: string; revision: number };

  readonly fields = evidenceFields;
  readonly profile = signal<MenteeProfileResponse | null>(null);
  readonly matchRequest = signal<MenteeMatchRequest | null>(null);
  readonly selectedFile = signal<File | null>(null);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly status = signal('');
  // Where the mentee is in upload, review, approval and matching, derived from the profile and match request.
  readonly steps = computed<ProfileStep[]>(() => {
    const profile = this.profile();
    const matching = this.matchRequest();
    const upload = profile?.latestUpload?.status;
    const approved = !!profile?.approved;

    const uploadStep: ProfileStep = upload === 'NeedsReplacement'
      ? { title: 'Upload your resume', state: 'attention', status: 'Needs a new file', detail: 'Upload a text-based replacement.' }
      : upload || approved
        ? { title: 'Upload your resume', state: 'complete', status: 'Done', detail: 'Bob has your resume.' }
        : { title: 'Upload your resume', state: 'current', status: 'To do', detail: 'PDF, DOCX, or TXT up to 5 MB.' };

    const reviewStep: ProfileStep = upload === 'Processing'
      ? { title: 'Review extracted skills', state: 'waiting', status: 'Extracting', detail: 'Bob is reading your resume.' }
      : upload === 'ReadyForReview'
        ? { title: 'Review extracted skills', state: 'current', status: 'Ready for review', detail: 'Check and correct the draft below.' }
        : approved
          ? { title: 'Review extracted skills', state: 'complete', status: 'Done', detail: 'You checked the extracted evidence.' }
          : { title: 'Review extracted skills', state: 'upcoming', status: 'Not started', detail: 'Starts after your upload.' };

    const approveStep: ProfileStep = approved
      ? { title: 'Approve your profile', state: 'complete', status: 'Done', detail: 'Bob matches you on this profile.' }
      : { title: 'Approve your profile', state: 'upcoming', status: 'Not started', detail: 'Approve the draft once it looks right.' };

    const matchStep: ProfileStep = !approved || !matching
      ? { title: 'Request a mentor', state: 'upcoming', status: 'Not started', detail: 'Available after approval.' }
      : matching.status === 'Matched1'
        ? { title: 'Request a mentor', state: 'complete', status: 'Mentor assigned', detail: 'Your mentor is in place.' }
        : matching.request
          ? { title: 'Request a mentor', state: 'waiting', status: 'Requested', detail: 'An administrator is reviewing it.' }
          : matching.canRequest
            ? { title: 'Request a mentor', state: 'current', status: 'To do', detail: 'Ask Bob for recommendations.' }
            : { title: 'Request a mentor', state: 'upcoming', status: 'Unavailable', detail: 'Matching is closed for now.' };

    return [uploadStep, reviewStep, approveStep, matchStep];
  });
  readonly completedSteps = computed(() => this.steps().filter(step => step.state === 'complete').length);
  readonly progressPercent = computed(() => Math.round(this.completedSteps() / this.steps().length * 100));
  readonly form = new FormGroup({
    skills: new FormControl('', { nonNullable: true }),
    careerGoals: new FormControl('', { nonNullable: true }),
    professionalBackground: new FormControl('', { nonNullable: true }),
    experience: new FormControl('', { nonNullable: true }),
    interests: new FormControl('', { nonNullable: true }),
    education: new FormControl('', { nonNullable: true }),
    yearsExperience: new FormControl<number | null>(null, {
      validators: [Validators.min(0), Validators.max(70), Validators.pattern(/^\d{1,2}$/)],
    }),
  });

  constructor() {
    this.destroyRef.onDestroy(() => clearTimeout(this.pollTimer));
    void this.refresh();
  }

  selectFile(input: HTMLInputElement): void {
    this.selectedFile.set(input.files?.item(0) ?? null);
    this.error.set('');
  }

  async upload(input: HTMLInputElement): Promise<void> {
    const file = this.selectedFile();
    if (!file || this.busy()) return;

    if (!/\.(pdf|docx|txt)$/i.test(file.name) || file.size === 0 || file.size > 5 * 1024 * 1024) {
      this.error.set('Choose a non-empty PDF, DOCX, or TXT resume up to 5 MB.');
      return;
    }

    await this.perform(async () => {
      await firstValueFrom(this.client.upload({ data: file, fileName: file.name }));
      this.selectedFile.set(null);
      input.value = '';
      this.status.set('Resume uploaded.');
    }, 'The resume could not be uploaded. Try again.');
  }

  async saveDraft(upload: ResumeUploadReview): Promise<void> {
    if (this.busy() || this.form.invalid) return;

    const values = this.form.getRawValue();
    const evidence: MenteeProfessionalEvidence = { yearsExperience: values.yearsExperience ?? undefined };
    for (const { key } of this.fields) {
      evidence[key] = values[key].split(',').map(value => value.trim()).filter(Boolean);
    }

    await this.perform(async () => {
      await firstValueFrom(this.client.revise(upload.uploadId, { revision: upload.revision, evidence }));
      this.status.set('Draft saved.');
    }, 'The draft could not be saved. Use the supported terms and remove personal details.');
  }

  async approveDraft(upload: ResumeUploadReview): Promise<void> {
    if (this.busy() || this.form.dirty) return;

    await this.perform(async () => {
      await firstValueFrom(this.client.approve(upload.uploadId, { revision: upload.revision }));
      this.status.set('Profile approved.');
    }, 'The draft could not be approved. Try again.');
  }

  async discardDraft(): Promise<void> {
    if (this.busy()) return;

    await this.perform(async () => {
      await firstValueFrom(this.client.discardDraft());
      this.status.set('Draft discarded. Your approved profile is active.');
    }, 'The draft could not be discarded. Try again.');
  }

  async requestMatch(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.status.set('');
    try {
      await firstValueFrom(this.matching.request());
      this.matchRequest.set(await firstValueFrom(this.matching.readRequest()));
      this.status.set('Mentor match requested.');
    } catch (error) {
      if (error instanceof ApiException && error.status === 409)
        this.error.set('Approve your mentee profile before requesting a match.');
      else
        await this.handleError(error, 'The match request could not be sent. Try again.');
    } finally {
      this.busy.set(false);
    }
  }

  async refresh(): Promise<void> {
    clearTimeout(this.pollTimer);
    const version = ++this.readVersion;
    try {
      const profile = await firstValueFrom(this.client.read());
      if (version !== this.readVersion || this.destroyRef.destroyed) return;
      this.profile.set(profile);
      this.loadDraft(profile.latestUpload);
      if (profile.approved)
        this.matchRequest.set(await firstValueFrom(this.matching.readRequest()));
      if (profile.latestUpload?.status === 'Processing') {
        this.pollTimer = setTimeout(() => void this.refresh(), 1_500);
      }
    } catch (error) {
      if (version === this.readVersion && !this.destroyRef.destroyed)
        await this.handleError(error, 'The profile could not be loaded.');
    }
  }

  stepTag(state: StepState): string {
    return stepTags[state];
  }

  stepLook(state: StepState): { card: string; marker: string; icon?: IconName } {
    return stepLooks[state];
  }

  replacementMessage(reason: string | undefined): string {
    if (reason === 'NoExtractablePdfText')
      return 'This PDF has no extractable text. Upload a text-based PDF, DOCX, or TXT resume.';
    if (reason === 'ProcessingFailed')
      return 'Your resume could not be processed right now. Upload it again to retry.';
    if (reason === 'NoSafeProfessionalEvidence')
      return 'Professional information could not be separated from personal details. Upload a revised resume with clear skills, experience, or education sections.';
    return 'This file could not be read. Upload a valid, unlocked PDF, DOCX, or TXT resume.';
  }

  private loadDraft(upload: ResumeUploadReview | undefined): void {
    const evidence = upload?.draft;
    if (!upload || !evidence) {
      this.reviewedDraft = undefined;
      return;
    }
    if (upload.uploadId === this.reviewedDraft?.uploadId && upload.revision === this.reviewedDraft.revision) return;

    this.reviewedDraft = { uploadId: upload.uploadId, revision: upload.revision };
    this.form.reset({
      skills: evidence.skills?.join(', ') ?? '',
      careerGoals: evidence.careerGoals?.join(', ') ?? '',
      professionalBackground: evidence.professionalBackground?.join(', ') ?? '',
      experience: evidence.experience?.join(', ') ?? '',
      interests: evidence.interests?.join(', ') ?? '',
      education: evidence.education?.join(', ') ?? '',
      yearsExperience: evidence.yearsExperience ?? null,
    });
  }

  private async perform(action: () => Promise<void>, fallback: string): Promise<void> {
    clearTimeout(this.pollTimer);
    ++this.readVersion;
    this.busy.set(true);
    this.error.set('');
    this.status.set('');
    try {
      await action();
      await this.refresh();
    } catch (error) {
      if (error instanceof ApiException && error.status === 409) {
        await this.refresh();
        this.error.set('This draft changed. Review the current draft and try again.');
      } else {
        await this.handleError(error, fallback);
        if (this.profile()?.latestUpload?.status === 'Processing')
          this.pollTimer = setTimeout(() => void this.refresh(), 1_500);
      }
    } finally {
      this.busy.set(false);
    }
  }

  private async handleError(error: unknown, fallback: string): Promise<void> {
    if (error instanceof ApiException && error.status === 401)
      await this.router.navigateByUrl('/sign-in');
    else if (error instanceof ApiException && error.status === 403)
      this.error.set('Your account cannot open a mentee profile.');
    else
      this.error.set(fallback);
  }
}
