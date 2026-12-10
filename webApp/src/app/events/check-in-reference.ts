/** A short reference staff can match on the roster when an attendee has no username or the QR code cannot be scanned. */
export function checkInReference(registrationId: string): string {
  return registrationId.replaceAll('-', '').slice(0, 8).toUpperCase();
}
