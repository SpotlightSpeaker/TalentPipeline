import { Component, computed, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiException, DashboardsClient, IdentityClient, ParticipantSession, RoleDashboard } from './api.generated';
import { Icon } from './shell/icon';
import { navigationFor } from './shell/navigation';

@Component({
  imports: [Icon, RouterLink],
  templateUrl: './dashboard.page.html',
})
export class DashboardPage {
  private readonly dashboardApi = inject(DashboardsClient);
  private readonly identity = inject(IdentityClient);
  private readonly router = inject(Router);
  private readonly routes = {
    student: () => this.dashboardApi.student(),
    mentor: () => this.dashboardApi.mentor(),
    'ibm-program-administrator': () => this.dashboardApi.ibmProgramAdministrator(),
    'university-administrator': () => this.dashboardApi.universityAdministrator(),
  };
  readonly session = signal<ParticipantSession | null>(null);
  readonly dashboard = signal<RoleDashboard | null>(null);
  readonly unavailable = signal<'denied' | 'error' | null>(null);
  readonly groups = computed(() => navigationFor(this.session()?.role));
  /** The role's main task: the first tool in its navigation. */
  readonly featured = computed(() => this.groups()[0]?.items[0] ?? null);
  /** The other tools, by group, without the featured one. */
  readonly otherGroups = computed(() => this.groups()
    .map(group => ({ ...group, items: group.items.filter(item => item !== this.featured()) }))
    .filter(group => group.items.length));

  constructor() {
    inject(ActivatedRoute).paramMap.pipe(takeUntilDestroyed(inject(DestroyRef)))
      .subscribe(parameters => void this.load(parameters.get('role')));
  }

  private async load(role: string | null): Promise<void> {
    this.dashboard.set(null);
    this.unavailable.set(null);
    try {
      const session = await firstValueFrom(this.identity.session());
      if (session.mustChangePassword) {
        await this.router.navigateByUrl('/change-password');
        return;
      }
      this.session.set(session);
      if (!role || !Object.hasOwn(this.routes, role)) {
        this.unavailable.set('denied');
        return;
      }
      this.dashboard.set(await firstValueFrom(this.routes[role as keyof typeof this.routes]()));
    } catch (error) {
      if (error instanceof ApiException && error.status === 401) {
        await this.router.navigateByUrl('/sign-in');
      } else {
        this.unavailable.set(error instanceof ApiException && error.status === 403 ? 'denied' : 'error');
      }
    }
  }
}
