import { expect, test, type APIRequestContext, type Browser, type Page } from '@playwright/test';

const password = 'Synthetic!Pilot2026';
// Terms no other journey uses keep this run's mentors at the top of the replacement ranking.
const skills = ['Kotlin', 'Swift', 'Apache Kafka'];
const interests = ['Accessibility', 'Product design'];

interface Account { username: string; userId: string; api: APIRequestContext; close: () => Promise<void> }

async function account(browser: Browser, role: string): Promise<Account> {
  const username = `transfer-${crypto.randomUUID()}`;
  const context = await browser.newContext();
  const api = context.request;
  const registered = await api.post('/api/identity/register', {
    data: { username, recoveryEmail: `${username}@example.test`, password, confirmPassword: password, role },
  });
  expect(registered.status()).toBe(201);
  expect((await api.post('/api/identity/login', { data: { login: username, password } })).ok()).toBeTruthy();
  return { username, userId: (await registered.json()).userId as string, api, close: () => context.close() };
}

async function mentor(browser: Browser, withInterests: boolean): Promise<Account> {
  const created = await account(browser, 'Mentor');
  expect((await created.api.put('/api/mentor-profile', { data: {
    businessUnit: 'Research', primaryMajor: 'Computer Science', professionalBackground: 'Data platform lead',
    yearsOfExperience: 9, skills, mentoringGoals: 'Help students pursue UX design',
    mentoringDisciplines: 'UX design', interests: withInterests ? interests.join(' and ') : null,
    capacity: 1, isParticipating: true,
  } })).ok()).toBeTruthy();
  return created;
}

