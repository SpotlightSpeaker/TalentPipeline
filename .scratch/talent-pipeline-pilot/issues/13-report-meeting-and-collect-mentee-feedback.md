# 13: Report a meeting and collect mentee feedback

**What to build:** Let either participant report or confirm a held meeting and send one check-in survey to the mentee.

**Blocked by:** 06 — Create a mentor assignment, 12 — Send and collect event feedback

**Status:** done

- [ ] A current mentor or mentee can report a held meeting or confirm a report for the same match and reported meeting time. Distinct meetings on the same day can be recorded separately.
- [ ] Duplicate reports resolve to one meeting and one mentee survey invitation. The mentor can record attendance without receiving a meeting survey.
- [ ] An unrelated participant cannot report the meeting. Responses follow the shared survey window, reminders, and final submission rules.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `fa87791`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.
