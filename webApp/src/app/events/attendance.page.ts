import { DatePipe } from '@angular/common';
import { Component, ElementRef, computed, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import {
  AttendanceRegistrant, AttendanceResult, AttendanceRoster, EventAttendanceClient, EventsClient, PilotEvent,
} from '../api.generated';
import { Icon } from '../shell/icon';
import { checkInReference } from './check-in-reference';
import { eventApiErrors } from './event-api-error';

@Component({
  imports: [DatePipe, FormsModule, Icon, RouterLink],
  templateUrl: './attendance.page.html',
})
export class AttendancePage {
  private readonly attendance = inject(EventAttendanceClient);
  private readonly events = inject(EventsClient);
  private readonly router = inject(Router);
  private readonly eventId = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  private readonly scanField = viewChild<ElementRef<HTMLInputElement>>('scanField');

  readonly event = signal<PilotEvent | null>(null);
  readonly roster = signal<AttendanceRoster | null>(null);
  readonly busy = signal(false);
  readonly messages = signal<string[]>([]);
  readonly status = signal('Loading attendance…');
  readonly recordedCount = computed(() => this.roster()?.attendees.filter(item => item.recordedAt).length ?? 0);
  readonly recordedPercent = computed(() => {
    const total = this.roster()?.attendees.length ?? 0;
    return total ? Math.round((this.recordedCount() / total) * 100) : 0;
  });

  scannedCode = '';

  constructor() {
    void this.load();
  }

  attendeeName(attendee: { username: string | undefined; registrationId: string }): string {
    return attendee.username ?? `Participant ${checkInReference(attendee.registrationId)}`;
  }

  reference(attendee: AttendanceRegistrant): string {
    return checkInReference(attendee.registrationId);
  }

  // A keyboard scanner can send the next code while the previous one is still being recorded. Each code is taken
  // from the field straight away and records run one after another (manual records join the same queue), so no
  // scan is dropped or cleared unread.
  private scans: Promise<void> = Promise.resolve();

  recordScan(): Promise<void> {
    const token = this.scannedCode.trim();
    this.scannedCode = '';
    this.scanField()?.nativeElement.focus();
    if (!token) return this.scans;

    return this.scans = this.scans.then(() =>
      this.record(() => firstValueFrom(this.attendance.recordScan(this.eventId, { token }))));
  }

  recordManual(attendee: AttendanceRegistrant): Promise<void> {
    return this.scans = this.scans.then(() => this.record(() =>
      firstValueFrom(this.attendance.recordManual(this.eventId, { registrationId: attendee.registrationId }))));
  }

  private async record(action: () => Promise<AttendanceResult>): Promise<void> {
    this.busy.set(true);
    this.messages.set([]);
    this.status.set('');
    try {
      const result = await action();
      this.status.set(this.describe(result));
      this.roster.set(await firstValueFrom(this.attendance.roster(this.eventId)));
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, 'Could not record attendance. Try again.'));
    } finally {
      this.busy.set(false);
    }
  }

  private describe(result: AttendanceResult): string {
    const name = this.attendeeName(result);
    const time = new Date(result.recordedAt).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });
    const modality = result.modality === 'Virtual' ? 'virtual' : 'in person';
    return result.alreadyRecorded
      ? `Already checked in: ${name} was recorded ${modality} at ${time}.`
      : `Attendance recorded: ${name}, ${modality}, at ${time}.`;
  }

  private async load(): Promise<void> {
    try {
      const [event, roster] = await Promise.all([
        firstValueFrom(this.events.getManaged(this.eventId)),
        firstValueFrom(this.attendance.roster(this.eventId)),
      ]);
      this.event.set(event);
      this.roster.set(roster);
    } catch (error) {
      this.messages.set(await eventApiErrors(this.router, error, 'Could not load attendance. Refresh to try again.'));
    } finally {
      this.status.set('');
    }
  }
}
