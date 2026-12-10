# 16: Show Bob Match Factor

**What to build:** Show a reproducible job fit score built from the approved mentee profile and the confirmed requirements of a posting.

**Blocked by:** 04 — Complete a mentee profile from a resume, 15 — Add private postings and review extracted requirements

**Status:** done

- [ ] Each required qualification counts twice a preferred qualification. Supported matches earn full credit, supported partial matches earn half credit, and missing or unverified qualifications earn zero.
- [ ] The explanation distinguishes matched, partially matched, missing, and unverified qualifications, and offers grounded improvement suggestions.
- [ ] Bob shows an unavailable state when the posting has no scorable requirements or the profile has insufficient relevant evidence. Approved profile or posting changes trigger recalculation.
- [ ] Scoring uses professional evidence with PII excluded and stays reproducible under the deterministic test provider.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `6f9dac0`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.
