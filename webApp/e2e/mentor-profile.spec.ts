import { expect, test } from '@playwright/test';

test('a mentor can keep the same profile while changing participation and capacity', async ({ page }) => {
  const recoveryEmail = `profile-${crypto.randomUUID()}@example.test`;
  const password = 'Synthetic!Pilot2026';
  const registration = await page.request.post('/api/identity/register', {
    data: { recoveryEmail, password, confirmPassword: password, role: 'Mentor' },
  });
  expect(registration.status()).toBe(201);

  await page.goto('/sign-in');
  await page.getByLabel('Username or email').fill(recoveryEmail);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.getByRole('link', { name: 'Edit mentor profile' }).click();
  await expect(page.getByRole('heading', { name: 'Mentor profile' })).toBeVisible();

  await page.getByLabel('Business unit').fill('Research');
  await page.getByLabel('Primary major').fill('Computer Science');
  await page.getByLabel('Disciplines to mentor').fill('Data Science');
  await page.getByLabel('Professional background').fill('Built data pipelines for research teams.');
  await page.getByLabel('Years of professional experience').fill('8');
  await page.getByLabel('Skills').fill('ML, machine learning, Cognitive Ergonomics');
  await page.getByLabel('Mentoring goals').fill('Help students enter data engineering.');
  await page.getByLabel('Mentoring preferences').fill('Graduate students');
  await page.getByLabel('Participating', { exact: true }).selectOption('yes');
  await page.getByLabel('Mentee capacity').selectOption('2');
  await page.getByRole('button', { name: 'Save profile' }).click();

  await expect(page.getByText('Profile saved.')).toBeVisible();
  await expect(page.getByText('Cognitive Ergonomics needs review.')).toBeVisible();
  await page.reload();
  await expect(page.getByLabel('Skills')).toHaveValue('Machine Learning, Cognitive Ergonomics');
  await expect(page.getByLabel('Professional background')).toHaveValue('Built data pipelines for research teams.');
  await page.getByLabel('Participating', { exact: true }).selectOption('no');
  await page.getByLabel('Mentee capacity').selectOption('1');
  await page.getByRole('button', { name: 'Save profile' }).click();
  await expect(page.getByText('InActive', { exact: true })).toBeVisible();
  await page.reload();
  await expect(page.getByLabel('Participating', { exact: true })).toHaveValue('no');
  await expect(page.getByLabel('Mentee capacity')).toHaveValue('1');
});
