# 14: Publish and track opportunities

**What to build:** Let administrators publish and close program opportunities and let mentees plan and track applications.

**Blocked by:** 01 — Run the pilot and self-register

**Status:** done

- [ ] An authorized administrator can publish or close a posting, subject to approved domains. The posting carries the qualifications needed for downstream comparison.
- [ ] Mentees can discover, search, filter, and shortlist postings, including when they do not have a mentor assignment.
- [ ] Apply opens the official posting externally. Only the mentee's confirmation records an application as submitted, with a visible status history.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `e2140dd`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.
