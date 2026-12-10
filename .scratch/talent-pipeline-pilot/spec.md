# Talent Pipeline pilot specification

Status: ready-for-agent

## Problem Statement

The pilot owner needs to exercise the talent pipeline for one university with synthetic data. The pilot must show how mentees and mentors register, how Bob recommends mentors, and how an administrator makes and maintains assignments. Participants also need events, feedback, internship and referral tracking, and a simple way to contact their matches. The master requirements and merge instructions contain older workflows and open decisions that would lead to conflicting implementations if used independently.

## Solution

Build a single-university pilot with four self-registered roles and standard password login. Use approved professional profiles to generate explainable mentor recommendations and job Match Factors. Give the pilot owner an IBM Program Administrator account for hands-on testing of assignment creation and cross-role administration. Support the related pilot workflows through a shared set of participant, institution, match, and opportunity identifiers, with role-scoped access throughout.

## User Stories

### Registration, access, and contact

1. As a participant, I want to register as a Student (Mentee), Mentor, IBM Program Administrator, or University Administrator, so that I can use the correct pilot workflow.
2. As a participant, I want to sign in with my email address or username and password, so that I can return to my account.
3. As a username-based user, I want to supply a recovery email, so that I can regain access if I forget my password.
4. As a participant, I want to arrive on my role’s dashboard after signing in, so that I can find the actions available to me.
5. As a University Administrator, I want access scoped to the pilot university, so that I can manage its participants, events, and reports.
6. As a pilot owner, I want the first IBM Program Administrator account to use `pilot-admin` with a temporary password, so that I can test administrator workflows and then change the password.
7. As an administrator, I want sign-in and role-sensitive actions recorded, so that I can review access and changes.
8. As a mentor or mentee, I want to open my current match’s address in my email client, so that I can compose and send a message myself.
9. As a participant whose match has ended, I want directory access to follow the current assignment, so that former matches cannot retrieve my email address through the directory.
10. As a participant using a phone, keyboard, or screen reader, I want to use the same workflows, so that I can complete the pilot independently.

### Profiles, Resume Intelligence, and matching

11. As a mentor, I want to complete my own professional profile and state my capacity, so that Bob can recommend me for appropriate assignments.
12. As a mentor, I want to indicate whether I’m participating, so that I receive recommendations only when I’m active and have room for another mentee.
13. As a mentee, I want to upload a resume, so that I can complete my professional profile with evidence Bob can use.
14. As a participant who uploads a resume, I want to review and correct the redacted draft, so that I control which professional information Bob uses.
15. As a participant updating a resume, I want the current approved profile to stay active during review, so that an incomplete draft doesn’t affect recommendations.
16. As a participant whose resume cannot be safely redacted, I want to be asked for a corrected upload, so that identifying information stays out of the professional profile.
17. As a participant, I want related spellings and aliases to map to the same skill, so that Bob recognizes the experience I entered.
18. As a participant with a niche skill, I want the original term preserved when a mapping is uncertain, so that my profile stays accurate.
19. As a mentee with an approved profile, I want to request a mentor match, so that the administrator can review recommendations for me.
20. As an IBM Program Administrator, I want up to three ranked eligible mentors with scores and explanations, so that I can make an informed assignment.
21. As an IBM Program Administrator, I want Bob’s ranking to ignore location and scheduling availability, so that the agreed professional criteria drive ranking.
22. As an IBM Program Administrator, I want to leave a mentee unassigned when the candidate pool is unsuitable, so that I can review a later ranking.
23. As an IBM Program Administrator, I want to select a low-scoring eligible candidate with a recorded reason, so that I can apply judgment and preserve an audit record.
24. As an IBM Program Administrator, I want to know when profiles or capacity have changed since ranking, so that I can refresh before acting.
25. As a mentor, I want assignments to stay within my declared capacity, so that I can support everyone assigned to me.
26. As a mentee, I want one current mentor assignment, so that I know whom to contact.
27. As a pilot owner, I want to see which scoring version produced a recommendation, so that I can explain past decisions after the weights change.

### Events and feedback

