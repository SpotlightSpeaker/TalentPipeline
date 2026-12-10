import { APIRequestContext, expect, Page, test } from '@playwright/test';

test('a mentee sees an explained Bob Match Factor for a saved posting', async ({ page }) => {
  await signInAsMentee(page);
  await approveProfile(page.request, {
    skills: ['Python', 'JavaScript'],
    education: ['AWS Certified Cloud Practitioner'],
    interests: ['Machine learning'],
  });
  const title = `Data Platform Intern ${crypto.randomUUID()}`;
  await savePrivatePosting(page.request, title, ['Python', 'SQL', 'TypeScript', 'Kubernetes', 'dbt'], ['AWS', 'ML']);
  const unscorable = `Mainframe Intern ${crypto.randomUUID()}`;
  await savePrivatePosting(page.request, unscorable, ['Mainframe modernization'], []);

  await page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Browse opportunities' }).click();
  const posting = page.getByRole('article').filter({ has: page.getByRole('heading', { name: title }) });
  await posting.getByRole('button', { name: 'Show Bob Match Factor' }).click();

  const factor = posting.getByRole('region', { name: 'Bob Match Factor' });
  await expect(factor.getByText('33%', { exact: true })).toBeVisible();
  // The explanation sits one click behind the percentage.
  await factor.getByText('See how Bob scored this').click();
  await expect(factor.getByRole('list', { name: 'Matched', exact: true }).getByRole('listitem')).toHaveText([
    /Python/, /Amazon Web Services.*AWS Certified Cloud Practitioner/,
  ]);
  await expect(factor.getByRole('list', { name: 'Partially matched', exact: true })).toContainText('TypeScript');
  await expect(factor.getByRole('list', { name: 'Partially matched', exact: true })).toContainText('JavaScript');
  await expect(factor.getByRole('list', { name: 'Missing', exact: true }).getByRole('listitem')).toHaveText([/Kubernetes/, /SQL/]);
  await expect(factor.getByRole('list', { name: 'Not verified', exact: true }).getByRole('listitem')).toHaveText([
    /dbt/, /Machine Learning/,
  ]);

  const other = page.getByRole('article').filter({ has: page.getByRole('heading', { name: unscorable }) });
  await other.getByRole('button', { name: 'Show Bob Match Factor' }).click();
  await expect(other.getByRole('region', { name: 'Bob Match Factor' }))
    .toContainText('no confirmed qualifications from the shared skill vocabulary');
});

async function signInAsMentee(page: Page): Promise<void> {
  const recoveryEmail = `match-factor-${crypto.randomUUID()}@example.test`;
  const password = 'Synthetic!Pilot2026';
  const registration = await page.request.post('/api/identity/register', {
    data: { recoveryEmail, password, confirmPassword: password, role: 'Student' },
  });
  expect(registration.status()).toBe(201);
  await page.goto('/sign-in');
  await page.getByLabel('Username or email').fill(recoveryEmail);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: /dashboard/ })).toBeVisible();
}

async function approveProfile(request: APIRequestContext, evidence: object): Promise<void> {
  const uploaded = await request.post('/api/mentee-profile/resumes', {
    multipart: { file: { name: 'resume.txt', mimeType: 'text/plain', buffer: Buffer.from('Skills: Python\n') } },
  });
  expect(uploaded.status()).toBe(202);
  const { uploadId } = await uploaded.json();
  await expect.poll(async () => (await (await request.get('/api/mentee-profile')).json()).latestUpload.status)
    .toBe('ReadyForReview');
  expect((await request.put(`/api/mentee-profile/resumes/${uploadId}/draft`, { data: { revision: 1, evidence } })).ok())
    .toBeTruthy();
  expect((await request.post(`/api/mentee-profile/resumes/${uploadId}/approve`, { data: { revision: 2 } })).ok())
    .toBeTruthy();
}

async function savePrivatePosting(request: APIRequestContext, title: string, required: string[], preferred: string[]) {
  const created = await request.post('/api/opportunities/private', {
    data: {
      title, type: 'internship', postingUrl: `https://jobs.example.com/${crypto.randomUUID()}`,
      description: 'Build data tooling for retail analytics.',
      requiredQualifications: required, preferredQualifications: preferred,
    },
  });
  expect(created.status()).toBe(201);
}