async function signIn(page: Page, username: string): Promise<void> {
  await page.goto('/sign-in');
  await page.getByLabel('Username or email').fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

test('the administrator transfers a mentee to a replacement mentor with an approved handover', async ({ browser }) => {
  const departing = await mentor(browser, true);
  const mentee = await account(browser, 'Student');
  const upload = await mentee.api.post('/api/mentee-profile/resumes', {
    multipart: { file: { name: 'resume.txt', mimeType: 'text/plain', buffer: Buffer.from('Skills: Python\n') } },
  });
  expect(upload.status()).toBe(202);
  const uploadId = (await upload.json()).uploadId as string;
  await expect.poll(async () => (await (await mentee.api.get('/api/mentee-profile')).json()).latestUpload.status)
    .not.toBe('Processing');
  expect((await mentee.api.put(`/api/mentee-profile/resumes/${uploadId}/draft`, { data: { revision: 1, evidence: {
    skills, careerGoals: ['UX design'], professionalBackground: ['Data analyst'],
    education: ['Computer science'], interests, yearsExperience: 2,
  } } })).ok()).toBeTruthy();
  expect((await mentee.api.post(`/api/mentee-profile/resumes/${uploadId}/approve`, { data: { revision: 2 } })).ok()).toBeTruthy();
  const requestId = (await (await mentee.api.post('/api/matching/request')).json()).requestId as string;
  const admin = await account(browser, 'IbmProgramAdministrator');
  const ranking = await (await admin.api.post(`/api/matching/requests/${requestId}/ranking`)).json();
  expect(ranking.ranking.candidates[0].mentorId).toBe(departing.userId);
  expect((await admin.api.post(`/api/matching/requests/${requestId}/assignment`, {
    data: { rankingId: ranking.ranking.rankingId, mentorId: departing.userId },
  })).ok()).toBeTruthy();
  expect((await departing.api.post('/api/mentor-participation', {
    data: { change: 'Withdrawal', reason: 'Relocating for a new role.' },
  })).ok()).toBeTruthy();
  const best = await mentor(browser, true);
  const other = await mentor(browser, false);
  try {
    // The administrator opens the case from the offboarding page and ranks replacements in its context.
    const adminPage = await browser.newPage();
    await signIn(adminPage, admin.username);
    await adminPage.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Mentor offboarding' }).click();
    await adminPage.getByRole('article', { name: departing.username })
      .getByRole('button', { name: `Start reassignment for ${mentee.username}` }).click();
    await adminPage.getByRole('link', { name: `Manage reassignment for ${mentee.username}` }).click();
    await expect(adminPage.getByRole('heading', { name: `Reassignment for ${mentee.username}` })).toBeVisible();
    await expect(adminPage.getByText('The previous assignment stays current until you complete the transfer.')).toBeVisible();
    await adminPage.getByRole('button', { name: 'Rank replacements' }).click();
    await expect(adminPage.getByText('Replacement recommendations ranked.')).toBeVisible();
    const recommendations = adminPage.getByRole('table', { name: 'Replacement recommendations' });
    await expect(recommendations.getByRole('row', { name: new RegExp(best.username) })).toBeVisible();
    await expect(recommendations.getByRole('row', { name: new RegExp(other.username) })).toBeVisible();

    // The mentee sees the recommendation and asks for another one with a concern.
    const menteePage = await browser.newPage();
    await signIn(menteePage, mentee.username);
    await menteePage.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Mentee profile' }).click();
    const shown = (await (await mentee.api.get('/api/reassignment')).json()).recommendation.mentorName as string;
    const reassignment = menteePage.getByRole('region', { name: 'Finding you a new mentor' });
    await expect(reassignment).toContainText(`Recommended replacement: ${shown}`);
    await menteePage.getByLabel('Concern for the administrator (optional)').fill('I would prefer someone else.');
    await menteePage.getByRole('button', { name: 'Ask for another recommendation' }).click();
    await expect(menteePage.getByText('Your request was sent to the administrator.')).toBeVisible();

    // The administrator sees the concern, reviews the handover, and completes the transfer copying no staff.
    await adminPage.reload();
    await expect(adminPage.getByText(`Instead of ${shown}`)).toContainText('I would prefer someone else.');
    await adminPage.getByRole('button', { name: 'Rank again' }).click();
    await expect(adminPage.getByText('Replacement recommendations ranked.')).toBeVisible();
    // The mentor the mentee asked to replace stays a choice for the administrator, flagged.
    await expect(recommendations.getByRole('row', { name: new RegExp(shown) })).toContainText('mentee asked for another');
    await expect(adminPage.getByLabel('New mentor', { exact: true }).locator('option', { hasText: shown }))
      .toContainText('mentee asked for another');
    await expect(adminPage.getByLabel('Mentee goals')).toHaveValue('UX design');
    await adminPage.getByLabel('Agreed next actions').fill('Finish the numerical methods notebook.');
    await adminPage.getByLabel('Handover notes for the new mentor').fill('Meets best on Tuesday evenings.');
    await adminPage.getByLabel('Private notes').fill('Previous mentor raised a conduct concern.');
    await adminPage.getByLabel('I reviewed this handover and approve sharing it with the new mentor').check();
    await adminPage.getByRole('button', { name: 'Save handover' }).click();
    await expect(adminPage.getByText('Handover approved.')).toBeVisible();
    const replacement = shown === best.username ? other : best;
    await adminPage.getByLabel('New mentor', { exact: true }).selectOption(replacement.userId);
    await adminPage.getByRole('button', { name: 'Complete transfer' }).click();
    await expect(adminPage.getByText('Transfer complete. The mentee and both mentors were notified.')).toBeVisible();
    await expect(adminPage.getByRole('heading', { name: 'Transfer complete' })).toBeVisible();

    // The new mentor reads the handover on the mentor profile, without the private notes or the leave reason.
    const replacementPage = await browser.newPage();
    await signIn(replacementPage, replacement.username);
    await replacementPage.getByRole('link', { name: 'Edit mentor profile' }).click();
    const handover = replacementPage.getByRole('article', { name: `Handover for ${mentee.username}` });
    await expect(handover).toContainText('UX design');
    await expect(handover).toContainText('Finish the numerical methods notebook.');
    await expect(handover).toContainText('Meets best on Tuesday evenings.');
    await expect(replacementPage.getByText('Previous mentor raised a conduct concern.')).toHaveCount(0);
    await expect(replacementPage.getByText('Relocating for a new role.')).toHaveCount(0);

    // Contact access moves with the assignment.
    const contacts = async (participant: Account) =>
      ((await (await participant.api.get('/api/directory')).json()) as { userId: string }[]).map(contact => contact.userId);
    expect(await contacts(departing)).not.toContain(mentee.userId);
    expect(await contacts(replacement)).toContain(mentee.userId);

    // The mentee is told the transfer completed.
    const notices = await (await mentee.api.get('/api/notifications')).json() as { kind: string; message: string }[];
    expect(notices[0].kind).toBe('MenteeTransferred');
    expect(notices[0].message).toContain(replacement.username);
    expect(JSON.stringify(notices)).not.toContain('Relocating');
  } finally {
    // Withdraw the replacement candidates so later runs on a reused database rank only their own mentors.
    await Promise.all([best, other].map(created => created.api.post('/api/mentor-participation', {
      data: { change: 'Withdrawal' },
    })));
    await Promise.all([departing.close(), mentee.close(), admin.close(), best.close(), other.close()]);
  }
});
