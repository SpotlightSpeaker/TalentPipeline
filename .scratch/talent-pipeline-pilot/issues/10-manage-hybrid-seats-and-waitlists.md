# 10: Manage hybrid seats and waitlists

**What to build:** Let attendees choose an attendance format and manage seat availability and waitlists for each format.

**Blocked by:** 09 — Publish and register for events

**Status:** done

- [ ] Hybrid attendees select in-person or virtual attendance. Capacity and waitlist position are tracked separately for the selected format.
- [ ] When a cancellation opens a place, the system promotes the next eligible person in that format and communicates the change.
- [ ] Concurrent requests for the last seat cannot overbook it. The losing request receives current registration or waitlist status.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `71e2ee6`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.
