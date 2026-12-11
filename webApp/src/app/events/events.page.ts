import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { EventAttendanceClient, EventsClient, IdentityClient, PilotEvent } from '../api.generated';
import { Icon } from '../shell/icon';
import { CheckInQr } from './check-in-qr';
import { checkInReference } from './check-in-reference';
import { eventApiErrors } from './event-api-error';
import { AttendanceFormat, attendanceFormats, attendanceLabel, endsSameDay, formatLabel, formatTag, seatsLeft } from './seats';

@Component({
  imports: [CheckInQr, DatePipe, Icon],
  templateUrl: './events.page.html',
})
export class EventsPage {
  private readonly api = inject(EventsClient);
  private readonly attendance = inject(EventAttendanceClient);
  private readonly identity = inject(IdentityClient);
  private readonly router = inject(Router);

  readonly dashboard = signal('');
  readonly events = signal<PilotEvent[] | null>(null);
  readonly busy = signal(false);
  readonly messages = signal<string[]>([]);
  readonly status = signal('');
  readonly passes = signal<Record<string, string>>({});

  readonly formatLabel = formatLabel;
  readonly formatTag = formatTag;
  readonly sameDay = endsSameDay;
  readonly seatsLeft = seatsLeft;
  readonly attendanceLabel = attendanceLabel;
  readonly attendanceFormats = attendanceFormats;

  constructor() {
    void this.load();
  }

  private async load(): Promise<void> {
    try {
      this.dashboard.set((await firstValueFrom(this.identity.session())).dashboardRoute);
      this.events.set(await firstValueFrom(this.api.browse()));
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, 'Could not load upcoming events. Refresh to try again.'));
    }
  }

  registrationOpen(event: PilotEvent): boolean {
    return Date.parse(event.startsAt) > Date.now();
  }

  reference(event: PilotEvent): string {
    return event.registrationId ? checkInReference(event.registrationId) : '';
  }

  showsCheckInPass(event: PilotEvent): boolean {
    return event.registrationStatus === 'Registered' && event.attendanceFormat === 'InPerson';
  }

  availability(event: PilotEvent, format: AttendanceFormat): string {
    const left = seatsLeft(event, format);
    const kind = event.format === 'Hybrid' ? `${attendanceLabel(format)} ` : '';
    if (left === undefined) return '';
    if (left === 0) return `No ${kind}places left. You can join the waitlist.`;
    return `${left} ${kind}${left === 1 ? 'place' : 'places'} left`;
  }

  registerLabel(event: PilotEvent, format: AttendanceFormat): string {
    const full = seatsLeft(event, format) === 0;
    if (event.format !== 'Hybrid') return full ? 'Join waitlist' : 'Register';
    const how = format === 'InPerson' ? 'in person' : 'virtually';
    return full ? `Join ${attendanceLabel(format)} waitlist` : `Register ${how}`;
  }

  async toggleCheckInPass(event: PilotEvent): Promise<void> {
    if (this.passes()[event.id]) {
      this.passes.update(({ [event.id]: _, ...rest }) => rest);
      return;
    }
    if (this.busy()) return;

    this.busy.set(true);
    this.messages.set([]);
    try {
      const { token } = await firstValueFrom(this.attendance.checkInPass(event.id));
      this.passes.update(passes => ({ ...passes, [event.id]: token }));
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, 'Could not load your check-in QR code. Try again.'));
    } finally {
      this.busy.set(false);
    }
  }

  async register(event: PilotEvent, format: AttendanceFormat): Promise<void> {
    await this.change(async () => {
      const place = await firstValueFrom(this.api.register(event.id, event.format === 'Hybrid' ? format : undefined));
      // Another request may have taken the last place first; the response is the participant's current place.
      this.status.set(place.status === 'Waitlisted'
        ? `${event.title} is full for ${attendanceLabel(place.attendanceFormat)} attendance. You are number ${place.waitlistPosition} on the waitlist.`
        : `You are registered for ${event.title}.`);
    });
  }

  async withdraw(event: PilotEvent): Promise<void> {
    if (!window.confirm(`Cancel your registration for ${event.title}?`)) return;
    await this.change(async () => {
      await firstValueFrom(this.api.withdraw(event.id));
      this.passes.update(({ [event.id]: _, ...rest }) => rest);
    });
  }

  private async change(action: () => Promise<void>): Promise<void> {
    if (this.busy()) return;

    this.busy.set(true);
    this.messages.set([]);
    this.status.set('');
    try {
      await action();
      this.events.set(await firstValueFrom(this.api.browse()));
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, 'Could not update your registration. Try again.'));
    } finally {
      this.busy.set(false);
    }
  }
}
