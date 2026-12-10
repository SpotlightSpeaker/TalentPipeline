# 11: Record event attendance

**What to build:** Let event staff record verified attendance by scanning attendee QR codes or entering it manually.

**Blocked by:** 09 — Publish and register for events

**Status:** done

- [ ] A registered attendee receives a QR code for in-person check-in. Authorized staff can scan it and see the recorded result.
- [ ] Staff can enter in-person attendance manually as a fallback and record virtual attendance manually.
- [ ] Repeat scans do not duplicate attendance. Event permissions, arrival outside the check-in window, and invalid tokens are handled through the normal check-in flow.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `a1a552f`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.
