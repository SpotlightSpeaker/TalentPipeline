# Talent Pipeline pilot

The Windows pilot runs on ASP.NET Core 10 and serves the Angular 21 app and its API from the same address. It seeds Synthetic Pilot University and assigns every self-registered participant to that institution.

## Run locally

Install the .NET 10 SDK, Node.js 24, and SQL Server Express LocalDB or another SQL Server instance. From the repository root in PowerShell, run:

```powershell
dotnet dev-certs https --trust
npm.cmd --prefix webApp ci
.\scripts\Start-Pilot.ps1
```

Open <https://localhost:5180> and create a synthetic account in one of the four roles. The default database is `TalentPipelinePilot` on `(localdb)\MSSQLLocalDB`. Startup creates it if needed, applies embedded versioned migrations, and repeats the institution seed. To use another SQL Server, set `ConnectionStrings__Pilot` to a connection string with a dedicated database. For a pre-provisioned database, the account needs permission to apply migrations, seed the institution, and use the application tables. To let the app create the database, the account also needs create-database permission.

The API contract is available at `/openapi/v1.json`. Account lockout lasts 30 minutes after five failed sign-ins. Inactive sessions expire after 10 minutes for administrators and 15 minutes for participants. Sign-in, password change, recovery request, and password reset outcomes are stored in `dbo.IdentityAudit` with timestamps and account IDs when an account is found.

### Pilot-admin account

The first start creates the `pilot-admin` IBM Program Administrator account and writes its temporary password to `%LOCALAPPDATA%\TalentPipeline\pilot-admin-credential.txt`. Sign in with it, then choose a new password before administrator workflows open. Changing the password deletes the file. To issue a new temporary password, start the pilot once with `Pilot__AdminHandoff__ReissueOnStartup=true`. Set `Pilot__AdminHandoff__Path` to write the file elsewhere and `Pilot__AdminHandoff__RecoveryEmail` to change the account's recovery email.

### Password recovery and the test inbox

The sign-in page links to password recovery. The pilot emails a reset link to the account's recovery email; the link expires after 30 minutes and works once. The request is answered straight away and the email is prepared and sent in the background, so the answer is the same, and takes the same time, whether or not the account exists. The link always points to `Pilot__PublicUrl`. A successful reset ends existing sessions; a sign-in lockout still runs its 30 minutes. Mail is sent over SMTP to Mailpit on `localhost:1025`. Start Mailpit before requesting a reset, for example with `docker run -d -p 8025:8025 -p 1025:1025 axllent/mailpit` or the Windows release from <https://mailpit.axllent.org>, then read messages at <http://localhost:8025>. Set `Pilot__Mail__Host` and `Pilot__Mail__Port` for another SMTP sink, or `Pilot__Mail__PickupDirectory` to write messages as `.eml` files instead.

### Event feedback

After an event ends, every attendee whose attendance was recorded gets an in-app notification and an email inviting them to a short survey. The survey stays open for seven days and accepts one final submission. Attendees who have not answered get a reminder on days two and five. A background job checks every minute and also runs as soon as attendance is recorded, so attendance reconciled after a virtual event is invited straight away. Each email is recorded before it is sent and marked sent afterwards, so retried jobs do not send it again. Email links point to `Pilot__PublicUrl` (default `https://localhost:5180`).

### Mentorship meetings and check-ins

A current mentor or mentee reports a held meeting from **Mentorship meetings**. The meeting is identified by the match and the reported time to the minute, so the other participant confirms it by reporting the same time, and separate meetings on one day stay separate. The first report sends the mentee one check-in survey (in-app and by email); mentors record meetings without receiving a survey. Check-ins follow the event survey rules: seven days to answer, reminders on days two and five, and one final submission.

### Program feedback

When a mentor reports program completion, the mentor and the mentee of each match that was current at completion are invited to a program survey, one invitation per person and match, with the same seven-day window, reminders, and final submission as event feedback. Mentees and mentors rate the program, their match, and its help with career goals, and say whether they would recommend it. Comments that mention safety, harassment, discrimination, or misconduct are flagged and IBM Program Administrators are notified without the comment text. On **Program feedback review** they see combined results (program figures count each person once, using their latest response, while match satisfaction counts one rating per match; a group with fewer than five respondents is withheld, and match figures need at least five match ratings), open flagged comments (each opening and review is recorded in the comment's access log), and request an AI-generated comment summary. Before comments reach Bob, emails, web addresses, phone numbers, and participant usernames are removed; Bob receives only that comment text and needs at least five comments.

### Mentor scorecard

Mentors open **My scorecard** to see their own whole-program results across all of their matches: mentorship participation (completed meeting check-ins), student satisfaction (the average of mentee meeting-value ratings and program match-satisfaction ratings, with the share rated 4 or 5), and referral response speed (median hours from a referral request to the mentor's first response). The scorecard updates weekly: it counts only responses and events from before the start of the current week (Monday 00:00 UTC), so a mentor cannot tie a change to one answer. A metric needs at least three responses or events; below that it shows "Not enough data", and above it only a band ("3-9" or "10+"), never an exact count. Mentors never see individual answers, and low scores raise no alert.

## Verify

```powershell
dotnet test tests/TalentPipeline.Api.Tests
.\scripts\Update-PilotClient.ps1 -Check
npm.cmd --prefix webApp exec -- playwright install chromium
npm.cmd --prefix webApp run e2e
```

The API suite creates and drops an isolated SQL Server database. Set `TALENT_TEST_SQL` to another server connection with permission to create and drop a database when needed. The Playwright suite runs the same-origin app against `TalentPipelineBrowserTest` by default. Set `TALENT_E2E_SQL` to use another dedicated browser-test database or `TALENT_E2E_URL` to run against a separately started browser-test app. Set `TALENT_E2E_BROWSER_CHANNEL` to `chrome` or `msedge` to use an installed browser. Neither suite needs Mailpit: API tests capture mail in memory, and the browser-test app writes its pilot-admin handoff file and mail under `webApp/.e2e/<port>/`. A browser run against `TALENT_E2E_URL` needs that app started with the same `Pilot__AdminHandoff__*` and `Pilot__Mail__PickupDirectory` settings that `playwright.config.ts` passes.

When the API contract changes, run `.\scripts\Update-PilotClient.ps1` and commit the generated Angular client. The check generates from the running contract in-process and detects differences in the checked-in client. It does not require SQL Server.

To package the Windows pilot with its UI, publish the API project after installing the frontend packages:

```powershell
dotnet publish src/TalentPipeline.Api -c Release
```