28. As a University Administrator, I want to create and publish university events, so that participants can discover and register for them.
29. As an IBM Program Administrator, I want to create and publish events, so that I can run program activities in the pilot.
30. As a participant, I want to browse, register for, and cancel events, so that I can manage my plans.
31. As a hybrid event attendee, I want to choose in-person or virtual attendance, so that I use a place in the correct capacity pool.
32. As a waitlisted participant, I want promotion when a place opens, so that I can attend if capacity permits.
33. As an event staff member, I want to scan an attendee’s QR code and have a manual fallback, so that I can record in-person attendance.
34. As a virtual event organizer, I want to record attendance manually, so that the pilot can report attendance and send attendee surveys.
35. As an attendee, I want to receive a survey after my attendance is recorded, so that I can comment on the event.
36. As a mentor or mentee, I want to report or confirm a held meeting, so that the platform records one check-in for the same meeting.
37. As a mentee, I want to receive a survey about a held mentorship meeting, so that I can give feedback on its value.
38. As a participant, I want a clear survey deadline and reminders before submitting, so that I can respond within the window.
39. As a respondent, I want my submission to be final and counted once, so that my survey contribution is recorded consistently.
40. As a program participant, I want to give feedback at the end of the program, so that the pilot owner can assess the experience.
41. As a mentor, I want to see my aggregate scorecard when there are enough observations, so that I can learn from feedback while protecting respondents.
42. As an authorized administrator, I want to review a flagged comment with an audit record, so that the program can follow up on serious concerns.
43. As a pilot owner, I want to receive test notifications in a test inbox, so that I can verify email content and timing safely.

### Internships and referrals

44. As an administrator, I want to publish and close opportunities, so that mentees can find current postings.
45. As a mentee, I want to add up to three private postings using an HTTPS URL and pasted description, so that I can track opportunities I found myself.
46. As a mentee, I want to review extracted posting requirements, so that Bob compares my profile with the right qualifications.
47. As a mentee, I want to search, filter, and shortlist opportunities, so that I can focus on relevant roles.
48. As a mentee, I want a score with supporting evidence, gaps, and ways to improve, so that I understand how my profile fits a posting.
49. As a mentee, I want Bob to distinguish missing qualifications from insufficient evidence, so that I know whether to develop a skill or update my profile.
50. As a mentee, I want to open the official application and record whether I submitted it, so that my application tracker stays accurate.
51. As an unmatched mentee, I want to save and track applications, so that I can pursue opportunities while waiting for a mentor.
52. As a matched mentee, I want to share a specific posting and resume with my assigned mentor through a referral request, so that I control what they can see.
53. As a mentor, I want to approve, decline, ask for details, or record a referral I submitted externally, so that the mentee knows its status.
54. As a mentee, I want referral access tied to the current match, so that I can decide whether to share a request with a replacement mentor.
55. As a mentee, I want to delete my referral attachment, so that I can control how long my resume is available.

### Analytics, offboarding, and reassignment

56. As a University Administrator, I want institution-scoped metrics, so that I can track participation, events, applications, and referrals for my university.
57. As an IBM Program Administrator, I want a dashboard summary with current counts, trends, and source freshness, so that I can understand the pilot activity.
58. As an administrator, I want a Refresh button, so that I can see recent changes during testing.
59. As an administrator, I want reports and exports to suppress small groups, so that filtered results do not expose individual activity.
60. As a mentor, I want to report leave, withdrawal, or program completion, so that an administrator can respond to changes in my participation.
61. As an IBM Program Administrator, I want to see affected mentees when a mentor becomes inactive, so that I can pause or begin reassignment as appropriate.
62. As an IBM Program Administrator, I want eligible replacement recommendations while retaining the old assignment record, so that I can manage the transfer without losing continuity.
63. As a mentee, I want to request a different replacement before reassignment is final, so that I can raise a concern with the administrator.
64. As an IBM Program Administrator, I want to see reassignment cases open more than seven days, so that I can follow up on overdue cases.
65. As a new mentor, I want the mentee’s goals, agreed next actions, and an administrator-reviewed handover, so that I can continue the mentorship.
66. As a departing mentor, I want my private notes and leave reason restricted to authorized administrators, so that sensitive details stay private.
67. As an affected participant, I want notice when a transfer completes, so that I know my assignment has changed.

