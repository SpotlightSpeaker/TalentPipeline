import { expect, test, type APIRequestContext, type Page } from '@playwright/test';

const password = 'Synthetic!Pilot2026';

async function register(request: APIRequestContext, role: string): Promise<string> {
  const username = `match-${crypto.randomUUID()}`;
  const registration = await request.post('/api/identity/register', {
    data: { username, recoveryEmail: `${username}@example.test`, password, confirmPassword: password, role },
  });
  expect(registration.status()).toBe(201);
  return username;
}

async function signIn(page: Page, username: string): Promise<void> {
  await page.goto('/sign-in');
  await page.getByLabel('Username or email').fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

test('a mentee requests a match and the program administrator reviews and reranks candidates', async ({ browser, request }) => {
  // A participating mentor whose profile shares evidence with the mentee.
  const mentorName = await register(request, 'Mentor');
  const mentorContext = await browser.newContext();
  const mentorApi = mentorContext.request;
  expect((await mentorApi.post('/api/identity/login', { data: { login: mentorName, password } })).ok()).toBeTruthy();
  const mentorProfile = {
    businessUnit: 'Research', primaryMajor: 'Computer Science', professionalBackground: 'Data platform lead',
    yearsOfExperience: 9, skills: ['Python', 'SQL'], mentoringGoals: 'Help students grow data engineering careers',
    mentoringDisciplines: 'Cloud', interests: 'Sustainability', capacity: 2, isParticipating: true,
  };
  expect((await mentorApi.put('/api/mentor-profile', { data: mentorProfile })).ok()).toBeTruthy();

  // The mentee approves a profile and requests a match.
  const menteeName = await register(request, 'Student');
  const mentee = await browser.newPage();
  await signIn(mentee, menteeName);
  await mentee.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Mentee profile' }).click();
  await mentee.getByLabel('Resume file').setInputFiles({
    name: 'synthetic.txt', mimeType: 'text/plain', buffer: Buffer.from('Skills: Python, SQL\n'),
  });
  await mentee.getByRole('button', { name: 'Upload resume' }).click();
  await mentee.getByRole('button', { name: 'Approve profile' }).click();
  await expect(mentee.getByRole('heading', { name: 'Mentor matching' })).toBeVisible();
  await mentee.getByRole('button', { name: 'Request a mentor match' }).click();
  await expect(mentee.getByText('Mentor match requested.')).toBeVisible();
  await expect(mentee.getByText(/Match requested on/)).toBeVisible();

  // The administrator ranks the request and sees factor scores, explanations, and the formula version.
  const adminName = await register(request, 'IbmProgramAdministrator');
  const admin = await browser.newPage();
  await signIn(admin, adminName);
  await admin.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Mentor recommendations' }).click();
  await admin.getByRole('button', { name: `Review ${menteeName}` }).click();
  await expect(admin.getByText('Bob has not ranked mentors for this request yet.')).toBeVisible();
  await admin.getByRole('button', { name: 'Rank mentors' }).click();
  await expect(admin.getByText('Bob ranked the current eligible mentors.')).toBeVisible();
  // Scoring versions published by earlier runs persist in the browser-test database.
  await expect(admin.getByText(/Formula pilot-v\d+/)).toBeVisible();
  // The browser-test database may hold mentors from earlier runs, so check the top candidate rather than a name.
  const candidate = admin.locator('.candidate').first();
  await expect(candidate.getByRole('heading', { name: /#1 .+ \/ 100/ })).toBeVisible();
  await expect(candidate.getByRole('row', { name: /Skills alignment/ })).toContainText(/Mentor evidence covers \d of 2 mentee terms/);
  await expect(candidate.getByRole('row', { name: /Interests/ })).toContainText('Missing interests in the approved mentee profile.');

  // A mentor capacity change marks the list stale until the administrator reranks.
  expect((await mentorApi.put('/api/mentor-profile', { data: { ...mentorProfile, capacity: 1 } })).ok()).toBeTruthy();
  await admin.reload();
  await admin.getByRole('button', { name: `Review ${menteeName}` }).click();
  await expect(admin.getByText(/This list is stale/)).toBeVisible();
  await admin.getByRole('button', { name: 'Rerank mentors' }).click();
  await expect(admin.getByText('Bob ranked the current eligible mentors.')).toBeVisible();
  await expect(admin.getByText(/This list is stale/)).toHaveCount(0);

  await mentorContext.close();
});

test('the program administrator leaves a mentee unmatched, then assigns a recommended mentor', async ({ browser, request }) => {
  const mentorName = await register(request, 'Mentor');
  const mentorContext = await browser.newContext();
  expect((await mentorContext.request.post('/api/identity/login', { data: { login: mentorName, password } })).ok()).toBeTruthy();
  expect((await mentorContext.request.put('/api/mentor-profile', { data: {
    businessUnit: 'Research', primaryMajor: 'Computer Science', professionalBackground: 'Data platform lead',
    yearsOfExperience: 9, skills: ['Python', 'SQL'], mentoringGoals: 'Help students grow data engineering careers',
    mentoringDisciplines: 'Cloud', interests: 'Sustainability', capacity: 2, isParticipating: true,
  } })).ok()).toBeTruthy();

  const menteeName = await register(request, 'Student');
  const mentee = await browser.newPage();
  await signIn(mentee, menteeName);
  await mentee.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Mentee profile' }).click();
  await mentee.getByLabel('Resume file').setInputFiles({
    name: 'synthetic.txt', mimeType: 'text/plain', buffer: Buffer.from('Skills: Python, SQL\n'),
  });
  await mentee.getByRole('button', { name: 'Upload resume' }).click();
  await mentee.getByRole('button', { name: 'Approve profile' }).click();
  await mentee.getByRole('button', { name: 'Request a mentor match' }).click();
  await expect(mentee.getByText('Mentor match requested.')).toBeVisible();

  const adminName = await register(request, 'IbmProgramAdministrator');
  const admin = await browser.newPage();
  await signIn(admin, adminName);
  await admin.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Mentor recommendations' }).click();
  await admin.getByRole('button', { name: `Review ${menteeName}` }).click();
  await admin.getByRole('button', { name: 'Rank mentors' }).click();
  await expect(admin.getByText('Bob ranked the current eligible mentors.')).toBeVisible();

  // Leaving the mentee unmatched records the decision and keeps the request open for a later ranking.
  await admin.getByLabel('Decision reason').fill('Waiting for a mentor with more cloud experience.');
  await admin.getByRole('button', { name: 'Leave unmatched' }).click();
  await expect(admin.getByText('The mentee remains unmatched.')).toBeVisible();
  await expect(admin.getByText(/Left unmatched on .*Waiting for a mentor with more cloud experience\./)).toBeVisible();

  // A later ranking can be assigned. The browser-test database may hold mentors from earlier runs, so assign the top one.
  await admin.getByRole('button', { name: 'Rerank mentors' }).click();
  await expect(admin.getByText('Bob ranked the current eligible mentors.')).toBeVisible();
  await admin.getByLabel('Decision reason').fill('Strongest available match.');
  await admin.locator('.candidate').first().getByRole('button', { name: /^Assign / }).click();
  await expect(admin.getByText('Mentor assigned.')).toBeVisible();
  await expect(admin.getByText(/Assigned to .+ on /)).toBeVisible();
  await expect(admin.getByRole('button', { name: /^Assign / })).toHaveCount(0);
  await expect(admin.getByRole('button', { name: 'Leave unmatched' })).toHaveCount(0);

  await mentee.reload();
  await expect(mentee.getByText('An IBM Program Administrator assigned your mentor.')).toBeVisible();

  await mentorContext.close();
});

// Kept in this file so publishing a scoring version never runs alongside the ranking test above and marks its list stale.
test('the program administrator previews draft weights against synthetic profiles and publishes a version', async ({ page, request }) => {
  const adminName = await register(request, 'IbmProgramAdministrator');
  await signIn(page, adminName);
  await page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Scoring versions' }).click();
  await expect(page.getByRole('heading', { name: 'Mentor scoring versions' })).toBeVisible();
  const current = (await page.getByTestId('current-version').textContent())!.match(/pilot-v(\d+)/)![1];

  const draft = { 'Skills alignment': '40', 'Career and mentoring goals': '10', 'Professional background': '10', Experience: '10', Interests: '25' };
  for (const [label, value] of Object.entries(draft)) await page.getByLabel(label).fill(value);
  await expect(page.getByText('Draft total: 95%')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Preview draft' })).toBeDisabled();
  await page.getByLabel('Interests').fill('30');
  await expect(page.getByText('Draft total: 100%')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Publish draft' })).toBeDisabled();

  await page.getByRole('button', { name: 'Preview draft' }).click();
  const rows = page.getByRole('table', { name: 'Draft order of synthetic mentors' }).getByRole('row');
  await expect(rows.nth(1)).toContainText('Synthetic mentor C (shared interests)');
  await expect(rows.nth(1)).toContainText('50');
  await expect(rows.nth(2)).toContainText('Synthetic mentor A (skills specialist)');
  await expect(rows.nth(3)).toContainText('Synthetic mentor B (background specialist)');

  // Changing a weight after previewing requires a fresh preview before publishing.
  await page.getByLabel('Interests').fill('29');
  await page.getByLabel('Experience').fill('11');
  await expect(page.getByRole('button', { name: 'Publish draft' })).toBeDisabled();
  await page.getByLabel('Interests').fill('30');
  await page.getByLabel('Experience').fill('10');
  await page.getByRole('button', { name: 'Preview draft' }).click();
  await page.getByRole('button', { name: 'Publish draft' }).click();

  const published = `pilot-v${Number(current) + 1}`;
  await expect(page.getByText(`Published ${published}.`)).toBeVisible();
  await expect(page.getByTestId('current-version')).toContainText(published);
  await expect(page.getByRole('table', { name: 'Published scoring versions' }).getByRole('row', { name: new RegExp(`${published}\\b`) }))
    .toContainText('40%');
});
