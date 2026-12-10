import { existsSync, readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { mailPickupDirectory } from './pilot-files';

// Returns the survey link from a feedback invitation in the browser-test mail pickup directory.
function readSurveyLink(recipient: string, title: string): string | undefined {
  if (!existsSync(mailPickupDirectory)) return undefined;
  const message = readdirSync(mailPickupDirectory).filter(name => name.endsWith('.eml'))
    .map(name => readFileSync(path.join(mailPickupDirectory, name), 'utf8').replace(/=\r?\n/g, ''))
    .find(text => text.includes(`To: ${recipient}`) && text.includes(title));
  return message ? /https?:\/\/\S+\/feedback\/[0-9a-f-]{36}/.exec(message)?.[0] : undefined;
}

async function registerAndSignIn(page: Page, role: string): Promise<string> {
  const username = `feedback-${crypto.randomUUID()}`;
  const password = 'Synthetic!Pilot2026';
  await page.goto('/register');
  await page.getByLabel('Pilot role').selectOption({ label: role });
  await page.getByLabel('Username (optional)').fill(username);
  await page.getByLabel('Recovery email').fill(`${username}@example.test`);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByLabel('Confirm password').fill(password);
  await page.getByRole('button', { name: 'Create account' }).click();
  await expect(page.getByText('Account created. Sign in to continue.')).toBeVisible();
  await page.getByLabel('Username or email').fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: `${role} dashboard` })).toBeVisible();
  return username;
}

const localDateInput = (timestamp: number): string => {
  const time = new Date(timestamp);
  return new Date(timestamp - time.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
};

test('a virtual attendee recorded after the event receives a survey and submits it once', async ({ browser, page }) => {
  const title = `Feedback webinar ${crypto.randomUUID()}`;
  const now = Date.now();
  await registerAndSignIn(page, 'IBM Program Administrator');
  await page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Manage events' }).click();
  await page.getByLabel('Event title').fill(title);
  await page.getByLabel('Description').fill('A synthetic webinar for the feedback survey.');
  await page.getByLabel('Format').selectOption({ label: 'Virtual' });
  await page.getByLabel('Starts at').fill(localDateInput(now + 10 * 60_000));
  await page.getByLabel('Ends at').fill(localDateInput(now + 70 * 60_000));
  await page.getByRole('button', { name: 'Create draft' }).click();
  const card = page.getByRole('article').filter({ hasText: title });
  await card.getByRole('button', { name: 'Publish' }).click();
  await expect(card.getByText('Published', { exact: true })).toBeVisible();

  const attendee = await browser.newPage();
  try {
    const username = await registerAndSignIn(attendee, 'Student (Mentee)');
    await attendee.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Events', exact: true }).click();
    await attendee.getByRole('article').filter({ hasText: title }).getByRole('button', { name: 'Register' }).click();

    // Move the session into the past so it has ended; staff then reconcile virtual attendance afterwards.
    const managed = await (await page.request.get('/api/events/manage')).json() as { id: string; title: string }[];
    const id = managed.find(item => item.title === title)!.id;
    const moved = await page.request.put(`/api/events/manage/${id}`, {
      data: {
        title, description: 'A synthetic webinar for the feedback survey.', format: 'Virtual',
        startsAt: new Date(now - 2 * 3_600_000).toISOString(), endsAt: new Date(now - 3_600_000).toISOString(),
      },
    });
    expect(moved.ok()).toBeTruthy();
    await page.goto(`/events/manage/${id}/attendance`);
    await page.getByRole('button', { name: `Record virtual attendance for ${username}` }).click();
    await expect(page.getByRole('status')).toHaveText(/Attendance recorded/);

    await attendee.goto('/notifications');
    const invitation = attendee.getByText(`Share your feedback on ${title}. The survey closes in 7 days.`);
    await expect(async () => {
      await attendee.reload();
      await expect(invitation).toBeVisible({ timeout: 1_000 });
    }).toPass({ timeout: 90_000 });
    await expect.poll(() => readSurveyLink(`${username}@example.test`, title)).toBeTruthy();
    const surveyLink = readSurveyLink(`${username}@example.test`, title)!;
    await attendee.getByRole('article').filter({ has: invitation }).getByRole('link', { name: 'Open survey' }).click();
    await expect(attendee).toHaveURL(surveyLink);

    await expect(attendee.getByRole('heading', { name: title })).toBeVisible();
    await expect(attendee.getByText('Event organizers and speakers see only combined results.', { exact: false })).toBeVisible();
    await attendee.getByRole('button', { name: 'Submit feedback' }).click();
    await expect(attendee.getByRole('alert')).toContainText('Rate event quality.');
    await attendee.getByRole('group', { name: /Event quality/ }).getByLabel('4 – Very good').check();
    await attendee.getByRole('group', { name: /Speaker quality/ }).getByLabel('5 – Excellent').check();
    await attendee.getByRole('group', { name: /Relevance to my goals/ }).getByLabel('3 – Good').check();
    await attendee.getByLabel('What was most useful? (optional)').fill('The live demo.');
    await attendee.getByRole('button', { name: 'Submit feedback' }).click();
    await expect(attendee.getByRole('status')).toHaveText('Thank you. Your feedback was submitted and cannot be changed.');

    await attendee.reload();
    await expect(attendee.getByText('You already submitted this survey.')).toBeVisible();
    await attendee.getByRole('link', { name: 'All surveys' }).click();
    const listed = attendee.getByRole('article').filter({ hasText: title });
    await expect(listed.getByText('Submitted', { exact: true })).toBeVisible();
  } finally {
    await attendee.close();
  }
});
