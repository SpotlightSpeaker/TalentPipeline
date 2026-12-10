# 03: Complete a mentor profile and set capacity

**What to build:** Let mentors complete and maintain their own professional profiles, indicate participation, and choose how many mentees they can support.

**Blocked by:** 01 — Run the pilot and self-register

**Status:** done

- [ ] A mentor can save professional background, experience, skills, mentoring interests, and preferences under a stable system ID.
- [ ] The shared skills vocabulary maps supported aliases while preserving unmapped terms for review.
- [ ] A mentor can set capacity to one or two and indicate whether they are participating. A mentor who opts out is InActive and ineligible for new assignments.
- [ ] Profile updates keep identity and contact information separate from professional matching inputs.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `2db9f7b`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.
