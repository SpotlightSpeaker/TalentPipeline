# Bug Fixes — Pilot Findings

Status: needs-triage

## Overview

26 bugs were logged in `Bugsandfixes.txt` from hands-on testing across all four roles. They span
identity/sign-up, profile UX, resume extraction, skill vocabulary, matching, notifications,
events, offboarding, meetings, referrals, and mentor recommendations.

The bugs are grouped into 13 sub-tasks below, ordered by severity (High → Medium → Low), then
by logical cohesion. Each sub-task targets a narrow slice so changes stay focused and reviewable.

---

## Sub-Task 1 — Fix password-recovery email not sending  *(Bug #15)*

**Status:** [ ] pending

**Intent:**  
Password recovery emails are not arriving. With no settings page (Bug #10) this locks users out
permanently. The root cause needs to be identified in the server logs/config and fixed so that
recovery emails are sent in the pilot environment.

**Expected Outcomes:**
- Requesting a password reset for a valid address results in an email delivered to Mailpit at
  `localhost:8025`.
- Server logs show no SMTP errors for recovery requests.

**Todo List:**
1. Check server startup logs for SMTP connection errors.
2. Verify that [`Pilot__Mail__Host`](README.md) defaults to `localhost` and port to `1025`, and
   that the app resolves to those values in `appsettings*.json` or environment.
3. Confirm Mailpit is running (`docker run -d -p 8025:8025 -p 1025:1025 axllent/mailpit`).
4. If the SMTP settings are wrong, correct them in the relevant `appsettings` file.
5. Add a startup log line that prints the resolved SMTP host/port so misconfiguration is
   visible immediately.

**Relevant Context:**
- README.md §Password recovery and the test inbox
- `src/TalentPipeline.Api/appsettings.json` (mail config)
- Background mail-send service and dispatcher classes under `src/TalentPipeline.Api/`

---

## Sub-Task 2 — Collect first and last name at sign-up  *(Bug #1)*

**Status:** [ ] pending

**Intent:**  
The app shows raw usernames (or email addresses when username is blank) in the top bar and on
dashboards. Users are never asked for a name. First and last name should be collected at
registration and used wherever a display name is shown.

**Expected Outcomes:**
- Sign-up form has First name and Last name fields (both required).
- `ParticipantSession` and the top bar show `FirstName LastName`.
- Existing accounts without names are unaffected at runtime (graceful fallback to username).

**Todo List:**
1. Add `FirstName` and `LastName` string properties to
   [`PilotUser`](src/TalentPipeline.Api/Identity/PilotUser.cs) and add the corresponding
   migration.
2. Add `FirstName` and `LastName` required fields to
   [`RegistrationRequest`](src/TalentPipeline.Api/Identity/IdentityContracts.cs).
3. Update [`PilotAccountService.RegisterAsync()`](src/TalentPipeline.Api/Identity/PilotAccountService.cs)
   to persist the new fields.
4. Update [`ParticipantSession`](src/TalentPipeline.Api/Identity/IdentityContracts.cs) to
   include a `DisplayName` (or `FirstName`/`LastName`) and populate it from the user record.
5. In [`auth.page.html`](webApp/src/app/auth.page.html) add First name and Last name inputs.
6. In the shell/top-bar component replace the username with the display name from the session.

**Relevant Context:**
- [`src/TalentPipeline.Api/Identity/PilotUser.cs`](src/TalentPipeline.Api/Identity/PilotUser.cs)
- [`src/TalentPipeline.Api/Identity/IdentityContracts.cs`](src/TalentPipeline.Api/Identity/IdentityContracts.cs)
- [`webApp/src/app/auth.page.html`](webApp/src/app/auth.page.html)
- Top-bar / shell component in `webApp/src/app/shell/`

---

## Sub-Task 3 — Single non-disclosing error on duplicate sign-up email  *(Bug #14)*

**Status:** [ ] pending

**Intent:**  
Signing up with an already-used email shows two separate error messages (username taken + email
taken) and reveals that the account exists. The password-reset page deliberately avoids this.
Sign-up should do the same: one generic message, no account-existence disclosure.

**Expected Outcomes:**
- Duplicate email at sign-up shows exactly one error: e.g. "An account with these details already
  exists."
- No message names the conflicting field (username or email) separately.

**Todo List:**
1. In [`PilotAccountService.RegisterAsync()`](src/TalentPipeline.Api/Identity/PilotAccountService.cs)
   replace the two separate "already taken" errors with a single non-disclosing validation
   error on a neutral field (e.g. `"recoveryEmail"`).
2. Confirm the frontend displays the single message cleanly.

**Relevant Context:**
- [`src/TalentPipeline.Api/Identity/PilotAccountService.cs`](src/TalentPipeline.Api/Identity/PilotAccountService.cs)
- [`src/TalentPipeline.Api/Identity/IdentityEndpoints.cs`](src/TalentPipeline.Api/Identity/IdentityEndpoints.cs)

---

## Sub-Task 4 — Consistent "access denied" page on 403  *(Bug #8)*

**Status:** [ ] pending

**Intent:**  
Pages that the signed-in user cannot access show partial page content (forms, buttons, "Loading"
text) instead of a clean "Access denied" page. The dashboard pages already handle 403 correctly.
All other protected pages should follow the same pattern.

**Expected Outcomes:**
- Scoring versions, feedback review, matching, and offboarding pages show only the access-denied
  state when the API returns 403.
- No form controls, buttons, or data-loading indicators appear for unauthorised users.

**Todo List:**
1. Identify which pages do not follow the `state.set('denied')` pattern used by
   [`MentorProfilePage`](webApp/src/app/mentor-profile.page.ts).
2. For each affected page, ensure the initial load call sets `state` to `'denied'` on a 403
   response and that the template renders only the access-denied block in that state.
3. Remove any template sections that render while `state === 'loading'` for pages that are
   entirely restricted to one role.

**Relevant Context:**
- [`webApp/src/app/mentor-profile.page.ts`](webApp/src/app/mentor-profile.page.ts) — reference
  implementation of `state.set('denied')`
- Affected pages: scoring-versions, program-feedback-review, matching, offboarding (identified
  in Bug #8)

---

## Sub-Task 5 — Matching status plain-language labels  *(Bug #13)*

**Status:** [ ] pending

**Intent:**  
The mentor profile shows raw internal status codes `"Matched1"` and `"UnMatched"`. These should
be mapped to human-readable labels.

**Expected Outcomes:**
- `"UnMatched"` displays as "Not matched yet".
- `"Matched1"` displays as "Matched with 1 mentee" (and analogously for higher counts if
  applicable).

**Todo List:**
1. In [`webApp/src/app/mentee-profile.page.html`](webApp/src/app/mentee-profile.page.html)
   (and any mentor-side display) add a mapping from the status code to a display string.
2. If the mapping is used in multiple places, extract it to a shared pipe or utility function.

**Relevant Context:**
- [`src/TalentPipeline.Api/Matching/MatchingStore.cs`](src/TalentPipeline.Api/Matching/MatchingStore.cs) —
  defines `"UnMatched"` and `"Matched1"` string constants
- [`webApp/src/app/mentee-profile.page.html`](webApp/src/app/mentee-profile.page.html)

---

## Sub-Task 6 — Notification gaps: assignment, event change, mentor return  *(Bugs #11, #22, #24)*

**Status:** [ ] pending

**Intent:**  
Three events that affect users do not trigger in-app notifications: (a) a mentor being assigned
to a mentee, (b) an event's time being changed, (c) a mentor returning from leave. Each should
dispatch an in-app notification to the relevant parties.

**Expected Outcomes:**
- When a mentor is assigned, both the mentee and the mentor receive an in-app notification
  naming the other person.
- The mentee profile shows the assigned mentor's name.
- When an event's time changes, every registered participant receives an in-app notification.
- When a mentor returns from leave, their mentee(s) receive an in-app notification.

**Todo List:**
1. In the matching endpoint that records an assignment, call the notification dispatcher to
   notify mentee (mentor assigned) and mentor (new mentee assigned).
2. In the event-update endpoint, after a time change is persisted, enqueue a background job
   that notifies all registered participants.
3. In the offboarding endpoint that records a mentor's return from leave, dispatch notifications
   to the affected mentee(s).
4. Update the mentee profile API response to include the assigned mentor's display name.

**Relevant Context:**
- `src/TalentPipeline.Api/Matching/` — assignment endpoint
- `src/TalentPipeline.Api/Events/EventEndpoints.cs` — event update
- `src/TalentPipeline.Api/Offboarding/` — leave/return processing
- `src/TalentPipeline.Api/Notifications/InAppNotificationStore.cs` — notification persistence
- Existing dispatchers: `EventFeedbackDispatcher`, `ReassignmentNoticeDispatcher`

---

## Sub-Task 7 — Show local time in notifications  *(Bug #12)*

**Status:** [ ] pending

**Intent:**  
Meeting notifications show UTC time (e.g. 16:10 UTC) while the meetings page shows local time
(11:10 AM). This creates confusion about which time is correct.

**Expected Outcomes:**
- Notification text that includes a time renders it in the user's local timezone (or includes a
  clear timezone label matching what all other pages show).

**Todo List:**
1. Identify how meeting times are formatted when composing notification text in the backend.
2. Either store the timezone-aware string at notification creation time, or move time formatting
   to the frontend so it uses `Intl.DateTimeFormat` / Angular `DatePipe` with no explicit
   timezone override.

**Relevant Context:**
- `src/TalentPipeline.Api/Feedback/MeetingFeedback.cs` — meeting notification creation
- `webApp/src/app/` — notifications display component

---

## Sub-Task 8 — Save-draft feedback message placement  *(Bug #4)*

**Status:** [ ] pending

**Intent:**  
"Draft saved." appears at the top of the mentee profile page, which is out of view when the
user scrolled down to click Save draft. The message should be near the button.

**Expected Outcomes:**
- After Save draft, the status message appears adjacent to the Save draft button, or the page
  scrolls to bring the message into view.

**Todo List:**
1. In [`mentee-profile.page.html`](webApp/src/app/mentee-profile.page.html) move the
   `<p class="notice">` status element to just above or below the Save draft / Approve buttons.
2. Alternatively, after `saveDraft()` resolves, call `element.scrollIntoView()` on the notice
   element.

**Relevant Context:**
- [`webApp/src/app/mentee-profile.page.ts`](webApp/src/app/mentee-profile.page.ts) — `saveDraft()`
- [`webApp/src/app/mentee-profile.page.html`](webApp/src/app/mentee-profile.page.html) — notice `<p>`

---

## Sub-Task 9 — Add Discard draft button  *(Bug #17)*

**Status:** [ ] pending

**Intent:**  
After re-uploading a resume the mentee is stuck with the new draft and cannot go back to the
previously approved profile. A Discard draft button is needed.

**Expected Outcomes:**
- When a draft exists alongside an approved profile, a Discard draft button appears next to Save
  draft and Approve.
- Clicking it removes the pending draft and restores the approved-profile view.

**Todo List:**
1. Add a `DELETE /mentee-profile/draft` (or equivalent) endpoint in
   [`MenteeProfileEndpoints`](src/TalentPipeline.Api/MenteeProfiles/MenteeProfileEndpoints.cs)
   that removes an unapproved pending upload.
2. In [`mentee-profile.page.ts`](webApp/src/app/mentee-profile.page.ts) add a `discardDraft()`
   method that calls the new endpoint and reloads the profile.
3. In [`mentee-profile.page.html`](webApp/src/app/mentee-profile.page.html) show a Discard
   draft button when both an approved profile and a pending draft exist.

**Relevant Context:**
- [`webApp/src/app/mentee-profile.page.ts`](webApp/src/app/mentee-profile.page.ts)
- [`webApp/src/app/mentee-profile.page.html`](webApp/src/app/mentee-profile.page.html)
- [`src/TalentPipeline.Api/MenteeProfiles/MenteeProfileEndpoints.cs`](src/TalentPipeline.Api/MenteeProfiles/MenteeProfileEndpoints.cs)

---

## Sub-Task 10 — Confirmation dialogs: event cancel, withdrawal  *(Bugs #18, #21)*

**Status:** [ ] pending

**Intent:**  
Two destructive actions have no confirmation step: cancelling event registration and withdrawing
from the mentorship program. After cancellation there is also no way to re-register. Both need
a "Are you sure?" step, and event cancellation needs a re-register path.

**Expected Outcomes:**
- Clicking "Cancel registration" shows a confirmation prompt; only proceeds on confirm.
- After cancellation, the event shows a Register / Join waitlist button again (if registration
  is still open).
- Clicking "Withdraw from program" shows a confirmation prompt; only proceeds on confirm.

**Todo List:**
1. In [`events.page.ts`](webApp/src/app/events/events.page.ts) guard `withdraw()` with a
   `window.confirm()` or a small inline confirm UI before calling the API.
2. In [`events.page.html`](webApp/src/app/events/events.page.html) ensure the Register button
   is shown after a successful withdrawal (the page already reloads events after every change,
   so this should be automatic — confirm the template condition).
3. In [`mentor-participation.panel.ts`](webApp/src/app/offboarding/mentor-participation.panel.ts)
   guard `report()` with a confirmation prompt when the selected change is `Withdrawal`.

**Relevant Context:**
- [`webApp/src/app/events/events.page.ts`](webApp/src/app/events/events.page.ts)
- [`webApp/src/app/events/events.page.html`](webApp/src/app/events/events.page.html)
- [`webApp/src/app/offboarding/mentor-participation.panel.ts`](webApp/src/app/offboarding/mentor-participation.panel.ts)

---

## Sub-Task 11 — Leave form: add start and return dates; show pause on meetings page  *(Bugs #25, #26)*

**Status:** [ ] pending

**Intent:**  
The mentor leave form collects only a reason. Without a start date and expected return date an
admin cannot distinguish short from long leaves. Additionally, while a match is paused the
meetings page still shows "Current match" with the report form, with no visual indication of
the pause.

**Expected Outcomes:**
- Leave form includes Start date and Expected return date fields.
- Backend stores and returns both dates.
- Meetings page shows a "Paused" badge and hides the "Report a meeting" form for paused matches.

**Todo List:**
1. Add `StartDate` and `ExpectedReturnDate` date fields to the leave request contract in
   [`OffboardingEndpoints`](src/TalentPipeline.Api/Offboarding/OffboardingEndpoints.cs) and
   the backing store/migration.
2. In [`mentor-participation.panel.ts`](webApp/src/app/offboarding/mentor-participation.panel.ts)
   add date inputs that appear when "Leave" is selected.
3. In the meetings page template, check whether the match is paused and show a "Paused" label;
   conditionally hide the report-meeting form.

**Relevant Context:**
- [`src/TalentPipeline.Api/Offboarding/OffboardingEndpoints.cs`](src/TalentPipeline.Api/Offboarding/OffboardingEndpoints.cs)
- [`webApp/src/app/offboarding/mentor-participation.panel.ts`](webApp/src/app/offboarding/mentor-participation.panel.ts)
- Meetings page component in `webApp/src/app/`

---

## Sub-Task 12 — Meetings history after reassignment  *(Bug #23)*

**Status:** [ ] pending

**Intent:**  
When a mentee is reassigned, all confirmed meetings with the previous mentor disappear from the
meetings page. Requirements state the new mentor should see the meeting history.

**Expected Outcomes:**
- The meetings page for a mentee lists all confirmed meetings, including those with former
  mentors.
- The new mentor also sees those historical meetings.

**Todo List:**
1. In [`MentorshipMeetings`](src/TalentPipeline.Api/Feedback/MentorshipMeetings.cs) change the
   SQL query so it no longer filters to `EndedAt IS NULL` assignments; include past assignments
   and their meetings.
2. In the frontend meetings page, group or label meetings by match period if needed for clarity.

**Relevant Context:**
- [`src/TalentPipeline.Api/Feedback/MentorshipMeetings.cs`](src/TalentPipeline.Api/Feedback/MentorshipMeetings.cs)
- Current SQL filter: `EndedAt IS NULL`

---

## Sub-Task 13 — Resume extraction improvements  *(Bugs #2, #16)*

**Status:** [ ] pending

**Intent:**  
Two extraction problems: (a) variations in wording (HTML5 → HTML, Intern → Internship) are not
mapped, so matching terms are missed; (b) company names in job history are picked up as skills.

**Expected Outcomes:**
- Aliases `HTML5 → HTML`, `CSS3 → CSS`, `Intern → Internship`, `bachelor of science / bachelor
  of arts → Bachelor's degree`, and similar near-synonyms are normalised to their canonical
  label.
- Company names appearing in work history are not extracted as skills.

**Todo List:**
1. In [`SkillVocabulary.Labels`](src/TalentPipeline.Api/Profiles/SkillVocabulary.cs) add the
   missing alias entries (`HTML5`, `CSS3`, `Intern`, `Internship experience`, etc.).
2. Add a "years of experience" regex pattern to the extraction logic so the summary field is
   parsed for experience duration.
3. In [`ResumeExtractionJob`](src/TalentPipeline.Api/MenteeProfiles/ResumeExtractionJob.cs)
   (or the Bob extraction prompt) add a step that strips or skips the job-history employer name
   tokens before passing text to `SkillVocabulary.FindMentions()`.

**Relevant Context:**
- [`src/TalentPipeline.Api/Profiles/SkillVocabulary.cs`](src/TalentPipeline.Api/Profiles/SkillVocabulary.cs)
- [`src/TalentPipeline.Api/MenteeProfiles/ResumeExtractionJob.cs`](src/TalentPipeline.Api/MenteeProfiles/ResumeExtractionJob.cs)

---

## Sub-Task 14 — Expand skill vocabulary for non-tech fields  *(Bug #3)*

**Status:** [ ] pending

**Intent:**  
The skill vocabulary is almost entirely technical. Non-tech students (e.g. marketing) get nearly
empty profiles. The vocabulary needs common terms from business, marketing, and other majors, or
students should be able to add their own skills.

**Expected Outcomes:**
- A marketing resume with skills like SEO, content marketing, Salesforce, Jira, project
  management, etc. results in a meaningfully populated profile.
- Jira is added as a supported term.
- Option A: vocabulary is expanded. Option B: free-text skill input is added. This plan covers
  Option A (vocabulary expansion) as the lower-risk change.

**Todo List:**
1. In [`SkillVocabulary.Labels`](src/TalentPipeline.Api/Profiles/SkillVocabulary.cs) add terms
   for: marketing disciplines (SEO, SEM, content marketing, social media, brand management),
   project management (Agile, Scrum, Kanban, Jira, Confluence, PMP), business (Excel, PowerPoint,
   Salesforce, HubSpot, Tableau), and common majors (Marketing, Finance, Accounting, Economics,
   Business Administration, Communications).
2. Confirm that the same vocabulary is used by both mentor and mentee profiles (see Bug #5 — same
   `SkillVocabulary` class already shared).

**Relevant Context:**
- [`src/TalentPipeline.Api/Profiles/SkillVocabulary.cs`](src/TalentPipeline.Api/Profiles/SkillVocabulary.cs)

---

## Sub-Task 15 — Mentor recommendations: whole-term background comparison  *(Bug #20)*

**Status:** [ ] pending

**Intent:**  
Professional background is compared word-by-word, so "bachelor of science" matches "bachelor of
arts" at 50/100 purely because they share the word "bachelor". Comparison should use whole
recognised terms, not individual common words.

**Expected Outcomes:**
- Background score reflects genuine overlap in meaningful phrases (degree type, field, industry)
  rather than shared stopwords.
- "Bachelor of science" and "Bachelor of arts" score lower than "Bachelor of science" and
  "Bachelor of science".

**Todo List:**
1. In [`MentorScoring.Terms()`](src/TalentPipeline.Api/Matching/MentorScoring.cs) replace the
   per-word split with a phrase-aware extraction that uses the same `SkillVocabulary.FindMentions()`
   pattern to extract multi-word canonical terms.
2. Update the stopword list (or rely on `SkillVocabulary`) to avoid matching on generic degree
   words like "bachelor", "master", "of", "in".

**Relevant Context:**
- [`src/TalentPipeline.Api/Matching/MentorScoring.cs`](src/TalentPipeline.Api/Matching/MentorScoring.cs)
- [`src/TalentPipeline.Api/Profiles/SkillVocabulary.cs`](src/TalentPipeline.Api/Profiles/SkillVocabulary.cs)

---

## Sub-Task 16 — Referrals: show job title and requisition on closed records  *(Bug #19)*

**Status:** [ ] pending

**Intent:**  
Once a referral is submitted or declined, the mentor's page no longer shows which job it was
for. The resume and note are intentionally hidden, but the job title and requisition number
should remain visible.

**Expected Outcomes:**
- Closed/declined/expired referrals show job title and requisition number.
- Resume attachment and personal note remain hidden on closed referrals.

**Todo List:**
1. In [`referrals.page.html`](webApp/src/app/referrals/referrals.page.html) check the
   conditional that hides the job title and remove it (or restrict it only to the resume/note
   fields).

**Relevant Context:**
- [`webApp/src/app/referrals/referrals.page.html`](webApp/src/app/referrals/referrals.page.html)
- [`webApp/src/app/referrals/referrals.page.ts`](webApp/src/app/referrals/referrals.page.ts)

---

## Notes / Out of Scope for this Plan

The following bugs from the report are explicitly out of scope (user decision) or are
larger features deferred to a future planning pass:

- **Bug #6** — Admin roles on public sign-up: out of scope per user decision.
- **Bug #7** — User management page: out of scope per user decision.
- **Bug #9** — University admin CSV/Excel upload, profile creation, audit logs: out of scope per user decision.
- **Bug #10** — Settings page for username/password changes: out of scope per user decision.
- **Bug #11 (mentor name on profile)** — Mentor display name in API response is part of Sub-Task 6.
- **Bug #24 (notify on mentor return)** — Covered under Sub-Task 6 (notification gaps).