### Pilot operation and scoring

68. As a pilot owner, I want to run the application locally on Windows with repeatable synthetic data, so that I can demonstrate workflows without outside services.
69. As a mentee, I want to upload a text-based PDF, DOCX, or TXT resume, so that I can complete my professional profile using a supported file.
70. As a mentee with a scanned resume, I want clear instructions when the file has no extractable text, so that I can submit a text-based replacement.
71. As a participant, I want processing and reminders to survive a restart, so that I receive each expected result or notification once.
72. As an IBM Program Administrator, I want to preview and publish a new mentor scoring version, so that I can adjust policy and retain the scoring context of past decisions.
73. As an IBM Program Administrator, I want equal scores to return in a stable order and explanations to identify missing evidence, so that I can reproduce and interpret Bob's recommendations.
74. As an event attendee, I want a clear response if someone else takes the last seat, so that I can see my current registration or waitlist status.
75. As a participant, I want Bob's configured model to receive only permitted and redacted information, so that private participant records stay inside Talent Pipeline.

## Implementation Decisions

### Technical baseline

- Use database-report as the technical reference. Run the local Windows demo as one ASP.NET Core 10 application serving an Angular 21 and TypeScript 5.9 SPA and the API from the same origin. Separate domain rules, use cases, infrastructure, and HTTP endpoints. Keep feature boundaries for Identity, Matching, Events, Feedback, Referrals, Analytics, and Offboarding. Share assignment and capacity rules between initial matching and reassignment.
- Use an independent local SQL Server database, Dapper for application data, versioned migrations, and a repeatable synthetic-data seed. Keep the integration-test database separate and disposable. Use transactions and constraints to enforce one current assignment per mentee and prevent capacity or seat limits from being exceeded. Recheck current eligibility and capacity inside the transaction that saves an assignment, transfer, or registration.
- Publish an OpenAPI contract from the API. Generate the Angular client with NSwag, check the generated client into source control, and check for drift when the contract changes.
- Use ASP.NET Core Identity with a SQL Server-backed account store and same-origin session cookies for local sign-in, recovery, lockout, and sessions. Apply role and assignment authorization at server entry points. Retain the pilot self-registration and recovery requirements.
- Host Hangfire inside the ASP.NET Core application and use SQL Server-backed job storage. Use it for resume extraction, reminders, attachment cleanup, and dashboard refresh. Make jobs safe to retry and recover after a restart. Use MailKit and Mailpit for the test inbox alongside in-app notifications.
- Store resume uploads and referral attachments in private, encrypted local storage behind an application interface. Keep the temporary extraction flow separate from retained referral attachments. Check the current request and assignment on each mentor download. Apply the cleanup and retention rules for the corresponding flow.
- Use a deterministic Bob test provider for the first local demo. Encapsulate model calls behind a configurable .NET interface for extraction and summaries. Calculate mentor rankings and Match Factor percentages in application code in both modes. A configured model may receive locally redacted resume text, non-identifying professional evidence, and permitted aggregate metrics. Keep raw resumes, identities, private notes, and individual survey answers inside the application. Record model and processing metadata for diagnosis and audit.

### Pilot identity and access

- Configure one university and use synthetic participant records, resumes, referrals, and activity. All four roles self-register with standard credentials. Assign institutional scope from the pilot configuration. Use server-side role, institution, and assignment checks for downstream access.
- Provide the pilot owner the `pilot-admin` IBM Program Administrator login and a temporary password through the implementation’s credential handoff. Require a password change after first sign-in. No live credential is included in this specification.
- Collect a recovery email for every account. Keep the master’s single-use password reset link with a 30-minute expiry, account lockout, session handling, and audit requirements. Password expiration and its reminder are removed.
- Use IBM colors, Carbon-inspired layouts, and responsive WCAG 2.2 AA interfaces. The contact directory opens the default email client with the recipient filled in. Mentors and mentees can retrieve addresses for current matches. University Administrator directory access is institution-scoped, and IBM Program Administrator access follows program scope.

### Profiles and matching

