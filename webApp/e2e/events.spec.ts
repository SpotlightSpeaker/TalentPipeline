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

test('a published event can be registered for and cancelled from the participant dashboard', async ({ browser, page }) => {
  const title = `Synthetic campus event ${crypto.randomUUID()}`;
  const day = new Date(Date.now() + 7 * 24 * 60 * 60 * 1000).toISOString().slice(0, 10);
  await registerAndSignIn(page, 'University Administrator');
  await page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Manage events' }).click();
  await page.getByLabel('Event title').fill(title);
  await page.getByLabel('Description').fill('Meet employers from the pilot network.');
  await page.getByLabel('Starts at').fill(`${day}T14:00`);
  await page.getByLabel('Ends at').fill(`${day}T15:00`);
  await page.getByRole('button', { name: 'Create draft' }).click();
  const draft = page.getByRole('article').filter({ hasText: title });
  await expect(draft.getByText('Draft', { exact: true })).toBeVisible();

  const participant = await browser.newPage();
  try {
    await registerAndSignIn(participant, 'Student (Mentee)');
    await participant.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Events', exact: true }).click();
    await expect(participant.getByRole('heading', { name: 'Upcoming events' })).toBeVisible();
    await expect(participant.getByText(title, { exact: true })).toHaveCount(0);

    await draft.getByRole('button', { name: 'Publish' }).click();
    await expect(draft.getByText('Published', { exact: true })).toBeVisible();
    await participant.reload();
    const event = participant.getByRole('article').filter({ hasText: title });
    await event.getByRole('button', { name: 'Register' }).click();
    await expect(event.getByText('Registered', { exact: true })).toBeVisible();

    await participant.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Notifications' }).click();
    await expect(participant.getByText(`You are registered for ${title}.`)).toBeVisible();
    await participant.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Events' }).click();
    await event.getByRole('button', { name: 'Cancel registration' }).click();
    await expect(event.getByText('Registration cancelled', { exact: true })).toBeVisible();
    await participant.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Notifications' }).click();
    await expect(participant.getByText(`Your registration for ${title} was cancelled.`)).toBeVisible();
  } finally {
    await participant.close();
  }
});

test('an attendee displays a QR pass and event staff record it from a QR scanner', async ({ browser, page }) => {
  const title = `QR check-in ${crypto.randomUUID()}`;
  const localDateInput = (timestamp: number): string => {
    const time = new Date(timestamp);
    return new Date(timestamp - time.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
  };
  const now = Date.now();
  await registerAndSignIn(page, 'University Administrator');
  // A scanner sends the next code at once. Slowing the roster refresh that follows each record keeps the second
  // scan arriving while the first is still finishing, which used to drop it.
  await page.route(/\/attendance$/, async route => {
    if (route.request().method() === 'GET') await new Promise(resolve => setTimeout(resolve, 1_000));
    await route.continue();
  });
  await page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Manage events' }).click();
  await page.getByLabel('Event title').fill(title);
  await page.getByLabel('Description').fill('Present your attendee pass at the door.');
  await page.getByLabel('Starts at').fill(localDateInput(now + 10 * 60_000));
  await page.getByLabel('Ends at').fill(localDateInput(now + 70 * 60_000));
  await page.getByRole('button', { name: 'Create draft' }).click();
  const card = page.getByRole('article').filter({ hasText: title });
  await card.getByRole('button', { name: 'Publish' }).click();
  await card.getByRole('link', { name: 'Record attendance' }).click();
  await expect(page.getByRole('heading', { name: title })).toBeVisible();

  const attendee = await browser.newPage();
  try {
    await registerAndSignIn(attendee, 'Student (Mentee)');
    await attendee.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Events', exact: true }).click();
    const event = attendee.getByRole('article').filter({ hasText: title });
    await event.getByRole('button', { name: 'Register' }).click();
    const pass = attendee.waitForResponse(response => response.url().endsWith('/check-in-pass'));
    await event.getByRole('button', { name: 'Show check-in QR' }).click();
    await expect(event.getByRole('img', { name: 'Check-in QR code' })).toBeVisible();

    // A keyboard-based scanner types the decoded QR payload and then presses Enter.
    const { token } = await (await pass).json();
    await page.getByLabel('Scanned code').fill(token);
    await page.getByLabel('Scanned code').press('Enter');
    await expect(page.getByRole('status')).toHaveText(/Attendance recorded/);
    await page.getByLabel('Scanned code').fill(token);
    await page.getByLabel('Scanned code').press('Enter');
    await expect(page.getByRole('status')).toHaveText(/Already checked in/);
  } finally {
    await attendee.close();
  }
});
