# 19: Transfer a mentee to a replacement mentor

**What to build:** Let the administrator consider replacement recommendations and complete a transfer while preserving the mentee's history.

**Blocked by:** 18 — Record offboarding and open reassignment

**Status:** done

- [ ] Bob ranks replacements in the case context using the same versioned formula, retaining the previous assignment until the transfer. The mentee can ask to see another recommendation before the administrator selects.
- [ ] The transfer ends the old assignment, creates the new one, and updates statuses and capacity in one transaction. A conflict or failure leaves the original assignment intact.
- [ ] The new mentor receives the mentee's goals, agreed next actions, and an administrator-reviewed handover. Private notes and leave reasons stay restricted.
- [ ] Open cases show when they pass seven days. The mentee and affected mentors receive transfer notices, with staff copied only when explicitly selected.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `c77eb7b`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.
