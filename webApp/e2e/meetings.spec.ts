import { existsSync, readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { expect, test, type APIRequestContext, type Browser, type Page } from '@playwright/test';
import { mailPickupDirectory } from './pilot-files';

const password = 'Synthetic!Pilot2026';

// Returns the check-in link from the mentee's meeting survey invitation in the mail pickup directory.
function readCheckInLink(recipient: string): string | undefined {
  if (!existsSync(mailPickupDirectory)) return undefined;
  const message = readdirSync(mailPickupDirectory).filter(name => name.endsWith('.eml'))
    .map(name => readFileSync(path.join(mailPickupDirectory, name), 'utf8').replace(/=\r?\n/g, ''))
    .find(text => text.includes(`To: ${recipient}`) && text.includes('mentorship meeting'));
  return message ? /https?:\/\/\S+\/feedback\/meetings\/[0-9a-f-]{36}/.exec(message)?.[0] : undefined;
}

async function signedInPage(browser: Browser, role: string): Promise<{ page: Page; username: string }> {
  const page = await browser.newPage();
  const username = `meeting-${crypto.randomUUID()}`;
  const registration = await page.request.post('/api/identity/register', {
    data: { username, recoveryEmail: `${username}@example.test`, password, confirmPassword: password, role },
  });
  expect(registration.status()).toBe(201);
  await page.goto('/sign-in');
  await page.getByLabel('Username or email').fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: /dashboard/ })).toBeVisible();
  return { page, username };
}

async function approvedMatchRequest(api: APIRequestContext): Promise<string> {
  const upload = await api.post('/api/mentee-profile/resumes', {
    multipart: { file: { name: 'synthetic.txt', mimeType: 'text/plain', buffer: Buffer.from('Skills: Python, SQL\n') } },
  });
  expect(upload.status()).toBe(202);
  const { uploadId } = await upload.json() as { uploadId: string };
  await expect.poll(async () => (await (await api.get('/api/mentee-profile')).json()).latestUpload.status,
    { timeout: 30_000 }).not.toBe('Processing');
  expect((await api.put(`/api/mentee-profile/resumes/${uploadId}/draft`, { data: { revision: 1, evidence: {
    skills: ['COBOL', 'Rust programming', 'MATLAB'], careerGoals: ['Entrepreneurship'], professionalBackground: ['Manufacturing'],
    education: ['Mechanical engineering'], interests: ['Robotics', 'Financial technology'], yearsExperience: 2,
  } } })).ok()).toBeTruthy();
  expect((await api.post(`/api/mentee-profile/resumes/${uploadId}/approve`, { data: { revision: 2 } })).ok()).toBeTruthy();
  const requested = await api.post('/api/matching/request');
  expect(requested.ok()).toBeTruthy();
  return (await requested.json() as { requestId: string }).requestId;
}

