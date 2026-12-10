import { expect, test, type Page } from '@playwright/test';

async function registerAndSignIn(page: Page, role: string): Promise<void> {
  const username = `events-${crypto.randomUUID()}`;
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
}

test('a hybrid attendee joins the full in-person waitlist and is promoted when a place opens', async ({ browser, page }) => {
  const title = `Hybrid panel ${crypto.randomUUID()}`;
  const day = new Date(Date.now() + 7 * 24 * 60 * 60 * 1000).toISOString().slice(0, 10);
  await registerAndSignIn(page, 'University Administrator');
  await page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Manage events' }).click();
  await page.getByLabel('Event title').fill(title);
  await page.getByLabel('Description').fill('Join on campus or online.');
  await page.getByLabel('Starts at').fill(`${day}T14:00`);
  await page.getByLabel('Ends at').fill(`${day}T15:00`);
  await page.getByLabel('Format').selectOption({ label: 'Hybrid (in person and virtual)' });
  await page.getByLabel('In-person places').fill('1');
  await page.getByRole('button', { name: 'Create draft' }).click();
  const draft = page.getByRole('article').filter({ hasText: title });
  await expect(draft.getByText('In person: 1 of 1 places left · Virtual: no limit')).toBeVisible();
  await draft.getByRole('button', { name: 'Publish' }).click();
  await expect(draft.getByText('Published', { exact: true })).toBeVisible();

  const seated = await browser.newPage();
  const waiting = await browser.newPage();
  try {
    await registerAndSignIn(seated, 'Student (Mentee)');
    await seated.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Events', exact: true }).click();
    const seatedEvent = seated.getByRole('article').filter({ hasText: title });
    await expect(seatedEvent.getByText('1 in-person place left')).toBeVisible();
    await seatedEvent.getByRole('button', { name: 'Register in person' }).click();
    await expect(seatedEvent.getByText('Registered', { exact: true })).toBeVisible();
    await expect(seatedEvent.getByText('Attending in person')).toBeVisible();

    await registerAndSignIn(waiting, 'Student (Mentee)');
    await waiting.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Events', exact: true }).click();
    const waitingEvent = waiting.getByRole('article').filter({ hasText: title });
    await expect(waitingEvent.getByText('No in-person places left. You can join the waitlist.')).toBeVisible();
    await expect(waitingEvent.getByRole('button', { name: 'Register virtually' })).toBeVisible();
    await waitingEvent.getByRole('button', { name: 'Join in-person waitlist' }).click();
    await expect(waiting.getByText(`${title} is full for in-person attendance. You are number 1 on the waitlist.`)).toBeVisible();
    await expect(waitingEvent.getByText('Waitlisted: number 1 for in-person places')).toBeVisible();

    await seatedEvent.getByRole('button', { name: 'Cancel registration' }).click();
    await expect(seatedEvent.getByText('Registration cancelled', { exact: true })).toBeVisible();

    await waiting.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Notifications' }).click();
    await expect(waiting.getByText(`A place opened for ${title}. You are now registered for in-person attendance.`)).toBeVisible();
    await waiting.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Events' }).click();
    await expect(waitingEvent.getByText('Registered', { exact: true })).toBeVisible();
    await expect(waitingEvent.getByRole('button', { name: 'Show check-in QR' })).toBeVisible();
  } finally {
    await seated.close();
    await waiting.close();
  }
});
