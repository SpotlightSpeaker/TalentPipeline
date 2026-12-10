import { Component, inject, signal } from '@angular/core';
import { FormsModule, NgForm } from '@angular/forms';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiException, IdentityClient, ParticipantSession } from '../api.generated';
import { readApiErrors } from './api-errors';
import { Icon } from '../shell/icon';

@Component({
  imports: [FormsModule, Icon],
  templateUrl: './change-password.page.html',
})
export class ChangePasswordPage {
  private readonly identity = inject(IdentityClient);
  private readonly router = inject(Router);
  readonly session = signal<ParticipantSession | null>(null);
  readonly working = signal(false);
  readonly errors = signal<string[]>([]);
  currentPassword = '';
  newPassword = '';
  confirmPassword = '';

  constructor() {
    void this.load();
  }

  async submit(form: NgForm): Promise<void> {
    if (this.working() || form.invalid) return;

    this.errors.set([]);
    this.working.set(true);
    try {
      const session = await firstValueFrom(this.identity.changePassword({
        currentPassword: this.currentPassword,
        newPassword: this.newPassword,
        confirmPassword: this.confirmPassword,
      }));
      await this.router.navigateByUrl(session.dashboardRoute);
    } catch (error) {
      await this.handleError(error);
    } finally {
      this.working.set(false);
    }
  }

  private async load(): Promise<void> {
    try {
      this.session.set(await firstValueFrom(this.identity.session()));
    } catch (error) {
      await this.handleError(error);
    }
  }

  private async handleError(error: unknown): Promise<void> {
    if (error instanceof ApiException && error.status === 401) await this.router.navigateByUrl('/sign-in');
    else this.errors.set(readApiErrors(error));
  }
}
