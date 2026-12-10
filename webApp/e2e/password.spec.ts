import { expect, test } from '@playwright/test';
import { readResetLink, readTemporaryAdminPassword } from './pilot-files';

test('the pilot owner changes the handed-off pilot-admin password before reaching the administrator dashboard', async ({ page }) => {
  const temporaryPassword = readTemporaryAdminPassword();
  const newPassword = `Owner!${crypto.randomUUID()}`;

  await page.goto('/sign-in');
  await page.getByLabel('Username or email').fill('pilot-admin');
  await page.getByLabel('Password', { exact: true }).fill(temporaryPassword);
  await page.getByRole('button', { name: 'Sign in' }).click();

  await expect(page).toHaveURL(/\/change-password$/);
  await expect(page.getByRole('heading', { name: 'Choose a new password' })).toBeVisible();
  await page.goto('/dashboard/ibm-program-administrator');
  await expect(page).toHaveURL(/\/change-password$/);

  await page.getByLabel('Current password').fill(temporaryPassword);
  await page.getByLabel('New password', { exact: true }).fill(newPassword);
  await page.getByLabel('Confirm new password').fill(newPassword);
  await page.getByRole('button', { name: 'Change password' }).click();

  await expect(page).toHaveURL(/\/dashboard\/ibm-program-administrator$/);
  await expect(page.getByRole('heading', { name: 'IBM Program Administrator dashboard' })).toBeVisible();
  await expect(page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Mentor recommendations' })).toBeVisible();
});

test('a user recovers access with the emailed link, which works only once', async ({ page }) => {
  const username = `recover-${crypto.randomUUID()}`;
  const recoveryEmail = `${username}@example.test`;
  const password = 'Synthetic!Pilot2026';
  const newPassword = 'Recovered!Pilot2026';
  const registration = await page.request.post('/api/identity/register', {
    data: { username, recoveryEmail, password, confirmPassword: password, role: 'Mentor' },
  });
  expect(registration.status()).toBe(201);

  await page.goto('/sign-in');
  await page.getByRole('link', { name: 'Forgot your password?' }).click();
  await page.getByLabel('Username or recovery email').fill(username);
  await page.getByRole('button', { name: 'Send reset link' }).click();
  await expect(page.getByText('If an account matches, we sent a reset link to its recovery email.')).toBeVisible();

  let link: string | undefined;
  await expect.poll(() => (link = readResetLink(recoveryEmail))).toBeTruthy();
  const resetPath = new URL(link!);
  await page.goto(resetPath.pathname + resetPath.search);
  await page.getByLabel('New password', { exact: true }).fill(newPassword);
  await page.getByLabel('Confirm new password').fill(newPassword);
  await page.getByRole('button', { name: 'Reset password' }).click();

  await expect(page.getByText('Password reset. Sign in with your new password.')).toBeVisible();
  await page.getByLabel('Username or email').fill(username);
  await page.getByLabel('Password', { exact: true }).fill(newPassword);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: 'Mentor dashboard' })).toBeVisible();

  await page.goto(resetPath.pathname + resetPath.search);
  await page.getByLabel('New password', { exact: true }).fill('Another!Pilot2026');
  await page.getByLabel('Confirm new password').fill('Another!Pilot2026');
  await page.getByRole('button', { name: 'Reset password' }).click();
  await expect(page.getByRole('alert')).toContainText('This reset link is invalid, expired, or already used.');
});
