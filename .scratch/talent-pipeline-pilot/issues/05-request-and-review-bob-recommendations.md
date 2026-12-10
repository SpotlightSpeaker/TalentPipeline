# 05: Request and review Bob’s mentor recommendations

**What to build:** Let an eligible mentee request a match and let the IBM Program Administrator review up to three ranked, explainable candidates.

**Blocked by:** 03 — Complete a mentor profile and set capacity, 04 — Complete a mentee profile from a resume

**Status:** done

- [ ] A completed mentee profile can request matching. Bob considers mentors with complete profiles, active participation, and open capacity.
- [ ] Factor scores range from 0 to 100 and use approved profile evidence. Apply 20% skills, 20% career and mentoring goals, 25% professional background, 25% experience, and 10% interests.
- [ ] Missing evidence receives zero credit and appears in the explanation. Location and scheduling availability do not affect scores. Equal scores use a stable internal mentor ID tie-break.
- [ ] Recommendations retain factor scores and the formula version. Relevant profile or capacity changes mark the list stale, and the administrator can request a fresh ranking.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `9344b47`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.
