import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule, NgForm } from '@angular/forms';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiException, MentorProfile, MentorProfilesClient } from './api.generated';
import { MentorHandoversPanel } from './offboarding/mentor-handovers.panel';
import { MentorParticipationPanel } from './offboarding/mentor-participation.panel';
import { Icon } from './shell/icon';

/** Maps a raw mentor matching status code to a human-readable label. */
export function mentorStatusLabel(status: string): string {
  if (status === 'UnMatched') return 'Not matched yet';
  if (status === 'InActive') return 'Not participating';
  const m = status.match(/^Matched(\d+)$/);
  if (m) {
    const n = Number(m[1]);
    return n === 1 ? 'Matched with 1 mentee' : `Matched with ${n} mentees`;
  }
  return status;
}

const fieldLabels: Record<string, string> = {
  BusinessUnit: 'Business unit',
  PrimaryMajor: 'Primary major',
  ProfessionalBackground: 'Professional background',
  YearsOfExperience: 'Years of professional experience',
  Skills: 'Skills',
  MentoringGoals: 'Mentoring goals',
  MentoringDisciplines: 'Disciplines to mentor',
  Interests: 'Interests',
  Preferences: 'Mentoring preferences',
  Location: 'Location',
  SchedulingAvailability: 'Scheduling availability',
  Capacity: 'Mentee capacity',
  IsParticipating: 'Participating',
};

@Component({
  imports: [FormsModule, Icon, MentorHandoversPanel, MentorParticipationPanel],
  templateUrl: './mentor-profile.page.html',
})
export class MentorProfilePage {
  private readonly api = inject(MentorProfilesClient);
  private readonly router = inject(Router);
  readonly profile = signal<MentorProfile | null>(null);
  readonly state = signal<'loading' | 'ready' | 'denied' | 'error'>('loading');
  readonly saving = signal(false);
  readonly saved = signal(false);
  readonly errors = signal<string[]>([]);
  readonly reviewSkills = computed(() => (this.profile()?.skills ?? []).filter(skill => skill.needsReview));
  // Tag color for the matching status: open to matches, full, or not participating.
  readonly statusTag = computed(() => {
    const profile = this.profile();
    if (!profile || profile.status === 'InActive') return '';
    return profile.availableSlots > 0 ? 'green' : 'blue';
  });

  statusLabel(status: string): string {
    return mentorStatusLabel(status);
  }

  businessUnit = '';
  primaryMajor = '';
  professionalBackground = '';
  yearsOfExperience: number | null = null;
  skills = '';
  mentoringGoals = '';
  mentoringDisciplines = '';
  interests = '';
  preferences = '';
  location = '';
  schedulingAvailability = '';
  participation = '';
  capacity = '';

  constructor() {
    void this.load();
  }

  async load(): Promise<void> {
    this.state.set('loading');
    try {
      this.populate(await firstValueFrom(this.api.get()));
      this.state.set('ready');
    } catch (error) {
      if (error instanceof ApiException && error.status === 404) {
        this.state.set('ready');
      } else if (!(await this.handleAccess(error))) {
        this.state.set('error');
      }
    }
  }

  // Shows the status and participation that follow a reported participation change without reloading the page.
  async refresh(): Promise<void> {
    try {
      this.populate(await firstValueFrom(this.api.get()));
    } catch (error) {
      await this.handleAccess(error);
    }
  }

  async save(form: NgForm): Promise<void> {
    if (form.invalid || this.saving()) return;

    this.saving.set(true);
    this.saved.set(false);
    this.errors.set([]);
    try {
      this.populate(await firstValueFrom(this.api.save({
        businessUnit: this.businessUnit.trim(),
        primaryMajor: this.primaryMajor.trim(),
        professionalBackground: this.professionalBackground.trim(),
        yearsOfExperience: this.yearsOfExperience ?? undefined,
        skills: this.skills.split(/[\n,]/).map(skill => skill.trim()).filter(Boolean),
        mentoringGoals: this.mentoringGoals.trim(),
        mentoringDisciplines: this.mentoringDisciplines.trim(),
        interests: this.interests.trim(),
        preferences: this.preferences.trim(),
        location: this.location.trim(),
        schedulingAvailability: this.schedulingAvailability.trim(),
        capacity: Number(this.capacity),
        isParticipating: this.participation === 'yes',
      })));
      this.saved.set(true);
    } catch (error) {
      if (await this.handleAccess(error)) return;
      const validation = error instanceof ApiException && error.status === 400
        ? error.result?.errors as Record<string, string[]> | undefined
        : undefined;
      this.errors.set(validation
        ? Object.entries(validation).flatMap(([field, messages]) =>
          messages.map(message => fieldLabels[field] ? `${fieldLabels[field]}. ${message}` : message))
        : ['The pilot could not save your profile. Try again.']);
    } finally {
      this.saving.set(false);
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

  private populate(profile: MentorProfile): void {
    this.profile.set(profile);
    this.businessUnit = profile.businessUnit;
    this.primaryMajor = profile.primaryMajor;
    this.professionalBackground = profile.professionalBackground;
    this.yearsOfExperience = profile.yearsOfExperience ?? null;
    this.skills = profile.skills.map(skill => skill.label).join(', ');
    this.mentoringGoals = profile.mentoringGoals;
    this.mentoringDisciplines = profile.mentoringDisciplines;
    this.interests = profile.interests;
    this.preferences = profile.preferences;
    this.location = profile.location;
    this.schedulingAvailability = profile.schedulingAvailability;
    this.participation = profile.isParticipating ? 'yes' : 'no';
    this.capacity = String(profile.capacity);
  }
}
