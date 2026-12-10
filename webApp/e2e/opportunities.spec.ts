import { expect, Page, test } from '@playwright/test';

test('a program administrator publishes and closes an opportunity from the board', async ({ page }) => {
  await signIn(page, 'IbmProgramAdministrator');
  await page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Manage opportunities' }).click();
  const title = `Platform Internship ${crypto.randomUUID()}`;
  // Field lookups stay inside the publishing form: on a reused browser-test database the board below lists earlier
  // runs' postings, whose qualification lists share these names.
  const publisher = page.getByRole('region', { name: 'Publish a program opportunity' });
  await publisher.getByLabel('Title', { exact: true }).fill(title);
  await publisher.getByLabel('Opportunity type', { exact: true }).selectOption('internship');
  await publisher.getByLabel('Official posting link').fill(`https://www.ibm.com/careers/${crypto.randomUUID()}`);
  await publisher.getByLabel('Required qualifications', { exact: true }).fill('ML');
  await publisher.getByRole('button', { name: 'Publish opportunity' }).click();
  // This run's posting, found by its unique title.
  const posting = page.getByRole('article').filter({ has: page.getByRole('heading', { name: title, exact: true }) });
  await expect(posting.getByRole('list', { name: 'required qualifications', exact: true }))
    .toContainText('Machine Learning');
  await posting.getByRole('button', { name: 'Close posting' }).click();
  await expect(posting.getByText('Closed', { exact: true })).toBeVisible();
});

test('an unmatched mentee records a submission only after confirming it', async ({ browser, page, context, baseURL }) => {
  const admin = await browser.newPage({ baseURL });
  const title = `Data Science Internship ${crypto.randomUUID()}`;
  const postingUrl = `https://www.ibm.com/careers/${crypto.randomUUID()}`;
  try {
    await signIn(admin, 'IbmProgramAdministrator');
    const created = await admin.request.post('/api/opportunities', {
      data: { title, type: 'internship', postingUrl, workMode: 'remote' },
    });
    expect(created.status()).toBe(201);
  } finally {
    await admin.close();
  }

  await signIn(page, 'Student');
  await page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Browse opportunities' }).click();
  await page.getByLabel('Search opportunities').fill(title);
  await page.getByLabel('Filter by work mode').selectOption('remote');
  await page.getByRole('button', { name: 'Search', exact: true }).click();
  const posting = page.getByRole('article').filter({ has: page.getByRole('heading', { name: title }) });
  await posting.getByRole('button', { name: 'Save to shortlist' }).click();
  const tracker = page.getByRole('region', { name: 'Application tracker' }).getByRole('listitem', { name: title });
  await expect(tracker.getByText('Saved', { exact: true })).toBeVisible();

  await context.route(postingUrl, route => route.fulfill({ body: 'Synthetic official posting' }));
  const apply = posting.getByRole('link', { name: 'Apply' });
  await expect(apply).toHaveAttribute('href', postingUrl);
  const [newTab] = await Promise.all([context.waitForEvent('page'), apply.click()]);
  await expect(newTab).toHaveURL(postingUrl);
  await newTab.close();
  await expect(posting.getByText('Did you submit your application?')).toBeVisible();
  await expect(tracker.getByText('Submitted', { exact: true })).toHaveCount(0);
  await posting.getByRole('button', { name: 'Yes, I submitted' }).click();
  // Reload only after the confirmation is saved; reloading earlier can abort the request.
  await expect(tracker.getByText('Submitted', { exact: true })).toBeVisible();
  await page.reload();
  await expect(tracker.getByText('Submitted', { exact: true })).toBeVisible();
  await expect(tracker.getByText('Saved', { exact: true })).toBeVisible();
});

async function signIn(page: Page, role: 'IbmProgramAdministrator' | 'Student'): Promise<void> {
  const recoveryEmail = `opportunities-${crypto.randomUUID()}@example.test`;
  const password = 'Synthetic!Pilot2026';
  const registration = await page.request.post('/api/identity/register', {
    data: { recoveryEmail, password, confirmPassword: password, role },
  });
  expect(registration.status()).toBe(201);
  await page.goto('/sign-in');
  await page.getByLabel('Username or email').fill(recoveryEmail);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: /dashboard/ })).toBeVisible();
}

test('a mentee reviews Bob\'s extracted requirements and saves a private external posting', async ({ page }) => {
  await signIn(page, 'Student');
  await page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Browse opportunities' }).click();
  const privatePostings = page.getByRole('region', { name: 'Add a posting you found' });
  const title = `Data Platform Intern ${crypto.randomUUID()}`;
  await privatePostings.getByLabel('Posting link').fill(`https://jobs.example.com/${crypto.randomUUID()}`);
  await privatePostings.getByLabel('Pasted job description').fill([
    'Required qualifications:',
    '- Python and SQL',
    '- Coursework in ML',
    'Preferred qualifications:',
    '- K8s experience',
  ].join('\n'));
  await privatePostings.getByRole('button', { name: 'Extract requirements' }).click();

  const required = privatePostings.getByRole('list', { name: 'Required qualifications to confirm' });
  const preferred = privatePostings.getByRole('list', { name: 'Preferred qualifications to confirm' });
  await expect(required.getByRole('listitem')).toHaveText([/Python/, /SQL/, /Machine Learning/]);
  await expect(preferred.getByRole('listitem')).toHaveText([/Kubernetes/]);
  await expect(privatePostings.getByText('External listing')).toBeVisible();

  await required.getByRole('button', { name: 'Remove SQL' }).click();
  await privatePostings.getByLabel('Add a qualification').fill('dbt');
  await privatePostings.getByLabel('Qualification priority').selectOption('required');
  await privatePostings.getByRole('button', { name: 'Add qualification' }).click();
  await expect(required.getByRole('listitem')).toHaveText([/Python/, /Machine Learning/, /dbt/]);
  await privatePostings.getByLabel('Title').fill(title);
  await privatePostings.getByLabel('Opportunity type').selectOption('internship');
  await privatePostings.getByRole('button', { name: 'Confirm and save posting' }).click();

  const posting = page.getByRole('article').filter({ has: page.getByRole('heading', { name: title }) });
  await expect(posting.getByText('External listing')).toBeVisible();
  await expect(posting.getByText('Private to you')).toBeVisible();
  await expect(posting.getByRole('list', { name: 'required qualifications' }).getByRole('listitem'))
    .toHaveText(['Machine Learning', 'Python', 'dbt']);
  await expect(page.getByText('1 of 3 private postings saved')).toBeVisible();
});
