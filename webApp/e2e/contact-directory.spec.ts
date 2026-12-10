import { expect, test, type Browser, type BrowserContext, type Page } from '@playwright/test';

const password = 'Synthetic!Pilot2026';
const skillPool = ['Kotlin', 'Swift', 'Apache Kafka', 'Ruby', 'Bash', 'Pandas', 'NumPy', 'TensorFlow', 'PyTorch',
  'Apache Spark', 'dbt', 'Salesforce', 'Figma', 'Tableau', 'Power BI', 'Terraform', 'Kubernetes', 'Docker'];

interface Participant { context: BrowserContext; page: Page; username: string; email: string; userId: string }

// Registers through the API, then signs the account in through the sign-in page in its own browser context.
async function participant(browser: Browser, role: string): Promise<Participant> {
  const context = await browser.newContext();
  const username = `directory-${crypto.randomUUID()}`;
  const email = `${username}@example.test`;
  const registration = await context.request.post('/api/identity/register', {
    data: { username, recoveryEmail: email, password, confirmPassword: password, role },
  });
  expect(registration.status()).toBe(201);
  const { userId } = await registration.json() as { userId: string };
  const page = await context.newPage();
  await page.goto('/sign-in');
  await page.getByLabel('Username or email').fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Contact directory' })).toBeVisible();
  return { context, page, username, email, userId };
}

test('matched participants email each other from the directory and others cannot see the address', async ({ browser }) => {
  // A random set of skills no other journey uses ranks this mentor above mentors left in the reused browser-test
  // database (the resume extractor keeps only vocabulary terms), and capacity 1 takes the mentor out of later
  // rankings once assigned.
  const skills = [...skillPool].sort(() => Math.random() - 0.5).slice(0, 3);
  const mentor = await participant(browser, 'Mentor');
  expect((await mentor.context.request.put('/api/mentor-profile', { data: {
    businessUnit: 'Research', primaryMajor: 'Computer Science', professionalBackground: 'Data platform lead',
    yearsOfExperience: 9, skills, mentoringGoals: 'Help students grow data engineering careers',
    mentoringDisciplines: 'Cloud', interests: 'Sustainability', capacity: 1, isParticipating: true,
  } })).ok()).toBeTruthy();

  const mentee = await participant(browser, 'Student');
  await mentee.page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Mentee profile' }).click();
  await mentee.page.getByLabel('Resume file').setInputFiles({
    name: 'synthetic.txt', mimeType: 'text/plain', buffer: Buffer.from(`Skills: ${skills.join(', ')}\n`),
  });
  await mentee.page.getByRole('button', { name: 'Upload resume' }).click();
  await mentee.page.getByRole('button', { name: 'Approve profile' }).click();
  await mentee.page.getByRole('button', { name: 'Request a mentor match' }).click();
  await expect(mentee.page.getByText('Mentor match requested.')).toBeVisible();

  // Before an assignment the mentee has no contact to email.
  await mentee.page.goto('/directory');
  await expect(mentee.page.getByText('You have no current match.')).toBeVisible();

  // The program administrator assigns this mentor directly; the browser-test database may hold other mentors.
  const admin = await participant(browser, 'IbmProgramAdministrator');
  const { requestId } = await (await mentee.context.request.get('/api/matching/request')).json()
    .then((view: { request: { requestId: string } }) => view.request);
  const ranked = await admin.context.request.post(`/api/matching/requests/${requestId}/ranking`);
  expect(ranked.ok()).toBeTruthy();
  const { ranking } = await ranked.json() as { ranking: { rankingId: string; candidates: { mentorId: string }[] } };
  expect(ranking.candidates.map(candidate => candidate.mentorId)).toContain(mentor.userId);
  expect((await admin.context.request.post(`/api/matching/requests/${requestId}/assignment`, {
    data: { rankingId: ranking.rankingId, mentorId: mentor.userId, reason: 'Directory journey pairing.' },
  })).ok()).toBeTruthy();

  // Each side sees the other's address as a link that opens the email client with the recipient filled in.
  await mentee.page.reload();
  const mentorRow = mentee.page.getByRole('row', { name: new RegExp(mentor.username) });
  await expect(mentorRow).toContainText('Your current mentor');
  await expect(mentorRow.getByRole('link', { name: mentor.email })).toHaveAttribute('href', `mailto:${mentor.email}`);

  await mentor.page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Contact directory' }).click();
  await expect(mentor.page.getByRole('heading', { name: 'Contact directory' })).toBeVisible();
  const menteeRow = mentor.page.getByRole('row', { name: new RegExp(mentee.username) });
  await expect(menteeRow).toContainText('Your current mentee');
  await expect(menteeRow.getByRole('link', { name: mentee.email })).toHaveAttribute('href', `mailto:${mentee.email}`);

  // An unrelated mentee sees no contacts, and the API refuses the matched mentor's address.
  const outsider = await participant(browser, 'Student');
  await outsider.page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Contact directory' }).click();
  await expect(outsider.page.getByText('You have no current match.')).toBeVisible();
  await expect(outsider.page.getByRole('link', { name: mentor.email })).toHaveCount(0);
  expect((await outsider.context.request.get(`/api/directory/${mentor.userId}`)).status()).toBe(404);

  // A University Administrator sees institution participants with their addresses.
  const university = await participant(browser, 'UniversityAdministrator');
  await university.page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Contact directory' }).click();
  await expect(university.page.getByRole('link', { name: mentee.email }))
    .toHaveAttribute('href', `mailto:${mentee.email}`);
  await expect(university.page.getByRole('row', { name: new RegExp(mentee.username) })).toContainText('Student (Mentee)');

  for (const account of [mentor, mentee, admin, outsider, university]) await account.context.close();
});
