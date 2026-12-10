# 06: Create a mentor assignment

**What to build:** Let the IBM Program Administrator select a recommended mentor or leave the mentee unassigned.

**Blocked by:** 05 — Request and review Bob’s mentor recommendations

**Status:** done

- [ ] An administrator can choose an eligible candidate from the current recommendation list. Selecting a low-scoring candidate requires a recorded reason.
- [ ] Assignment creation rechecks eligibility and declared capacity inside one transaction. It updates mentor and mentee statuses, records the decision, and links the recommendation version.
- [ ] Two competing requests for the last slot can create only one assignment. The other request sees the changed availability and can refresh.
- [ ] A mentee can have one current mentor. The administrator can leave a mentee UnMatched when the candidates are unsuitable.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `6ec041a`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.