- Collect mentor profiles through self-service. A mentee finishes their profile after uploading a text-based PDF, DOCX, or TXT resume and approving the extracted professional profile. When a scanned PDF contains no extractable text, explain why and ask for a text-based replacement. Use a stable, non-identifying system ID to link authorized updates. Redact PII before downstream professional processing, delete the original extraction upload, and retain the last approved profile until a draft is approved. Request a corrected upload if redaction fails. Use a separate restricted flow for referral attachments.
- Use a shared skills vocabulary for mentors, mentees, and job postings. Map known aliases, preserve uncertain original labels, and use profile facts as evidence for explanations. Maintain identity and contact details outside the professional matching inputs.
- Treat mentors as `UnMatched`, `Matched1`, `Matched2`, or `InActive`, and mentees as `UnMatched`, `Matched1`, or `InActive`. Eligibility depends on participation, profile completion, open capacity, and current assignment rules. The limit is one current mentor per mentee and at most two current mentees per mentor, subject to the mentor’s declared limit. Scheduling availability and geography have no ranking weight. A mentor’s participation state remains an eligibility gate.
- Score each mentor factor from 0 to 100 with documented, testable rules and approved profile evidence. Give zero credit when evidence for a factor is missing and explain the gap. Apply the weights below to initial matching and reassignment. Use consistent ordering by stable internal mentor ID when overall scores tie.
- Let an IBM Program Administrator preview and publish a scoring version. Seed the agreed weights below and validate that published weights total 100%. Use a new version for subsequent rankings. Store the version and factor scores with each recommendation and preserve the historical scoring context of past recommendations and assignments.

| Factor | Weight |
| --- | ---: |
| Skills alignment | 20% |
| Career and mentoring goals | 20% |
| Professional background | 25% |
| Experience | 25% |
| Interests | 10% |

- Bob returns up to three ranked eligible candidates with rationale. The IBM Program Administrator selects from Bob’s recommendations or leaves the mentee unassigned or waitlisted where applicable. Capture a reason for a low-scoring selection. Flag stale candidate lists, allow on-demand reranking, and revalidate eligibility and capacity when committing. Create the assignment and update capacity and statuses atomically.

### Events, notifications, and feedback

- Both administrator roles can create and publish events. University Administrators act within their institution. Pilot events support discovery, registration, cancellation, capacity, and waitlist promotion. Track in-person and virtual capacity separately for hybrid events. Staff scan attendee QR codes in person, with manual fallback and manual virtual attendance.
- Deliver participant notifications in the app. Use the pilot test inbox to verify email delivery, content, and timing. Apply the same pilot policy to reassignment notifications.
- Use event attendance and program completion for their respective surveys. Either mentor or mentee may report or confirm a meeting. Use match and reported meeting time to distinguish meetings and prevent duplicate surveys for the same meeting. Send the meeting survey to the mentee. Use a seven-day survey window, with reminders on days two and five for unanswered invitations. Submission is final.
- Show mentor scorecard metrics only when backed by at least three responses or events. Keep low-score alerts out of scope. Preserve administrator review for flagged comments, audited access to individual responses, and PII removal from AI comment summaries.

### Opportunities and referrals

- Let mentees create up to three private postings using an HTTPS URL and pasted job description. Label outside listings as external and validate program-published posting domains. Review extracted fields before saving. Preserve duplicate detection, search, filters, and shortlists.
- Calculate Bob Match Factor from the approved, non-PII professional profile and requirements confirmed from the posting. Weight each required qualification twice as much as each preferred qualification. Give full credit for supported matches, half for supported partial matches, and zero for missing or unverified qualifications. Show the percentage and distinguish evidence gaps from missing qualifications. Return an unavailable state if the posting has no scorable qualifications or the profile contains insufficient relevant evidence. Recalculate when approved inputs change.
- Open the official application externally. Record a submitted application only after the mentee confirms submission. Make saving and tracking available to unmatched mentees. Route referrals only to the current assigned mentor and preserve the master’s request limits and status workflow. The mentor records external referral submission in the pilot.
- Keep private postings visible to the owner until shared through a referral. Restrict the mentor’s access to the active request and current assignment. On reassignment, revoke the departing mentor’s access and let the mentee choose whether to make a new request. Encrypt attachments, delete them 90 days after the request closes, and support earlier deletion by the mentee. Preserve status history after the file is deleted.

