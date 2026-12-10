import { Component, inject, signal } from '@angular/core';
import { FormsModule, NgForm } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { IdentityClient } from '../api.generated';
import { readApiErrors } from './api-errors';
import { Icon } from '../shell/icon';

@Component({
  imports: [FormsModule, Icon, RouterLink],
  templateUrl: './reset-password.page.html',
})
export class ResetPasswordPage {
  private readonly identity = inject(IdentityClient);
  private readonly router = inject(Router);
  private readonly query = inject(ActivatedRoute).snapshot.queryParamMap;
  readonly userId = this.query.get('user') ?? '';
  readonly token = this.query.get('token') ?? '';
  readonly working = signal(false);
  readonly errors = signal<string[]>([]);
  newPassword = '';
  confirmPassword = '';

  async submit(form: NgForm): Promise<void> {
    if (this.working() || form.invalid) return;

    this.errors.set([]);
    this.working.set(true);
    try {
      await firstValueFrom(this.identity.resetPassword({
        userId: this.userId,
        token: this.token,
        newPassword: this.newPassword,
        confirmPassword: this.confirmPassword,
      }));
      await this.router.navigate(['/sign-in'], { queryParams: { reset: true } });
    } catch (error) {
      this.errors.set(readApiErrors(error));
    } finally {
      this.working.set(false);
    }
  }
}
