import { defineConfig, devices } from '@playwright/test';
import { adminHandoffPath, mailPickupDirectory } from './e2e/pilot-files';

// TALENT_E2E_PORT lets parallel worktrees run browser tests without colliding on the default port.
const port = process.env['TALENT_E2E_PORT'] ?? '5180';
const baseURL = process.env['TALENT_E2E_URL'] ?? `http://127.0.0.1:${port}`;

export default defineConfig({
  testDir: './e2e',
  use: { baseURL, ...devices['Desktop Chrome'], channel: process.env['TALENT_E2E_BROWSER_CHANNEL'] },
  webServer: process.env['TALENT_E2E_URL'] ? undefined : {
    command: `npm run build && dotnet run --no-launch-profile --project ../src/TalentPipeline.Api -- --urls http://127.0.0.1:${port}`,
    env: {
      ConnectionStrings__Pilot: process.env['TALENT_E2E_SQL'] ??
        'Server=(localdb)\\MSSQLLocalDB;Database=TalentPipelineBrowserTest;Integrated Security=True;TrustServerCertificate=True',
      Pilot__SpaPath: '../../webApp/dist/talent-pipeline/browser',
      // Each run hands off a fresh pilot-admin password, so the first-sign-in test repeats on a reused database.
      Pilot__AdminHandoff__Path: adminHandoffPath,
      Pilot__AdminHandoff__ReissueOnStartup: 'true',
      Pilot__Mail__PickupDirectory: mailPickupDirectory,
      Pilot__PublicUrl: baseURL,
    },
    url: baseURL,
    timeout: 120_000,
    reuseExistingServer: false,
  },
});
