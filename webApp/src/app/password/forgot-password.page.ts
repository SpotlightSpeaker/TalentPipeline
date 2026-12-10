import { Component, inject, signal } from '@angular/core';
import { FormsModule, NgForm } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { IdentityClient } from '../api.generated';
import { readApiErrors } from './api-errors';
import { Icon } from '../shell/icon';

@Component({
  imports: [FormsModule, Icon, RouterLink],
  templateUrl: './forgot-password.page.html',
})
export class ForgotPasswordPage {
  private readonly identity = inject(IdentityClient);
  readonly working = signal(false);
  readonly sent = signal(false);
  readonly errors = signal<string[]>([]);
  login = '';

  async submit(form: NgForm): Promise<void> {
    if (this.working() || form.invalid) return;

    this.errors.set([]);
    this.working.set(true);
    try {
      await firstValueFrom(this.identity.requestPasswordRecovery({ login: this.login.trim() }));
      this.sent.set(true);
    } catch (error) {
      this.errors.set(readApiErrors(error));
    } finally {
      this.working.set(false);
    }
  }
}
