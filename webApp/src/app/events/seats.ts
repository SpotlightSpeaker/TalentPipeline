import { PilotEvent } from '../api.generated';

export type AttendanceFormat = 'InPerson' | 'Virtual';

export function formatLabel(format: string): string {
  return format === 'Virtual' ? 'Virtual' : format === 'Hybrid' ? 'Hybrid: in person or virtual' : 'In person';
}

/** Whether an event ends on the day it starts, so its end needs only a time. */
export function endsSameDay(event: PilotEvent): boolean {
  return new Date(event.startsAt).toDateString() === new Date(event.endsAt).toDateString();
}

/** Short format name for a tag on an event card. */
export function formatTag(format: string): string {
  return format === 'Virtual' ? 'Virtual' : format === 'Hybrid' ? 'Hybrid' : 'In person';
}

export function attendanceLabel(format: string | undefined): string {
  return format === 'Virtual' ? 'virtual' : 'in-person';
}

/** The formats a participant can choose for this event. */
export function attendanceFormats(event: PilotEvent): AttendanceFormat[] {
  return event.format === 'Hybrid' ? ['InPerson', 'Virtual'] : [event.format === 'Virtual' ? 'Virtual' : 'InPerson'];
}

/** Places left in a format, or undefined when the format has no limit. */
export function seatsLeft(event: PilotEvent, format: AttendanceFormat): number | undefined {
  const left = format === 'InPerson' ? event.inPersonSeatsLeft : event.virtualSeatsLeft;
  return left === null || left === undefined ? undefined : Math.max(left, 0);
}