### Analytics and offboarding

- Report participation, active assignments, events, participant-reported check-ins, confirmed external applications, and referral stages from their source modules. Keep scoped views, filters, exports, and the standard AI summary. Apply the fewer-than-five suppression rule across tables, charts, drilldowns, exports, and summaries. Provide on-demand refresh, daily refresh, and source freshness indicators.
- Allow reassignment to start only when the current mentor is `InActive`. Show affected mentees and let the administrator pause the existing match or start a case. Request replacement rankings in the context of that case while retaining the previous assignment. Keep the seven-day target. Let the mentee request a different recommendation before the administrator makes the final selection.
- In one transaction, end the old assignment, create the replacement, and update statuses and capacity. Preserve mentorship history and restrict private notes and leave reasons to authorized administrators. Share approved handover details with the new mentor. Notify the mentee and affected mentors and copy staff only when explicitly selected.

## Testing Decisions

- Use public application workflows as the primary testing boundary. Use xUnit for observable API and use-case behavior against a disposable SQL Server database and Playwright for main browser journeys. Follow the reference project's xUnit API-test conventions where applicable. The Talent Pipeline workspace currently contains requirements and specs, with application tests to be created alongside the workflows.
- Start with registration, resume approval, mentor recommendation and assignment, and role-based access. Cover pilot-admin first login and password change, password recovery, correct role routing, directory visibility, and loss of access after transfer. Verify permissions through the interface and direct API requests.
- Verify that the local demo runs using seeded synthetic data and a deterministic Bob provider. Test text-based PDF, DOCX, and TXT, a scanned PDF without extractable text, redaction failure, approved-profile version swaps, and temporary-file cleanup. Verify that AI requests and processing logs follow the agreed data rules.
- Use fixed profiles to verify the exact weights, factor-score evidence and missing-evidence explanations, ties, top-three limits, exclusions, low-score reasons, and stale-list refresh. Publish a scoring version after previewing it and verify the version used by past and new recommendations. Change only location or scheduling availability and verify the ranking stays the same.
- Exercise simultaneous requests for a final mentor slot and event seat. Verify that the losing request gets current availability and that the committed assignment or seat count is correct. Verify that a failed transfer preserves the original assignment.
- Exercise event capacity by format, waitlist promotion, attendance, test-inbox delivery, meeting deduplication, final survey submissions, and scorecard thresholds. Retry representative jobs and verify one observable notification or processed result per action. Verify that low satisfaction produces no scorecard alert and that serious flagged comments remain reviewable.
- Verify visibility of private postings and attachments, Match Factor scoring and unavailable states, external application confirmation, referral status, revocation after transfer, and attachment deletion. Check dashboard refresh and small-group suppression in reports, exports, and summaries.
- Exercise withdrawal, leave, return, and reassignment. Verify overdue case visibility, recipient selection, history preservation, handover approval, and private-note restrictions.
- Check that the generated Angular client matches the current OpenAPI contract as part of the build checks.

## Out of Scope

- Shared pilot hosting, selection of a live AI provider before the local demo, and OCR for scanned resumes.
- Multiple participating universities in the pilot, managed identity, administrator approval or allowlisting at sign-up, and real participant records or resumes.
- SkillsBuild integration, standalone outcome tracking, long-term employment KPIs, password expiration, and legacy onboarding imports, invitations, and bulk provisioning.
- Meeting scheduling, calendar integration for mentorship meetings, scheduling compliance, rotating event self-check-in QR, automatic webinar attendance, and matched-pair-only events.
- Mentor ratings of mentees, edits to submitted surveys, and low-score alerts for mentor scorecards.
- Direct application submission to IBM systems, live referral integration, administrator referral routing to other mentors, and making private mentee postings public as part of the referral workflow.
- Diversity analytics, interactive Ask Bob querying, a manual-administration savings baseline, and a separate pilot acceptance-target section.

## Further Notes

- Use this specification for the pilot decisions that supersede older wording in the merged requirements. Read established base controls and feature details alongside this spec when they remain applicable.
- The first administrator account is for the pilot owner’s hands-on testing. Use synthetic cross-role scenarios when exercising administrator capabilities.
- Intended issue label is `ready-for-agent`.
