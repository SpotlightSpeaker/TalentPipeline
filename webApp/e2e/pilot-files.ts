import { existsSync, readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';

// Local files the browser-test app writes instead of handing them to a person: the pilot-admin credential
// handoff and outgoing mail. playwright.config passes the same paths to the app.
export const e2eFilesRoot = path.resolve(__dirname, '..', '.e2e', process.env['TALENT_E2E_PORT'] ?? '5180');
export const adminHandoffPath = path.join(e2eFilesRoot, 'pilot-admin-credential.txt');
export const mailPickupDirectory = path.join(e2eFilesRoot, 'mail');

export function readTemporaryAdminPassword(): string {
  const match = /Temporary password: (\S+)/.exec(readFileSync(adminHandoffPath, 'utf8'));
  if (!match) throw new Error(`No temporary password in ${adminHandoffPath}`);
  return match[1];
}

// Returns the reset link from the newest message addressed to the recipient.
export function readResetLink(recipient: string): string | undefined {
  if (!existsSync(mailPickupDirectory)) return undefined;
  const messages = readdirSync(mailPickupDirectory).filter(name => name.endsWith('.eml')).sort().reverse()
    .map(name => decodeQuotedPrintable(readFileSync(path.join(mailPickupDirectory, name), 'utf8')))
    .filter(message => new RegExp(`^To: .*${recipient.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}`, 'mi').test(message));
  return messages.length ? /https?:\/\/\S+\/reset-password\?\S+/.exec(messages[0])?.[0] : undefined;
}

// Decode only quoted-printable messages: in a plain message "user=86..." would otherwise lose its "=86".
function decodeQuotedPrintable(message: string): string {
  if (!/^Content-Transfer-Encoding:\s*quoted-printable/mi.test(message)) return message;
  return message.replace(/=\r?\n/g, '').replace(/=([0-9A-F]{2})/g, (_, hex: string) => String.fromCharCode(parseInt(hex, 16)));
}
