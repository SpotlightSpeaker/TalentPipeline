import { Component, computed, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { filter, firstValueFrom } from 'rxjs';
import { ApiException, IdentityClient, ParticipantSession } from '../api.generated';
import { pilotRoleLabel } from '../pilot-roles';
import { Icon } from './icon';
import { navigationFor, NavItem } from './navigation';

/** Routes a signed-out person uses; they get the bare header and no navigation. */
const accountRoutes = ['/sign-in', '/register', '/forgot-password', '/reset-password', '/change-password'];

@Component({
  selector: 'talent-app',
  imports: [Icon, RouterLink, RouterOutlet],
  templateUrl: './app-shell.html',
  host: { '[class.menu-open]': 'menuOpen()' },
})
export class AppShell {
  private readonly identity = inject(IdentityClient);
  private readonly router = inject(Router);
  private readonly url = signal(this.router.url);

  readonly session = signal<ParticipantSession | null>(null);
  readonly menuOpen = signal(false);
  readonly signingOut = signal(false);
  readonly signOutFailed = signal(false);
  readonly roleLabel = computed(() => pilotRoleLabel(this.session()?.role));
  readonly groups = computed(() => {
    const account = this.session();
    return account && !account.mustChangePassword ? navigationFor(account.role) : [];
  });
  /** The navigation item whose route is the longest prefix of the current address. */
  readonly activeRoute = computed(() => {
    const path = this.url().split(/[?#]/)[0];
    const routes = this.groups().flatMap(group => group.items.map(item => item.route));
    return routes.filter(route => path === route || path.startsWith(route + '/'))
      .sort((a, b) => b.length - a.length)[0] ?? null;
  });
  readonly onHome = computed(() => this.url().startsWith('/dashboard/'));

  constructor() {
    this.router.events.pipe(
      filter((event): event is NavigationEnd => event instanceof NavigationEnd),
      takeUntilDestroyed(inject(DestroyRef)),
    ).subscribe(event => {
      this.url.set(event.urlAfterRedirects);
      this.menuOpen.set(false);
      void this.refreshSession(event.urlAfterRedirects);
    });
  }

  isActive(item: NavItem): boolean {
    return this.activeRoute() === item.route;
  }

  linkClass(active: boolean): string {
    return active
      ? 'flex min-h-9 items-center gap-3 rounded-lg bg-brand-soft px-3 py-2 text-sm font-medium text-brand-ink no-underline hover:no-underline'
      : 'flex min-h-9 items-center gap-3 rounded-lg px-3 py-2 text-sm text-ink-2 no-underline hover:bg-surface-hover hover:text-ink hover:no-underline';
  }

  toggleMenu(): void {
    this.menuOpen.update(open => !open);
  }

  closeMenu(): void {
    this.menuOpen.set(false);
  }

  async signOut(): Promise<void> {
    this.signingOut.set(true);
    this.signOutFailed.set(false);
    try {
      await firstValueFrom(this.identity.logout());
      this.session.set(null);
      await this.router.navigateByUrl('/sign-in');
    } catch (error) {
      if (error instanceof ApiException && error.status === 401) {
        this.session.set(null);
        await this.router.navigateByUrl('/sign-in');
      } else {
        this.signOutFailed.set(true);
      }
    } finally {
      this.signingOut.set(false);
    }
  }

  private async refreshSession(url: string): Promise<void> {
    if (accountRoutes.some(route => url === route || url.startsWith(route + '?') || url.startsWith(route + '/'))) {
      this.session.set(null);
      return;
    }
    const current = this.session();
    if (current && !current.mustChangePassword) {
      return;
    }
    try {
      this.session.set(await firstValueFrom(this.identity.session()));
    } catch {
      // Signed out or unavailable: pages handle their own redirects, so the shell just shows no navigation.
      this.session.set(null);
    }
  }
}
