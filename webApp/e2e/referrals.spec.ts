import { existsSync, readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { APIRequestContext, expect, Page, test } from '@playwright/test';
import { mailPickupDirectory } from './pilot-files';

const password = 'Synthetic!Pilot2026';
const pdfResume = Buffer.from('%PDF-1.4\nSynthetic referral resume\n%%EOF\n');

test('a mentee shares a private posting with their mentor, who asks for details, approves, and records the referral',
  async ({ browser, page, request }) => {
    const token = crypto.randomUUID().slice(0, 8);
    const mentorContext = await browser.newContext();
    const mentorName = await register(request, 'Mentor');
    expect((await mentorContext.request.post('/api/identity/login', { data: { login: mentorName, password } })).ok()).toBeTruthy();
    const mentorId = (await (await mentorContext.request.get('/api/identity/session')).json()).userId as string;

    const menteeName = await register(request, 'Student');
    await signIn(page, menteeName);
    await approveProfile(page.request, {
      skills: ['Cybersecurity', 'C#'], interests: ['Cybersecurity', 'Open source'], careerGoals: ['Cybersecurity'],
    });
    const matchRequest = await page.request.post('/api/matching/request');
    expect(matchRequest.ok()).toBeTruthy();

    // Matching journeys run in parallel on a reused database. The mentor joins the pool only once the mentee is ready
    // and is assigned straight away, so another journey has no time to take its single slot; its interests are ones no
    // other journey uses. If the assignment fails the mentor leaves the pool, so a failed run leaves no competitor.
    const mentorProfile = {
      businessUnit: 'Security', primaryMajor: 'Computer Science', professionalBackground: 'Security engineer',
      yearsOfExperience: 9, skills: ['Cybersecurity', 'C#'], mentoringGoals: 'Grow cybersecurity careers',
      mentoringDisciplines: 'Security', interests: 'Cybersecurity, Open source', capacity: 1, isParticipating: true,
    };
    expect((await mentorContext.request.put('/api/mentor-profile', { data: mentorProfile })).ok()).toBeTruthy();
    try {
      await assign(browser, (await matchRequest.json()).requestId, mentorId);
    } catch (error) {
      await mentorContext.request.put('/api/mentor-profile', { data: { ...mentorProfile, isParticipating: false } });
      throw error;
    }

    const title = `Security Analyst Intern ${token}`;
    const postingId = await savePrivatePosting(page.request, title);
    expect((await page.request.post(`/api/opportunities/${postingId}/shortlist`)).ok()).toBeTruthy();

    // The mentee sends the request from the Referrals page.
    await page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Referrals' }).click();
    await expect(page.getByText(`Your mentor, ${mentorName}, sees only`)).toBeVisible();
    await page.getByLabel('Opportunity').selectOption({ label: title });
    await page.getByLabel('Note to your mentor').fill('I would value a referral to the security team.');
    await page.getByLabel('Resume (PDF or DOCX)').setInputFiles({ name: 'resume.pdf', mimeType: 'application/pdf', buffer: pdfResume });
    await page.getByRole('button', { name: 'Send referral request' }).click();
    await expect(page.getByText('Referral request sent to your mentor.')).toBeVisible();
    const sent = page.getByRole('listitem', { name: title });
    await expect(sent.getByText('Waiting for your mentor')).toBeVisible();
    await expect.poll(() => mailTo(mentorName)).toContain('New referral request');

    // The mentor sees the private posting, the Match Factor, the note, and the resume, and asks a question.
    const mentor = await mentorContext.newPage();
    await mentor.goto('/referrals');
    const item = mentor.getByRole('listitem', { name: `${menteeName}: ${title}` });
    await expect(item.getByText('Bob Match Factor: 100%')).toBeVisible();
    await expect(item.getByText('I would value a referral to the security team.')).toBeVisible();
    const download = await mentorContext.request.get(await item.getByRole('link', { name: 'Download resume' }).getAttribute('href') ?? '');
    expect(Buffer.from(await download.body()).equals(pdfResume)).toBeTruthy();
    await item.getByLabel('Question for your mentee').fill('Which team do you want to join?');
    await item.getByRole('button', { name: 'Request more information' }).click();
    await expect(item.getByText('More information requested', { exact: true })).toBeVisible();

    await page.reload();
    await expect(sent.getByText('More information requested', { exact: true })).toBeVisible();
    await sent.getByLabel('Your reply').fill('The incident response team.');
    await sent.getByRole('button', { name: 'Send reply' }).click();
    await expect(page.getByText('Reply sent to your mentor.')).toBeVisible();

    await mentor.reload();
    await item.getByRole('button', { name: 'Approve' }).click();
    await expect(item.getByText('Approved', { exact: true })).toBeVisible();
    await item.getByRole('button', { name: 'Record referral submitted' }).click();
    const closed = mentor.getByRole('listitem', { name: menteeName, exact: true });
    await expect(closed.getByText('Referral submitted', { exact: true })).toBeVisible();
    await expect(closed.getByText('The posting, note, and resume are no longer shared with you.')).toBeVisible();

    // The mentee sees the distinct decisions and can delete the resume; the history remains.
    await page.reload();
    const history = sent.getByRole('list', { name: 'Referral history' }).getByRole('listitem');
    await expect(history).toHaveText([
      /Request sent/, /Mentor asked for more information.*Which team/, /Mentee replied.*incident response/,
      /Mentor approved/, /Mentor recorded the referral as submitted/,
    ]);
    await sent.getByRole('button', { name: 'Delete resume' }).click();
    await expect(sent.getByText('Resume deleted by you.')).toBeVisible();
    await expect(history).toHaveCount(6);

    await page.goto('/opportunities');
    const tracked = page.getByRole('region', { name: 'Application tracker' }).getByRole('listitem', { name: title });
    await expect(tracked.getByRole('list', { name: 'Status history' }).getByRole('listitem'))
      .toHaveText([/Saved/, /Referral requested/, /Mentor asked for more information/, /Referral approved by your mentor/,
        /Referral received/]);

    await mentorContext.close();
  });

async function register(request: APIRequestContext, role: string): Promise<string> {
  const username = `referral-${crypto.randomUUID()}`;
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
  await expect(page.getByRole('heading', { name: /dashboard/ })).toBeVisible();
}

async function assign(browser: import('@playwright/test').Browser, requestId: string, mentorId: string): Promise<void> {
  const context = await browser.newContext();
  const adminName = await register(context.request, 'IbmProgramAdministrator');
  expect((await context.request.post('/api/identity/login', { data: { login: adminName, password } })).ok()).toBeTruthy();
  const ranked = await context.request.post(`/api/matching/requests/${requestId}/ranking`);
  expect(ranked.ok()).toBeTruthy();
  const ranking = (await ranked.json()).ranking;
  expect(ranking.candidates.map((candidate: { mentorId: string }) => candidate.mentorId)).toContain(mentorId);
  const assigned = await context.request.post(`/api/matching/requests/${requestId}/assignment`, {
    data: { rankingId: ranking.rankingId, mentorId, reason: 'Referral journey pairing.' },
  });
  expect(assigned.ok()).toBeTruthy();
  await context.close();
}

async function approveProfile(request: APIRequestContext, evidence: object): Promise<void> {
  const uploaded = await request.post('/api/mentee-profile/resumes', {
    multipart: { file: { name: 'resume.txt', mimeType: 'text/plain', buffer: Buffer.from('Skills: C#\n') } },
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

async function savePrivatePosting(request: APIRequestContext, title: string): Promise<string> {
  const created = await request.post('/api/opportunities/private', {
    data: {
      title, type: 'internship', postingUrl: `https://jobs.example.com/${crypto.randomUUID()}`,
      description: 'Monitor and respond to security incidents.',
      requiredQualifications: ['Cybersecurity'], preferredQualifications: ['C#'],
    },
  });
  expect(created.status()).toBe(201);
  return (await created.json()).id;
}

function mailTo(username: string): string {
  if (!existsSync(mailPickupDirectory)) return '';
  return readdirSync(mailPickupDirectory).filter(name => name.endsWith('.eml'))
    .map(name => readFileSync(path.join(mailPickupDirectory, name), 'utf8'))
    .filter(message => message.includes(`${username}@example.test`)).join('\n');
}
