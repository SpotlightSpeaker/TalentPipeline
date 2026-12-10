import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule, NgForm } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { EventDetails, EventsClient, IdentityClient, PilotEvent } from '../api.generated';
import { Icon } from '../shell/icon';
import { eventApiErrors } from './event-api-error';
import { endsSameDay, formatLabel, formatTag, seatsLeft } from './seats';

@Component({
  imports: [DatePipe, FormsModule, Icon, RouterLink],
  templateUrl: './manage-events.page.html',
})
export class ManageEventsPage {
  private readonly api = inject(EventsClient);
  private readonly identity = inject(IdentityClient);
  private readonly router = inject(Router);

  readonly dashboard = signal('');
  readonly events = signal<PilotEvent[] | null>(null);
  readonly busy = signal(false);
  readonly messages = signal<string[]>([]);
  readonly status = signal('');
  readonly editing = signal<PilotEvent | null>(null);
  readonly confirmingCancellation = signal<string | null>(null);

  title = '';
  description = '';
  startsAt = '';
  endsAt = '';
  format = 'InPerson';
  inPersonCapacity: number | null = null;
  virtualCapacity: number | null = null;

  readonly formatLabel = formatLabel;
  readonly formatTag = formatTag;
  readonly sameDay = endsSameDay;

  constructor() {
    void this.load();
  }

  edit(event: PilotEvent): void {
    this.editing.set(event);
    this.title = event.title;
    this.description = event.description;
    this.startsAt = this.toLocalInput(event.startsAt);
    this.endsAt = this.toLocalInput(event.endsAt);
    this.format = event.format;
    this.inPersonCapacity = event.inPersonCapacity ?? null;
    this.virtualCapacity = event.virtualCapacity ?? null;
    this.messages.set([]);
  }

  resetForm(): void {
    this.editing.set(null);
    this.title = '';
    this.description = '';
    this.startsAt = '';
    this.endsAt = '';
    this.format = 'InPerson';
    this.inPersonCapacity = null;
    this.virtualCapacity = null;
  }

  async save(form: NgForm): Promise<void> {
    if (form.invalid || !this.title.trim() || !this.description.trim()) return;

    const startsAt = new Date(this.startsAt);
    const endsAt = new Date(this.endsAt);
    if (!(endsAt > startsAt)) {
      this.messages.set(['The end time must be after the start time.']);
      return;
    }

    const details: EventDetails = {
      title: this.title.trim(),
      description: this.description.trim(),
      startsAt: startsAt.toISOString(),
      endsAt: endsAt.toISOString(),
      format: this.format,
      inPersonCapacity: this.offers('InPerson') ? this.inPersonCapacity ?? undefined : undefined,
      virtualCapacity: this.offers('Virtual') ? this.virtualCapacity ?? undefined : undefined,
    };
    const event = this.editing();
    await this.update(async () => {
      if (event) {
        await firstValueFrom(this.api.edit(event.id, details));
      } else {
        await firstValueFrom(this.api.create(details));
      }
      this.resetForm();
      form.resetForm({ title: '', description: '', startsAt: '', endsAt: '', format: 'InPerson', inPersonCapacity: null, virtualCapacity: null });
    }, event ? 'Event updated.' : 'Draft created.');
  }

  async publish(event: PilotEvent): Promise<void> {
    await this.update(() => firstValueFrom(this.api.publish(event.id)), 'Event published.');
  }

  async cancel(event: PilotEvent): Promise<void> {
    await this.update(async () => {
      await firstValueFrom(this.api.cancel(event.id));
      this.confirmingCancellation.set(null);
      if (this.editing()?.id === event.id) this.resetForm();
    }, 'Event cancelled.');
  }

  private async load(): Promise<void> {
    try {
      this.dashboard.set((await firstValueFrom(this.identity.session())).dashboardRoute);
      this.events.set(await firstValueFrom(this.api.listManaged()));
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, 'Could not load events. Refresh to try again.'));
    }
  }

  private async update(action: () => Promise<void>, message: string): Promise<void> {
    if (this.busy()) return;

    this.busy.set(true);
    this.messages.set([]);
    this.status.set('');
    try {
      await action();
      this.events.set(await firstValueFrom(this.api.listManaged()));
      this.status.set(message);
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, 'Could not update the event. Try again.'));
    } finally {
      this.busy.set(false);
    }
  }

  /** Whether the format being edited offers this kind of attendance. */
  offers(attendance: 'InPerson' | 'Virtual'): boolean {
    return this.format === 'Hybrid' || this.format === attendance;
  }

  places(event: PilotEvent): string {
    const describe = (label: string, capacity: number | undefined, left: number | undefined): string =>
      capacity === undefined || capacity === null ? `${label}: no limit` : `${label}: ${left ?? capacity} of ${capacity} places left`;
    const parts: string[] = [];
    if (event.format !== 'Virtual') parts.push(describe('In person', event.inPersonCapacity, seatsLeft(event, 'InPerson')));
    if (event.format !== 'InPerson') parts.push(describe('Virtual', event.virtualCapacity, seatsLeft(event, 'Virtual')));
    return parts.join(' · ');
  }

  /** How full each limited format is, for the capacity bars beside the places text. */
  capacityBars(event: PilotEvent): { label: string; percent: number }[] {
    const bar = (label: string, capacity: number | undefined, left: number | undefined) =>
      capacity ? [{ label, percent: Math.min(100, Math.round(((capacity - (left ?? capacity)) / capacity) * 100)) }] : [];
    return [
      ...(event.format !== 'Virtual' ? bar('In person', event.inPersonCapacity, seatsLeft(event, 'InPerson')) : []),
      ...(event.format !== 'InPerson' ? bar('Virtual', event.virtualCapacity, seatsLeft(event, 'Virtual')) : []),
    ];
  }

  private toLocalInput(iso: string): string {
    const date = new Date(iso);
    return new Date(date.getTime() - date.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
  }
}
