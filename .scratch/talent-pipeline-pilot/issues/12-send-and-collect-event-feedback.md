# 12: Send and collect event feedback

**What to build:** Invite eligible attendees to submit event feedback once through a survey with a clear deadline.

**Blocked by:** 11 — Record event attendance

**Status:** done

- [ ] Recorded attendees receive an invitation and have seven days to submit. Unanswered invitations get reminders on days two and five.
- [ ] Submission is final and counted once. Expired, already submitted, or ineligible requests cannot create a response.
- [ ] Notifications appear in the app and the pilot email goes to Mailpit. Retried invitations or reminders do not create duplicate deliveries.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `2ad25f1`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.
