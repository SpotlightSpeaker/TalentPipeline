import { expect, test, type APIRequestContext, type Browser, type Page } from '@playwright/test';

const password = 'Synthetic!Pilot2026';

async function account(browser: Browser, role: string): Promise<{ username: string; api: APIRequestContext; close: () => Promise<void> }> {
  const username = `program-${crypto.randomUUID()}`;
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

test('a mentee answers the program survey after completion and the administrator reviews the flagged comment', async ({ browser }) => {
  // Terms no other journey uses make this run's mentor the top candidate in a reused browser-test database. A capacity
  // of one leaves the mentor full after the assignment, so mentors from earlier runs never compete.
  const skills = ['Swift', 'Kotlin', 'SAS'];
  const interests = ['Robotics', 'Product design'];
  const mentor = await account(browser, 'Mentor');
  const mentorId = (await (await mentor.api.get('/api/identity/session')).json()).userId as string;
  expect((await mentor.api.put('/api/mentor-profile', { data: {
    businessUnit: 'Research', primaryMajor: 'Computer Science', professionalBackground: 'Mobile platform lead',
    yearsOfExperience: 8, skills, mentoringGoals: 'Help students build mobile products',
    mentoringDisciplines: 'Product design', interests: interests.join(' and '), capacity: 1, isParticipating: true,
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
    skills, careerGoals: ['Product management'], professionalBackground: ['Software developer'],
    education: ['Computer science'], interests, yearsExperience: 1,
  } } })).ok()).toBeTruthy();
  expect((await mentee.api.post(`/api/mentee-profile/resumes/${uploadId}/approve`, { data: { revision: 2 } })).ok()).toBeTruthy();
  const requestId = (await (await mentee.api.post('/api/matching/request')).json()).requestId as string;

  const admin = await account(browser, 'IbmProgramAdministrator');
  const ranking = await (await admin.api.post(`/api/matching/requests/${requestId}/ranking`)).json();
  expect(ranking.ranking.candidates[0].mentorId).toBe(mentorId);
  expect((await admin.api.post(`/api/matching/requests/${requestId}/assignment`, {
    data: { rankingId: ranking.ranking.rankingId, mentorId },
  })).ok()).toBeTruthy();
  expect((await mentor.api.post('/api/mentor-participation', { data: { change: 'Completion' } })).ok()).toBeTruthy();

  // The completion invites the mentee in the app; the survey asks about the match with this mentor.
  const menteePage = await browser.newPage();
  await signIn(menteePage, mentee.username);
  await expect(menteePage).toHaveURL(/\/dashboard\//);
  await menteePage.goto('/notifications');
  const invitation = menteePage.getByText('Share your feedback on the mentorship program. The survey closes in 7 days.');
  await expect(async () => {
    await menteePage.reload();
    await expect(invitation).toBeVisible({ timeout: 1_000 });
  }).toPass({ timeout: 90_000 });
  await menteePage.getByRole('article').filter({ has: invitation }).getByRole('link', { name: 'Open survey' }).click();
  await expect(menteePage.getByRole('heading', { name: 'Mentorship program feedback' })).toBeVisible();
  await expect(menteePage.getByText('Mentors see only combined results.', { exact: false })).toBeVisible();
  await menteePage.getByRole('button', { name: 'Submit feedback' }).click();
  await expect(menteePage.getByRole('alert')).toContainText('Rate your match.');
  await menteePage.getByRole('group', { name: /Overall program rating/ }).getByLabel('2 – Fair').check();
  await menteePage.getByRole('group', { name: `How satisfied were you with your match with ${mentor.username}? (required)` })
    .getByLabel('1 – Poor').check();
  await menteePage.getByRole('group', { name: /career goals/ }).getByLabel('3 – Good').check();
  await menteePage.getByRole('group', { name: /recommend/ }).getByLabel('No').check();
  await menteePage.getByLabel('Comments (optional)').fill('My mentor harassed me in our last meeting.');
  await menteePage.getByRole('button', { name: 'Submit feedback' }).click();
  await expect(menteePage.getByRole('status')).toHaveText('Thank you. Your feedback was submitted and cannot be changed.');
  await menteePage.reload();
  await expect(menteePage.getByText('You already submitted this survey.')).toBeVisible();

  // The administrator is told a comment was flagged, opens it (recorded), and marks it reviewed.
  const adminPage = await browser.newPage();
  await signIn(adminPage, admin.username);
  await adminPage.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Program feedback review' }).click();
  await expect(adminPage.getByRole('heading', { name: 'Program feedback review' })).toBeVisible();
  const flag = adminPage.getByRole('article').filter({ hasText: 'Harassment' }).first();
  await expect(flag).toContainText('Open');
  await expect(flag).not.toContainText('harassed me');
  await flag.getByRole('button', { name: 'Open comment' }).click();
  // Reviewing re-sorts the list, so follow the opened comment by its text.
  const opened = adminPage.getByRole('article').filter({ hasText: 'My mentor harassed me in our last meeting.' });
  await expect(opened).toBeVisible();
  await expect(opened).toContainText(`Mentor: ${mentor.username} · Mentee: ${mentee.username}`);
  await expect(opened.getByRole('list', { name: 'Access log' })).toContainText(`Opened by ${admin.username}`);
  await opened.getByLabel('Review note (optional)').fill('Spoke with the mentee.');
  await opened.getByRole('button', { name: 'Mark reviewed' }).click();
  await expect(adminPage.getByRole('status')).toHaveText('Flagged comment marked reviewed.');
  await expect(opened.getByRole('list', { name: 'Access log' })).toContainText(`Marked reviewed by ${admin.username}`);
  await expect(opened).toContainText(`Reviewed by ${admin.username}`);

  await Promise.all([mentor.close(), mentee.close(), admin.close()]);
});
