# 09: Publish and register for events

**What to build:** Let pilot administrators publish events and let participants discover, register for, and cancel them.

**Blocked by:** 01 — Run the pilot and self-register

**Status:** done

- [ ] IBM Program Administrators and University Administrators can create and publish events. University Administrator access follows the configured pilot university.
- [ ] Participants can browse published events, register once, and cancel. An administrator can edit or cancel an event using the event lifecycle.
- [ ] Participants receive relevant in-app confirmation and cancellation notifications. Event visibility does not depend on an active mentorship match.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `f769f48`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.
