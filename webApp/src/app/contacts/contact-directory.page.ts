import { Component, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiException, DirectoryClient, DirectoryContact, IdentityClient, ParticipantSession } from '../api.generated';
import { pilotRoles } from '../pilot-roles';
import { Icon } from '../shell/icon';

const relationships: Record<string, string> = {
  CurrentMentor: 'Your current mentor',
  CurrentMentee: 'Your current mentee',
};

// Lists only the contacts the API returns for the caller. Each address is a mailto link, so selecting it opens the
// participant's default email client with the recipient filled in; the message is written and sent there.
@Component({
  imports: [Icon],
  template: `
    <section class="page">
      <header class="page-header">
        <h1>Contact directory</h1>
        <p class="page-description">{{ intro() }}</p>
      </header>
      @if (error()) {
        <p class="notice error" role="alert">{{ error() }}</p>
      }

      @if (contacts(); as list) {
        @if (list.length) {
          <div class="table-wrap">
            <table class="data-table">
              <caption>
                Contacts you can email
                <span class="ml-2 whitespace-nowrap text-sm font-normal text-ink-3">{{ list.length }} {{ list.length === 1 ? 'person' : 'people' }}</span>
              </caption>
              <thead>
                <tr><th scope="col">Name</th><th scope="col" class="hidden sm:table-cell">Role</th><th scope="col" class="hidden sm:table-cell">Email</th></tr>
              </thead>
              <tbody>
                @for (contact of list; track contact.userId) {
                  <tr>
                    <th scope="row" class="align-middle font-semibold wrap-anywhere">
                      <span class="flex items-center gap-3">
                        <span class="grid size-8 shrink-0 place-items-center self-start rounded-full bg-brand-soft text-xs font-semibold text-brand-ink sm:self-center"
                          aria-hidden="true">{{ initials(contact.name) }}</span>
                        <span class="grid min-w-0 justify-items-start gap-1">
                          {{ contact.name }}
                          <!-- Below 640 px the role and address stack under the name instead of squeezing into columns. -->
                          <span class="tag sm:hidden" [class.blue]="!!contact.relationship">{{ describe(contact) }}</span>
                          <a class="font-normal sm:hidden" [href]="'mailto:' + contact.email">{{ contact.email }}</a>
                        </span>
                      </span>
                    </th>
                    <td class="hidden align-middle sm:table-cell"><span class="tag" [class.blue]="!!contact.relationship">{{ describe(contact) }}</span></td>
                    <td class="hidden align-middle wrap-anywhere sm:table-cell"><a [href]="'mailto:' + contact.email">{{ contact.email }}</a></td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        } @else {
          <div class="empty-state grid justify-items-start gap-3">
            <span class="grid size-12 place-items-center rounded-xl bg-brand-soft text-brand-ink" aria-hidden="true">
              <talent-icon name="users" [size]="24" />
            </span>
            <h2 class="m-0 text-lg">No contacts yet</h2>
            <p class="m-0">{{ emptyMessage() }}</p>
          </div>
        }
      } @else if (!error()) {
        <p class="meta" role="status">Loading contacts…</p>
      }
    </section>
  `,
})
export class ContactDirectoryPage {
  private readonly api = inject(DirectoryClient);
  private readonly identity = inject(IdentityClient);
  private readonly router = inject(Router);

  readonly session = signal<ParticipantSession | null>(null);
  readonly contacts = signal<DirectoryContact[] | null>(null);
  readonly error = signal<string | null>(null);

  private readonly participant = computed(() => {
    const role = this.session()?.role;
    return role === 'Student' || role === 'Mentor';
  });

  readonly intro = computed(() => this.participant()
    ? 'Select an address to write to your current match in your email client.'
    : 'Select an address to write to a participant in your email client.');

  readonly emptyMessage = computed(() => this.participant()
    ? 'You have no current match. Your matchâ€™s email address appears here once an administrator assigns one.'
    : 'No participants are registered in your scope yet.');

  constructor() {
    void this.load();
  }

  initials(name: string): string {
    return name.split(/[\s._-]+/).filter(Boolean).slice(0, 2).map(part => part[0].toUpperCase()).join('');
  }

  describe(contact: DirectoryContact): string {
    return (contact.relationship && relationships[contact.relationship])
      ?? pilotRoles.find(role => role.name === contact.role)?.label ?? contact.role;
  }

  private async load(): Promise<void> {
    try {
      const session = await firstValueFrom(this.identity.session());
      if (session.mustChangePassword) {
        await this.router.navigateByUrl('/change-password');
        return;
      }
      this.session.set(session);
      this.contacts.set(await firstValueFrom(this.api.list()));
    } catch (error) {
      if (error instanceof ApiException && error.status === 401) {
        await this.router.navigateByUrl('/sign-in');
      } else {
        this.error.set(error instanceof ApiException && error.status === 403
          ? 'Your account does not have access to the contact directory.'
          : 'Could not load the contact directory. Refresh to try again.');
      }
    }
  }
}
