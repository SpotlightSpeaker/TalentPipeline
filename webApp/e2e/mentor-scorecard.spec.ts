import { expect, test, type APIRequestContext, type Browser, type BrowserContext } from '@playwright/test';

const password = 'Synthetic!Pilot2026';

// Terms no other journey uses make this run's mentor a candidate for each mentee in a reused browser-test database.
const skills = ['Go programming', 'Scikit-learn', 'Financial modeling'];
const interests = ['Data visualization', 'Technical leadership'];

interface Account { username: string; context: BrowserContext; api: APIRequestContext }

async function account(browser: Browser, role: string): Promise<Account> {
  const username = `scorecard-${crypto.randomUUID()}`;
  const context = await browser.newContext();
  const api = context.request;
  expect((await api.post('/api/identity/register', {
    data: { username, recoveryEmail: `${username}@example.test`, password, confirmPassword: password, role },
  })).status()).toBe(201);
  expect((await api.post('/api/identity/login', { data: { login: username, password } })).ok()).toBeTruthy();
  return { username, context, api };
}

async function matchRequest(mentee: APIRequestContext): Promise<string> {
  const upload = await mentee.post('/api/mentee-profile/resumes', {
    multipart: { file: { name: 'resume.txt', mimeType: 'text/plain', buffer: Buffer.from('Skills: Python\n') } },
  });
  expect(upload.status()).toBe(202);
  const uploadId = (await upload.json()).uploadId as string;
  await expect.poll(async () => (await (await mentee.get('/api/mentee-profile')).json()).latestUpload.status,
    { timeout: 30_000 }).not.toBe('Processing');
  expect((await mentee.put(`/api/mentee-profile/resumes/${uploadId}/draft`, { data: { revision: 1, evidence: {
    skills, careerGoals: ['Research'], professionalBackground: ['Research assistant'],
    education: ['Mathematics'], interests, yearsExperience: 1,
  } } })).ok()).toBeTruthy();
  expect((await mentee.post(`/api/mentee-profile/resumes/${uploadId}/approve`, { data: { revision: 2 } })).ok()).toBeTruthy();
  const requested = await mentee.post('/api/matching/request');
  expect(requested.ok()).toBeTruthy();
  return (await requested.json()).requestId as string;
}

const minute = (time: number): number => Math.floor(time / 60_000) * 60_000;

// The mentor reports a meeting held this minute and the mentee answers its check-in.
async function answerCheckIn(mentor: APIRequestContext, mentee: APIRequestContext, meetingValue: number): Promise<void> {
  const [match] = await (await mentee.get('/api/mentorship/matches')).json() as { assignmentId: string }[];
  const heldAt = new Date(minute(Date.now())).toISOString();
  expect((await mentor.post(`/api/mentorship/matches/${match.assignmentId}/meetings`, { data: { heldAt } })).ok()).toBeTruthy();
  const surveys = await (await mentee.get('/api/feedback/meetings')).json() as { id: string; status: string }[];
  const survey = surveys.find(item => item.status === 'Open')!;
  expect((await mentee.post(`/api/feedback/meetings/${survey.id}/response`, {
    data: { meetingValue, goalsAchieved: 'Yes', nextActionsDefined: true },
  })).ok()).toBeTruthy();
}

// The scorecard counts only responses from before this week, so this run's check-ins never appear on it. The API
// suite covers the weekly figures with a controlled clock.
test("a mentor's scorecard holds back check-ins answered this week", async ({ browser }) => {
  // Waits up to a minute for a second meeting time in one match.
  test.setTimeout(150_000);
  const mentor = await account(browser, 'Mentor');
  const admin = await account(browser, 'IbmProgramAdministrator');
  const mentees = [await account(browser, 'Student'), await account(browser, 'Student')];
  const mentorProfile = {
    businessUnit: 'Research', primaryMajor: 'Mathematics', professionalBackground: 'Research assistant',
    yearsOfExperience: 10, skills, mentoringGoals: 'Research', mentoringDisciplines: 'Data visualization',
    interests: interests.join(' and '), capacity: 2, isParticipating: true,
  };
  let assigned = 0;
  try {
    // Capacity two: once both mentees are assigned the mentor leaves the pool for later runs.
    expect((await mentor.api.put('/api/mentor-profile', { data: mentorProfile })).ok()).toBeTruthy();
    const mentorId = (await (await mentor.api.get('/api/identity/session')).json()).userId as string;
    for (const mentee of mentees) {
      const requestId = await matchRequest(mentee.api);
      const ranking = (await (await admin.api.post(`/api/matching/requests/${requestId}/ranking`)).json()).ranking as
        { rankingId: string; candidates: { mentorId: string }[] };
      expect(ranking.candidates.map(candidate => candidate.mentorId)).toContain(mentorId);
      expect((await admin.api.post(`/api/matching/requests/${requestId}/assignment`, {
        data: { rankingId: ranking.rankingId, mentorId, reason: 'Synthetic scorecard journey.' },
      })).ok()).toBeTruthy();
      assigned++;
    }

    // Three check-ins would be enough for participation and satisfaction, but all were answered this week.
    await answerCheckIn(mentor.api, mentees[0].api, 5);
    const firstMeeting = minute(Date.now());
    await answerCheckIn(mentor.api, mentees[1].api, 4);
    // The first mentee's second meeting needs a later minute than their first.
    await expect.poll(() => minute(Date.now()) > firstMeeting, { timeout: 70_000 }).toBe(true);
    await answerCheckIn(mentor.api, mentees[0].api, 3);

    const page = await mentor.context.newPage();
    await page.goto('/dashboard/mentor');
    await page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'My scorecard' }).click();
    await expect(page.getByRole('heading', { name: 'My scorecard' })).toBeVisible();
    await expect(page.getByText(/Updated weekly: includes responses and events up to Monday/)).toBeVisible();
    const table = page.getByRole('table', { name: 'Scorecard metrics' });
    for (const metric of ['Mentorship participation', 'Student satisfaction', 'Referral response speed']) {
      await expect(table.getByRole('row', { name: new RegExp(metric) })).toContainText('Not enough data');
    }
    const scorecard = await (await mentor.api.get('/api/mentor-scorecard')).json();
    expect(scorecard.participation).toEqual({ available: false, observationBand: null });

    // Only mentors have a scorecard.
    expect((await mentees[0].api.get('/api/mentor-scorecard')).status()).toBe(403);
  } finally {
    if (assigned < mentees.length) await mentor.api.put('/api/mentor-profile', { data: { ...mentorProfile, isParticipating: false } });
    await Promise.all([mentor, admin, ...mentees].map(item => item.context.close()));
  }
});
