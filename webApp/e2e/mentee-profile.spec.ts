import { expect, test } from '@playwright/test';

test('a student uploads, reviews, edits, and approves a resume', async ({ page, request }) => {
  const username = `resume-${crypto.randomUUID()}`;
  const password = 'Synthetic!Pilot2026';
  const registration = await request.post('/api/identity/register', {
    data: { username, recoveryEmail: `${username}@example.test`, password, confirmPassword: password, role: 'Student' },
  });
  expect(registration.status()).toBe(201);

  await page.goto('/sign-in');
  await page.getByLabel('Username or email').fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Mentee profile' }).click();
  await expect(page.getByText('Your profile is incomplete.')).toBeVisible();

  await page.getByLabel('Resume file').setInputFiles({
    name: 'synthetic.txt',
    mimeType: 'text/plain',
    buffer: Buffer.from('Jane Synthetic\njane@example.test\nSkills: Python, SQL\n'),
  });
  await page.getByRole('button', { name: 'Upload resume' }).click();
  await expect(page.getByRole('heading', { name: 'Review your draft' })).toBeVisible();
  await expect(page.getByLabel('Skills', { exact: true })).toHaveValue('Python, SQL');
  await expect(page.getByText('jane@example.test')).toHaveCount(0);

  await page.getByLabel('Skills', { exact: true }).fill('Python, Data analysis');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByText('Draft saved.')).toBeVisible();
  await page.reload();
  await expect(page.getByLabel('Skills', { exact: true })).toHaveValue('Python, Data analysis');
  await page.getByRole('button', { name: 'Approve profile' }).click();

  await expect(page.getByRole('heading', { name: 'Approved profile' })).toBeVisible();
  await expect(page.getByText('Python, Data analysis', { exact: true })).toBeVisible();
});