const localDateInput = (timestamp: number): string => {
  const time = new Date(timestamp);
  return new Date(timestamp - time.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
};

test('a mentor reports a meeting, the mentee confirms it and answers one check-in', async ({ browser }) => {
  const mentor = await signedInPage(browser, 'Mentor');
  const mentee = await signedInPage(browser, 'Student');
  const admin = await signedInPage(browser, 'IbmProgramAdministrator');
  const mentorProfile = {
    businessUnit: 'Research', primaryMajor: 'Mechanical engineering', professionalBackground: 'Manufacturing',
    yearsOfExperience: 9, skills: ['COBOL', 'Rust programming', 'MATLAB'], mentoringGoals: 'Entrepreneurship',
    mentoringDisciplines: 'Robotics', interests: 'Robotics Financial technology', capacity: 1, isParticipating: true,
  };
  let assigned = false;
  try {
    // A profile no other browser test uses, with capacity 1 so the assigned mentor leaves the pool for later runs.
    expect((await mentor.page.request.put('/api/mentor-profile', { data: mentorProfile })).ok()).toBeTruthy();
    const mentorId = (await (await mentor.page.request.get('/api/identity/session')).json()).userId as string;
    const requestId = await approvedMatchRequest(mentee.page.request);
    const ranked = await admin.page.request.post(`/api/matching/requests/${requestId}/ranking`);
    expect(ranked.ok()).toBeTruthy();
    const ranking = (await ranked.json()).ranking as { rankingId: string; candidates: { mentorId: string }[] };
    expect(ranking.candidates.map(candidate => candidate.mentorId)).toContain(mentorId);
    expect((await admin.page.request.post(`/api/matching/requests/${requestId}/assignment`, {
      data: { rankingId: ranking.rankingId, mentorId, reason: 'Synthetic meeting journey.' },
    })).ok()).toBeTruthy();
    assigned = true;

    // The mentor reports the meeting; mentors never get a meeting check-in.
    await mentor.page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Mentorship meetings' }).click();
    await expect(mentor.page.getByRole('heading', { name: `Mentee: ${mentee.username}` })).toBeVisible();
    await mentor.page.getByLabel('Meeting date and time').fill(localDateInput(Date.now()));
    await mentor.page.getByRole('button', { name: 'Report meeting' }).click();
    await expect(mentor.page.getByRole('status')).toHaveText('Meeting reported.');
    await expect(mentor.page.getByText('Reported by you, awaiting confirmation')).toBeVisible();

    // The mentee follows the notification and confirms the same meeting.
    await mentee.page.goto('/notifications');
    const reported = mentee.page.getByRole('article').filter({ hasText: 'Your mentor reported a mentorship meeting' });
    await reported.getByRole('link', { name: 'Review meeting' }).click();
    await expect(mentee.page.getByRole('heading', { name: `Mentor: ${mentor.username}` })).toBeVisible();
    await expect(mentee.page.getByText('Reported by your mentor, awaiting your confirmation')).toBeVisible();
    await mentee.page.getByRole('button', { name: /^Confirm meeting on/ }).click();
    await expect(mentee.page.getByRole('status')).toHaveText('Meeting confirmed.');
    await expect(mentee.page.getByText('Confirmed by both participants')).toHaveCount(1);
    await mentor.page.reload();
    await expect(mentor.page.getByText('Confirmed by both participants')).toHaveCount(1);

    // One check-in reaches the mentee in the app and by email.
    const recipient = `${mentee.username}@example.test`;
    await expect.poll(() => readCheckInLink(recipient), { timeout: 90_000 }).toBeTruthy();
    const checkInLink = readCheckInLink(recipient)!;
    await mentee.page.goto('/notifications');
    const invitations = mentee.page.getByRole('article').filter({ hasText: 'Share feedback on your mentorship meeting' });
    await expect(invitations).toHaveCount(1);
    await invitations.getByRole('link', { name: 'Open check-in' }).click();
    await expect(mentee.page).toHaveURL(checkInLink);
    await expect(mentee.page.getByRole('heading', { name: new RegExp(`Meeting with ${mentor.username}`) })).toBeVisible();
    await expect(mentee.page.getByText('Your mentor sees only combined results', { exact: false })).toBeVisible();

    await mentee.page.getByRole('button', { name: 'Submit check-in' }).click();
    await expect(mentee.page.getByRole('alert')).toContainText('Rate whether the meeting was valuable.');
    await mentee.page.getByRole('group', { name: /Was the meeting valuable/ }).getByLabel('4 – Very good').check();
    await mentee.page.getByRole('group', { name: /goals for the meeting achieved/ }).getByLabel('Partly').check();
    await mentee.page.getByRole('group', { name: /next actions defined/ }).getByLabel('Yes').check();
    await mentee.page.getByLabel('Notes (optional)').fill('We agreed on a portfolio project.');
    await mentee.page.getByRole('button', { name: 'Submit check-in' }).click();
    await expect(mentee.page.getByRole('status')).toHaveText('Thank you. Your check-in was submitted and cannot be changed.');
    await mentee.page.reload();
    await expect(mentee.page.getByText('You already submitted this check-in.')).toBeVisible();
    await mentee.page.getByRole('link', { name: 'All check-ins' }).click();
    await expect(mentee.page.getByRole('article')).toHaveCount(1);
    await expect(mentee.page.getByRole('article').getByText('Submitted', { exact: true })).toBeVisible();

    await mentor.page.goto((await (await mentor.page.request.get('/api/identity/session')).json()).dashboardRoute);
    await expect(mentor.page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Mentorship meetings' })).toBeVisible();
    await expect(mentor.page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Meeting check-ins' })).toHaveCount(0);
    expect((await mentor.page.request.get('/api/feedback/meetings')).status()).toBe(403);
  } finally {
    // An unassigned mentor from a failed run would otherwise tie with the next run's mentor.
    if (!assigned) await mentor.page.request.put('/api/mentor-profile', { data: { ...mentorProfile, isParticipating: false } });
    await Promise.all([mentor.page.close(), mentee.page.close(), admin.page.close()]);
  }
});
