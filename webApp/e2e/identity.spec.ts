import { expect, test } from '@playwright/test';

const roles = [
  ['Student (Mentee)', 'student', 'mentor'],
  ['Mentor', 'mentor', 'student'],
  ['IBM Program Administrator', 'ibm-program-administrator', 'university-administrator'],
  ['University Administrator', 'university-administrator', 'ibm-program-administrator'],
] as const;

for (const [role, dashboard, otherDashboard] of roles) {
  test(`${role} can self-register and open only the assigned dashboard`, async ({ page }) => {
    const username = `test-${crypto.randomUUID()}`;
    const recoveryEmail = `${username}@example.test`;
    const password = 'Synthetic!Pilot2026';

    await page.goto('/register');
    await page.getByLabel('Pilot role').selectOption({ label: role });
    await page.getByLabel('Username (optional)').fill(username);
    await page.getByLabel('Recovery email').fill(recoveryEmail);
    await page.getByLabel('Password', { exact: true }).fill(password);
    await page.getByLabel('Confirm password').fill(password);
    await page.getByRole('button', { name: 'Create account' }).click();
    await expect(page.getByText('Account created. Sign in to continue.')).toBeVisible();

    await page.getByLabel('Username or email').fill(recoveryEmail);
    await page.getByLabel('Password', { exact: true }).fill(password);
    await page.getByRole('button', { name: 'Sign in' }).click();

    await expect(page).toHaveURL(new RegExp(`/dashboard/${dashboard}$`));
    await expect(page.getByRole('heading', { name: `${role} dashboard` })).toBeVisible();
    await expect(page.getByText('Synthetic Pilot University')).toBeVisible();
    await page.goto(`/dashboard/${otherDashboard}`);
    await expect(page.getByRole('heading', { name: 'Access denied' })).toBeVisible();
  });
}
