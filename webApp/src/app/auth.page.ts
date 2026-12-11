import { Component, inject, signal } from '@angular/core';
import { FormsModule, NgForm } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiException, IdentityClient } from './api.generated';
import { pilotRoles } from './pilot-roles';

@Component({
  imports: [FormsModule, RouterLink],
  templateUrl: './auth.page.html',
})
export class AuthPage {
  private readonly identity = inject(IdentityClient);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  readonly registration = this.route.snapshot.routeConfig?.path === 'register';
  readonly registered = this.route.snapshot.queryParamMap.get('registered') === 'true';
  readonly passwordReset = this.route.snapshot.queryParamMap.get('reset') === 'true';
  readonly roles = pilotRoles;
  readonly working = signal(false);
  readonly errors = signal<string[]>([]);
  role = '';
  firstName = '';
  lastName = '';
  username = '';
  recoveryEmail = '';
  login = '';
  password = '';
  confirmPassword = '';

  async submit(form: NgForm): Promise<void> {
    if (this.working() || form.invalid) return;

    this.errors.set([]);
    this.working.set(true);
    try {
      if (this.registration) {
        await firstValueFrom(this.identity.register({
          firstName: this.firstName.trim(),
          lastName: this.lastName.trim(),
          username: this.username.trim() || undefined,
          recoveryEmail: this.recoveryEmail.trim(),
          password: this.password,
          confirmPassword: this.confirmPassword,
          role: this.role,
        }));
        await this.router.navigate(['/sign-in'], { queryParams: { registered: true } });
      } else {
        const session = await firstValueFrom(this.identity.login({ login: this.login.trim(), password: this.password }));
        await this.router.navigateByUrl(session.dashboardRoute);
      }
    } catch (error) {
      this.errors.set(this.getErrors(error));
    } finally {
      this.working.set(false);
    }
  }

  private getErrors(error: unknown): string[] {
    if (error instanceof ApiException && error.status === 400) {
      const validation = (error.result ?? {}) as {
        errors?: Record<string, string[]>;
      };
      if (validation.errors) return Object.values(validation.errors).flat();
    }

    if (error instanceof ApiException && error.status === 401) {
      return ['Unable to sign in. Check your credentials and try again.'];
    }

    return ['The pilot could not complete your request. Try again.'];
  }
}
