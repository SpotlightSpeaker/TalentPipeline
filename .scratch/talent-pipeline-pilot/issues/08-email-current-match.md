# 08: Email a current match

**What to build:** Let matched mentors and mentees contact each other from the directory using their own email client.

**Blocked by:** 06 — Create a mentor assignment

**Status:** done

- [ ] The current authorized match's email address opens the default email client with the recipient filled in. The participant composes and sends the message there.
- [ ] University Administrator visibility is institution-scoped and IBM Program Administrator visibility follows program scope.
- [ ] Both UI and API deny a former or unrelated match's contact access after the assignment ends.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `df09014`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.
