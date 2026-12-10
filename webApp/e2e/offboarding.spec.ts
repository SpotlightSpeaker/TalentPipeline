import { expect, test, type APIRequestContext, type Browser, type Page } from '@playwright/test';

const password = 'Synthetic!Pilot2026';

async function account(browser: Browser, role: string): Promise<{ username: string; api: APIRequestContext; close: () => Promise<void> }> {
  const username = `offboard-${crypto.randomUUID()}`;
  const context = await browser.newContext();
  const api = context.request;
  expect((await api.post('/api/identity/register', {
    data: { username, recoveryEmail: `${username}@example.test`, password, confirmPassword: password, role },
  })).status()).toBe(201);
  expect((await api.post('/api/identity/login', { data: { login: username, password } })).ok()).toBeTruthy();
  return { username, api, close: () => context.close() };
}

async function signIn(page: Page, username: string): Promise<void> {
  await page.goto('/sign-in');
  await page.getByLabel('Username or email').fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

test('a mentor reports leave and the program administrator pauses the match and opens a reassignment case', async ({ browser }) => {
  // Terms no other journey uses make this run's mentor the top candidate in a reused browser-test database. A capacity
  // of one leaves the mentor full after the assignment, so mentors from earlier runs never compete.
  const skills = ['COBOL', 'MATLAB', 'Rust programming'];
  const interests = ['Open source', 'Financial technology'];
  const mentor = await account(browser, 'Mentor');
  const mentorId = (await (await mentor.api.get('/api/identity/session')).json()).userId as string;
  expect((await mentor.api.put('/api/mentor-profile', { data: {
    businessUnit: 'Research', primaryMajor: 'Computer Science', professionalBackground: 'Data platform lead',
    yearsOfExperience: 9, skills, mentoringGoals: 'Help students pursue entrepreneurship',
    mentoringDisciplines: 'Entrepreneurship', interests: interests.join(' and '), capacity: 1, isParticipating: true,
  } })).ok()).toBeTruthy();

  const mentee = await account(browser, 'Student');
  const upload = await mentee.api.post('/api/mentee-profile/resumes', {
    multipart: { file: { name: 'resume.txt', mimeType: 'text/plain', buffer: Buffer.from('Skills: Python\n') } },
  });
  expect(upload.status()).toBe(202);
  const uploadId = (await upload.json()).uploadId as string;
  await expect.poll(async () => (await (await mentee.api.get('/api/mentee-profile')).json()).latestUpload.status)
    .not.toBe('Processing');
  expect((await mentee.api.put(`/api/mentee-profile/resumes/${uploadId}/draft`, { data: { revision: 1, evidence: {
    skills, careerGoals: ['Entrepreneurship'], professionalBackground: ['Data analyst'],
    education: ['Computer science'], interests, yearsExperience: 2,
  } } })).ok()).toBeTruthy();
  expect((await mentee.api.post(`/api/mentee-profile/resumes/${uploadId}/approve`, { data: { revision: 2 } })).ok()).toBeTruthy();
  const requestId = (await (await mentee.api.post('/api/matching/request')).json()).requestId as string;

  const admin = await account(browser, 'IbmProgramAdministrator');
  const ranking = await (await admin.api.post(`/api/matching/requests/${requestId}/ranking`)).json();
  expect(ranking.ranking.candidates[0].mentorId).toBe(mentorId);
  expect((await admin.api.post(`/api/matching/requests/${requestId}/assignment`, {
    data: { rankingId: ranking.ranking.rankingId, mentorId },
  })).ok()).toBeTruthy();

  // The mentor reports leave from the profile page with a private reason.
  const mentorPage = await browser.newPage();
  await signIn(mentorPage, mentor.username);
  await mentorPage.getByRole('link', { name: 'Edit mentor profile' }).click();
  await expect(mentorPage.getByText('You are taking part in the program.')).toBeVisible();
  await mentorPage.getByLabel('Change to report').selectOption('Leave');
  await mentorPage.getByLabel('Reason (optional)').fill('Parental leave for three months.');
  await mentorPage.getByRole('button', { name: 'Report change' }).click();
  await expect(mentorPage.getByText('Participation change reported.')).toBeVisible();
  await expect(mentorPage.getByText(/On leave since/)).toBeVisible();
  await expect(mentorPage.getByText('InActive', { exact: true })).toBeVisible();

  // The administrator sees the change, the reason, and the affected mentee, then pauses and opens a case.
  const adminPage = await browser.newPage();
  await signIn(adminPage, admin.username);
  await adminPage.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Mentor offboarding' }).click();
  const card = adminPage.getByRole('article', { name: mentor.username });
  await expect(card).toContainText('On leave since');
  await expect(card).toContainText('Reason: Parental leave for three months.');
  await expect(card.getByRole('row', { name: new RegExp(mentee.username) })).toContainText('Active assignment');
  await card.getByRole('button', { name: `Pause assignment for ${mentee.username}` }).click();
  await expect(adminPage.getByText(`Paused the assignment for ${mentee.username}.`)).toBeVisible();
  await card.getByRole('button', { name: `Start reassignment for ${mentee.username}` }).click();
  await expect(adminPage.getByText(`Opened a reassignment case for ${mentee.username}.`)).toBeVisible();
  await expect(card.getByRole('row', { name: new RegExp(mentee.username) })).toContainText(/Paused .* · Reassignment case opened/);
  await expect(card.getByRole('button')).toHaveCount(0);

  // The mentee is told about the pause and the case, without the mentor's reason.
  const notices = await (await mentee.api.get('/api/notifications')).json() as { kind: string; message: string }[];
  expect(notices.map(notice => notice.kind)).toEqual(['ReassignmentCaseOpened', 'MentorAssignmentPaused']);
  expect(JSON.stringify(notices)).not.toContain('Parental leave');

  // Returning from leave derives the mentor's status and open slots from the current assignment.
  await mentorPage.getByLabel('Change to report').selectOption('Return');
  await mentorPage.getByRole('button', { name: 'Report change' }).click();
  await expect(mentorPage.getByText('You are taking part in the program.')).toBeVisible();
  await expect(mentorPage.getByText('Matched1', { exact: true })).toBeVisible();
  await expect(mentorPage.getByRole('definition').filter({ hasText: /^0$/ })).toHaveCount(1);

  await Promise.all([mentor.close(), mentee.close(), admin.close()]);
});
